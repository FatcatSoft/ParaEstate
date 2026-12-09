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

        public static string PluginDirectory =>
            Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;

        public static string LocalizationDirectory =>
            Path.Combine(PluginDirectory, "Localization");

        /// <summary>
        /// Bundled New Game presets shipped alongside the plugin DLL.
        /// </summary>
        public static string BundledPresetsDirectory =>
            Path.Combine(PluginDirectory, "Presets");

        /// <summary>
        /// User-created or downloaded New Game presets stored in AppData so they survive mod updates.
        /// </summary>
        public static string UserPresetsDirectory
        {
            get
            {
                string dir = Path.Combine(SaveDataDirectory, "Presets");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string SaveDataDirectory
        {
            get
            {
                string baseDir = !string.IsNullOrEmpty(Application.persistentDataPath)
                    ? Application.persistentDataPath
                    : Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "AppData", "LocalLow", "Paralives", "Paralives");

                string dir = Path.Combine(baseDir, "ModData", ModFolderName);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        /// <summary>
        /// Normalizes a Paralives save name (stripping " (autosaveN)" suffixes and invalid filename chars)
        /// so manual saves and autosaves of the same playthrough share the same sidecar file.
        /// </summary>
        public static string NormalizeSaveSlotKey(string? rawSaveName, ulong fallbackGuid)
        {
            if (string.IsNullOrWhiteSpace(rawSaveName))
                return $"save_{fallbackGuid}";

            string cleaned = AutosaveSuffixRegex.Replace(rawSaveName.Trim(), string.Empty).Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                cleaned = cleaned.Replace(c, '_');

            return string.IsNullOrWhiteSpace(cleaned) ? $"save_{fallbackGuid}" : cleaned;
        }

        public static string LegacySaveDataDirectory
        {
            get
            {
                string baseDir = !string.IsNullOrEmpty(Application.persistentDataPath)
                    ? Application.persistentDataPath
                    : Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "AppData", "LocalLow", "Paralives", "Paralives");

                return Path.Combine(baseDir, "ModData", LegacyModFolderName);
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
