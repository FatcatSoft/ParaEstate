using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using ParaEstate.Core;

namespace ParaEstate.Services
{
    /// <summary>
    /// JSON-based localization service following standard mod conventions.
    /// Loads language files from &lt;PluginDir&gt;/Localization/&lt;locale&gt;.json (with automatic fallback to en.json)
    /// and automatically follows Paralives' active language via TranslationManager.GetCurrentLocale().
    /// </summary>
    public class LocalizationService
    {
        public const string DefaultLocale = "en";

        private readonly Dictionary<string, string> _fallbackStrings = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _activeStrings = new(StringComparer.OrdinalIgnoreCase);

        private string _activeLocale = DefaultLocale;
        private string? _lastObservedGameLocale;
        private float _nextLocaleSyncTime;
        private bool _initialized;

        public string ActiveLocale => _activeLocale;

        /// <summary>
        /// Initializes the service by loading en.json as fallback and matching Paralives' current locale.
        /// </summary>
        public void Initialize()
        {
            LoadFallback();
            _initialized = true;
            SyncWithGameLocale(forceReload: true);
        }

        /// <summary>
        /// Reloads all translation files from disk (useful for live-editing JSON translations).
        /// </summary>
        public void Reload()
        {
            LoadFallback();
            _initialized = true;
            SyncWithGameLocale(forceReload: true);
        }

        /// <summary>
        /// Returns the list of available locale codes discovered in the Localization folder.
        /// </summary>
        public List<string> GetAvailableLocales()
        {
            var locales = new List<string>();
            try
            {
                string dir = ModPaths.LocalizationDirectory;
                if (!Directory.Exists(dir))
                    return locales;

                foreach (string file in Directory.GetFiles(dir, "*.json"))
                {
                    string code = Path.GetFileNameWithoutExtension(file);
                    if (!string.IsNullOrWhiteSpace(code))
                        locales.Add(code);
                }

                locales.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Localization] Failed to list locales: {ex.Message}");
            }

            return locales;
        }

        /// <summary>
        /// Looks up a localized string by key, falling back to English (en.json) and finally to the key itself.
        /// </summary>
        public string Get(string key)
        {
            if (string.IsNullOrEmpty(key))
                return string.Empty;

            if (!_initialized)
                Initialize();
            else
                SyncWithGameLocale(forceReload: false);

            if (_activeStrings.TryGetValue(key, out string? value) && value != null)
                return value;

            if (_fallbackStrings.TryGetValue(key, out string? fallback) && fallback != null)
                return fallback;

            return key;
        }

        /// <summary>
        /// Looks up a localized format string by key and applies string.Format safely.
        /// </summary>
        public string Format(string key, params object?[] args)
        {
            string template = Get(key);
            if (args == null || args.Length == 0)
                return template;

            try
            {
                return string.Format(template, args);
            }
            catch (FormatException ex)
            {
                Plugin.Log.LogWarning($"[Localization] Format error for key '{key}' (locale '{_activeLocale}'): {ex.Message}");
                return template;
            }
        }

        /// <summary>
        /// Checks if Paralives' active locale changed and loads the corresponding JSON file if needed.
        /// </summary>
        private void SyncWithGameLocale(bool forceReload)
        {
            float now = UnityEngine.Time.unscaledTime;
            if (!forceReload && now < _nextLocaleSyncTime)
                return;

            _nextLocaleSyncTime = now + 1.0f;

            string gameLocale = DetectGameLocale();
            if (!forceReload && string.Equals(gameLocale, _lastObservedGameLocale, StringComparison.OrdinalIgnoreCase))
                return;

            _lastObservedGameLocale = gameLocale;
            LoadActiveLocale(gameLocale);
        }

        private void LoadFallback()
        {
            _fallbackStrings.Clear();
            string enPath = Path.Combine(ModPaths.LocalizationDirectory, $"{DefaultLocale}.json");
            if (!TryLoadJsonFile(enPath, _fallbackStrings))
            {
                Plugin.Log.LogWarning($"[Localization] Master fallback file not found or invalid: {enPath}");
            }
        }

        private void LoadActiveLocale(string requestedLocale)
        {
            _activeStrings.Clear();

            string normalized = string.IsNullOrWhiteSpace(requestedLocale)
                ? DefaultLocale
                : requestedLocale.Trim();

            if (string.Equals(normalized, DefaultLocale, StringComparison.OrdinalIgnoreCase))
            {
                _activeLocale = DefaultLocale;
                foreach (var kvp in _fallbackStrings)
                    _activeStrings[kvp.Key] = kvp.Value;
                return;
            }

            string dir = ModPaths.LocalizationDirectory;
            string exactPath = Path.Combine(dir, $"{normalized}.json");
            if (TryLoadJsonFile(exactPath, _activeStrings))
            {
                _activeLocale = normalized;
                Plugin.Log.LogInfo($"[Localization] Loaded locale '{_activeLocale}' ({_activeStrings.Count} keys).");
                return;
            }

            // Fallback to base language prefix (e.g. "it-IT" -> "it", "pt-BR" -> "pt").
            int dashIdx = normalized.IndexOfAny(new[] { '-', '_' });
            if (dashIdx > 0)
            {
                string baseLang = normalized.Substring(0, dashIdx);
                string basePath = Path.Combine(dir, $"{baseLang}.json");
                if (TryLoadJsonFile(basePath, _activeStrings))
                {
                    _activeLocale = baseLang;
                    Plugin.Log.LogInfo($"[Localization] Loaded base locale '{_activeLocale}' for '{normalized}' ({_activeStrings.Count} keys).");
                    return;
                }
            }

            // Fall back to English if no matching translation file exists.
            _activeLocale = DefaultLocale;
            foreach (var kvp in _fallbackStrings)
                _activeStrings[kvp.Key] = kvp.Value;
            Plugin.Log.LogInfo($"[Localization] No JSON file for locale '{normalized}'; falling back to '{DefaultLocale}'.");
        }

        private static bool TryLoadJsonFile(string path, Dictionary<string, string> destination)
        {
            if (!File.Exists(path))
                return false;

            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var parsed = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
                if (parsed == null)
                    return false;

                foreach (var kvp in parsed)
                {
                    if (!string.IsNullOrWhiteSpace(kvp.Key) && !kvp.Key.StartsWith("_", StringComparison.Ordinal))
                    {
                        destination[kvp.Key] = kvp.Value ?? string.Empty;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Localization] Failed to parse '{path}': {ex.Message}");
                return false;
            }
        }

        private static string DetectGameLocale()
        {
            try
            {
                string? locale = TranslationManager.GetCurrentLocale();
                if (!string.IsNullOrWhiteSpace(locale))
                    return locale;
            }
            catch (Exception ex)
            {
                // TranslationManager may not be initialized yet during early Awake.
                Plugin.LogVerbose("LocalizationService", ex);
            }

            return DefaultLocale;
        }
    }

    /// <summary>
    /// Concise static facade for looking up localized strings from anywhere in the mod.
    /// </summary>
    public static class Loc
    {
        public static string T(string key) =>
            Plugin.Localization != null ? Plugin.Localization.Get(key) : key;

        public static string T(string key, params object?[] args) =>
            Plugin.Localization != null ? Plugin.Localization.Format(key, args) : key;

        public static void Reload() => Plugin.Localization?.Reload();
    }
}
