using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ParaEstate.Core
{
    /// <summary>
    /// Abstracts all disk paths so the codebase remains independent from
    /// the final distribution channel (Nexus Mods, GitHub, or hybrid Workshop).
    /// </summary>
    public static class ModPaths
    {
        private const string ModFolderName = "ParaEstate";
        private const string LegacyModFolderName = "ParalivesAppartments";
        private static readonly Regex AutosaveSuffixRegex = new(@"\s*\(autosave\d*\)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
        private static string? _cachedPluginDirectory;
        private static string? _cachedLocalizationDirectory;
        private static string? _cachedBundledPresetsDirectory;
        private static string? _cachedSaveDataDirectory;
        private static string? _cachedLegacySaveDataDirectory;
        private static string? _cachedUserPresetsDirectory;

        public static string PluginDirectory =>
            _cachedPluginDirectory ??= (Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory);

        public static string LocalizationDirectory =>
            _cachedLocalizationDirectory ??= Path.Combine(PluginDirectory, "Localization");

        /// <summary>
        /// Bundled New Game presets shipped alongside the plugin DLL.
        /// </summary>
        public static string BundledPresetsDirectory =>
            _cachedBundledPresetsDirectory ??= Path.Combine(PluginDirectory, "Presets");

        /// <summary>
        /// User-created or downloaded New Game presets stored in AppData so they survive mod updates.
        /// </summary>
        public static string UserPresetsDirectory
        {
            get
            {
                if (_cachedUserPresetsDirectory == null)
                {
                    string dir = Path.Combine(SaveDataDirectory, "Presets");
                    Directory.CreateDirectory(dir);
                    _cachedUserPresetsDirectory = dir;
                }
                return _cachedUserPresetsDirectory;
            }
        }

        public static string SaveDataDirectory
        {
            get
            {
                if (_cachedSaveDataDirectory == null)
                {
                    string baseDir = !string.IsNullOrEmpty(Application.persistentDataPath)
                        ? Application.persistentDataPath
                        : Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                            "AppData", "LocalLow", "Paralives", "Paralives");

                    string dir = Path.Combine(baseDir, "ModData", ModFolderName);
                    Directory.CreateDirectory(dir);
                    _cachedSaveDataDirectory = dir;
                }
                return _cachedSaveDataDirectory;
            }
        }

        /// <summary>
        /// Normalizes a Paralives save filename into a safe sidecar key.
        /// By default preserves exact manual/autosave distinction (1:1 sidecar per save file);
        /// pass <paramref name="stripAutosaveSuffix"/> = true only for legacy pre-v0.1.2 fallback lookup.
        /// </summary>
        public static string NormalizeSaveSlotKey(string? rawSaveName, ulong fallbackGuid, bool stripAutosaveSuffix = false)
        {
            if (string.IsNullOrWhiteSpace(rawSaveName))
                return $"save_{fallbackGuid}";

            string cleaned = rawSaveName.Trim();
            if (stripAutosaveSuffix)
                cleaned = AutosaveSuffixRegex.Replace(cleaned, string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(cleaned))
                return $"save_{fallbackGuid}";

            char[] chars = cleaned.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(InvalidFileNameChars, chars[i]) >= 0)
                    chars[i] = '_';
            }

            cleaned = new string(chars).Trim();
            return string.IsNullOrWhiteSpace(cleaned) ? $"save_{fallbackGuid}" : cleaned;
        }

        public static string LegacySaveDataDirectory
        {
            get
            {
                if (_cachedLegacySaveDataDirectory == null)
                {
                    string baseDir = !string.IsNullOrEmpty(Application.persistentDataPath)
                        ? Application.persistentDataPath
                        : Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                            "AppData", "LocalLow", "Paralives", "Paralives");

                    _cachedLegacySaveDataDirectory = Path.Combine(baseDir, "ModData", LegacyModFolderName);
                }
                return _cachedLegacySaveDataDirectory;
            }
        }

        public static string GetLegacyModFolderSaveFilePath(string saveSlotKey) =>
            Path.Combine(LegacySaveDataDirectory, $"{saveSlotKey}.json");

        public static string GetSaveFilePath(string saveSlotKey) =>
            Path.Combine(SaveDataDirectory, $"{saveSlotKey}.json");

        public static string GetLegacyGuidSaveFilePath(ulong savedGameGuid) =>
            Path.Combine(SaveDataDirectory, $"save_{savedGameGuid}.json");
    }
}
