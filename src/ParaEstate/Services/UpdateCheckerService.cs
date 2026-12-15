using System;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ParaEstate.Services
{
    public enum UpdateCheckStatus
    {
        Disabled,
        Checking,
        UpToDate,
        UpdateAvailable,
        NoReleasesYet,
        Error
    }

    public enum GameCompatibilityStatus
    {
        Compatible,
        UnverifiedGameVersion,
        PartialCompatibility,
        SafeMode
    }

    /// <summary>
    /// Performs a single asynchronous, non-blocking check against GitHub Releases
    /// on startup and evaluates mod/game build compatibility.
    /// </summary>
    public class UpdateCheckerService
    {
        private static readonly HttpClient Http = CreateHttpClient();
        private static readonly Regex TargetGameVersionRegex = new(
            @"(?:Paralives|Game\s*Version|Target\s*Game)\s*[:=]\s*v?([0-9]+(?:\.[0-9]+[A-Za-z]?)*(?:-[A-Za-z0-9.\-]+)?)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex NumericBuildRegex = new(
            @"\b(\d+\.\d+\.\d+[A-Za-z]?(?:\.\d+)?)\b",
            RegexOptions.Compiled);

        private readonly object _lock = new();
        private UpdateCheckStatus _status = UpdateCheckStatus.Disabled;
        private string? _latestVersion;
        private string? _releaseUrl;
        private string? _latestTargetGameVersion;
        private string? _errorMessage;
        private string? _resolvedGameVersion;

        public string CurrentGameVersion
        {
            get
            {
                if (!string.IsNullOrEmpty(_resolvedGameVersion))
                    return _resolvedGameVersion!;

                string? detected = TryDetectParalivesVersion();
                if (!string.IsNullOrEmpty(detected))
                {
                    _resolvedGameVersion = detected;
                    return detected!;
                }

                return Application.version ?? string.Empty;
            }
        }

        public string ReleasesPageUrl => $"https://github.com/{Plugin.GitHubOwner}/{Plugin.GitHubRepo}/releases";

        public UpdateCheckStatus Status
        {
            get { lock (_lock) return _status; }
        }

        public string? LatestVersion
        {
            get { lock (_lock) return _latestVersion; }
        }

        public string ReleaseUrl
        {
            get { lock (_lock) return string.IsNullOrEmpty(_releaseUrl) ? ReleasesPageUrl : _releaseUrl!; }
        }

        public string? LatestTargetGameVersion
        {
            get { lock (_lock) return _latestTargetGameVersion; }
        }

        public string? ErrorMessage
        {
            get { lock (_lock) return _errorMessage; }
        }

        public GameCompatibilityStatus GetCompatibilityStatus()
        {
            var health = Plugin.PatchHealth;
            if (health != null && health.IsSafeModeActive)
                return GameCompatibilityStatus.SafeMode;

            if (health != null && health.HasOptionalFailures)
                return GameCompatibilityStatus.PartialCompatibility;

            if (!string.IsNullOrWhiteSpace(Plugin.TargetGameVersion) &&
                !string.IsNullOrWhiteSpace(CurrentGameVersion) &&
                !string.Equals(Plugin.TargetGameVersion.Trim(), CurrentGameVersion.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return GameCompatibilityStatus.UnverifiedGameVersion;
            }

            return GameCompatibilityStatus.Compatible;
        }

        public void StartCheckIfEnabled()
        {
            Plugin.Log?.LogInfo(
                $"[Compatibility] Paralives version: '{CurrentGameVersion}' " +
                $"(mod target: '{(string.IsNullOrWhiteSpace(Plugin.TargetGameVersion) ? "unpinned" : Plugin.TargetGameVersion)}').");

            if (Plugin.Settings?.CheckForUpdates?.Value != true)
            {
                lock (_lock) _status = UpdateCheckStatus.Disabled;
                return;
            }

            lock (_lock)
            {
                if (_status == UpdateCheckStatus.Checking)
                    return;
                _status = UpdateCheckStatus.Checking;
                _errorMessage = null;
            }

            _ = Task.Run(CheckGitHubLatestReleaseAsync);
        }

        private async Task CheckGitHubLatestReleaseAsync()
        {
            string apiUrl = $"https://api.github.com/repos/{Plugin.GitHubOwner}/{Plugin.GitHubRepo}/releases/latest";

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");

                using var response = await Http.SendAsync(request).ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    lock (_lock)
                    {
                        _status = UpdateCheckStatus.NoReleasesYet;
                        _releaseUrl = ReleasesPageUrl;
                    }
                    Plugin.Log?.LogInfo("[Updates] No published GitHub releases found yet.");
                    return;
                }

                if (!response.IsSuccessStatusCode)
                {
                    lock (_lock)
                    {
                        _status = UpdateCheckStatus.Error;
                        _errorMessage = $"HTTP {(int)response.StatusCode}";
                    }
                    Plugin.Log?.LogWarning($"[Updates] GitHub release check returned HTTP {(int)response.StatusCode}.");
                    return;
                }

                string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var obj = JObject.Parse(json);

                string rawTag = obj["tag_name"]?.Value<string>()?.Trim() ?? string.Empty;
                string normalizedTag = rawTag.StartsWith("v", StringComparison.OrdinalIgnoreCase)
                    ? rawTag.Substring(1)
                    : rawTag;

                string htmlUrl = obj["html_url"]?.Value<string>()?.Trim() ?? ReleasesPageUrl;
                string body = obj["body"]?.Value<string>() ?? string.Empty;
                string? parsedTargetGame = TryParseTargetGameVersion(body);

                bool isNewer = IsVersionNewer(Plugin.PluginVersion, normalizedTag);

                lock (_lock)
                {
                    _latestVersion = normalizedTag;
                    _releaseUrl = htmlUrl;
                    _latestTargetGameVersion = parsedTargetGame;
                    _status = isNewer ? UpdateCheckStatus.UpdateAvailable : UpdateCheckStatus.UpToDate;
                }

                if (isNewer)
                {
                    Plugin.Log?.LogInfo(
                        $"[Updates] A newer version of {Plugin.PluginName} is available: v{normalizedTag} " +
                        $"(installed: v{Plugin.PluginVersion}) — {htmlUrl}");
                }
                else
                {
                    Plugin.Log?.LogInfo(
                        $"[Updates] {Plugin.PluginName} v{Plugin.PluginVersion} is up to date (latest: v{normalizedTag}).");
                }
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    _status = UpdateCheckStatus.Error;
                    _errorMessage = ex.GetType().Name;
                }
                Plugin.LogVerbose("UpdateCheckerService", ex);
            }
        }

        private static string? TryParseTargetGameVersion(string releaseBody)
        {
            if (string.IsNullOrEmpty(releaseBody))
                return null;

            var match = TargetGameVersionRegex.Match(releaseBody);
            return match.Success ? match.Groups[1].Value.Trim() : null;
        }

        private static bool IsVersionNewer(string currentRaw, string latestRaw)
        {
            if (string.IsNullOrWhiteSpace(latestRaw))
                return false;

            if (TryParseSemanticVersion(currentRaw, out var current) &&
                TryParseSemanticVersion(latestRaw, out var latest))
            {
                return latest > current;
            }

            return !string.Equals(currentRaw.Trim(), latestRaw.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryParseSemanticVersion(string raw, out Version version)
        {
            string clean = raw.Trim();
            if (clean.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring(1);

            int dashIdx = clean.IndexOf('-');
            if (dashIdx >= 0)
                clean = clean.Substring(0, dashIdx);

            return Version.TryParse(clean, out version);
        }

        private static string? TryDetectParalivesVersion()
        {
            // 1. Primary: FormatService.GetGameVersionForDebugReports(bool, bool, bool)
            try
            {
                var formatType = AccessTools.TypeByName("FormatService");
                if (formatType != null)
                {
                    var debugMethod = AccessTools.Method(
                        formatType,
                        "GetGameVersionForDebugReports",
                        new[] { typeof(bool), typeof(bool), typeof(bool) });
                    if (debugMethod != null && debugMethod.IsStatic)
                    {
                        string? raw = debugMethod.Invoke(null, new object[] { false, false, false })?.ToString()?.Trim();
                        string? extracted = ExtractBuildNumber(raw);
                        if (!string.IsNullOrEmpty(extracted))
                            return extracted;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UpdateCheckerService.TryDetect(FormatService)", ex);
            }

            // 2. Secondary: AssetManager.GetGameVersionNameAndNumericalPrefix() + AssetManager.GameVersion
            try
            {
                var assetMgrType = AccessTools.TypeByName("AssetManager");
                if (assetMgrType != null)
                {
                    string? prefix = TryReadStaticVersionMember(assetMgrType, "GetGameVersionNameAndNumericalPrefix");
                    string? buildNum = TryReadStaticVersionMember(assetMgrType, "GameVersion");
                    if (!string.IsNullOrEmpty(prefix))
                    {
                        string combined = !string.IsNullOrEmpty(buildNum) && !prefix!.Contains(buildNum)
                            ? $"{prefix.TrimEnd('.')}.{buildNum}"
                            : prefix!;
                        string? extracted = ExtractBuildNumber(combined);
                        if (!string.IsNullOrEmpty(extracted))
                            return extracted;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UpdateCheckerService.TryDetect(AssetManager)", ex);
            }

            // 3. Fallback: read the main-menu version label if already instantiated in the scene
            try
            {
                var texts = UnityEngine.Object.FindObjectsByType<TMPro.TMP_Text>(FindObjectsSortMode.None);
                for (int i = 0; i < texts.Length; i++)
                {
                    var t = texts[i];
                    if (t == null)
                        continue;
                    string? txt = t.text;
                    if (string.IsNullOrEmpty(txt) || txt.Length > 80)
                        continue;
                    if (txt.IndexOf("Early Access", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        t.gameObject.name.IndexOf("Version", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string? extracted = ExtractBuildNumber(txt);
                        if (!string.IsNullOrEmpty(extracted))
                            return extracted;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UpdateCheckerService.TryDetectSceneLabel", ex);
            }

            return null;
        }

        private static string? TryReadStaticVersionMember(Type type, string memberName)
        {
            var prop = AccessTools.Property(type, memberName);
            if (prop != null && prop.GetGetMethod(true)?.IsStatic == true)
                return prop.GetValue(null)?.ToString()?.Trim();

            var method = AccessTools.Method(type, memberName);
            if (method != null && method.IsStatic && method.GetParameters().Length == 0)
                return method.Invoke(null, null)?.ToString()?.Trim();

            return null;
        }

        private static string? ExtractBuildNumber(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var match = NumericBuildRegex.Match(raw);
            return match.Success ? match.Groups[1].Value.Trim() : null;
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(8)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"{Plugin.PluginName}/{Plugin.PluginVersion}");
            return client;
        }
    }
}
