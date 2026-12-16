using System;
using System.IO;
using Newtonsoft.Json;
using ParaEstate.Core;
using ParaEstate.Models;

namespace ParaEstate.Services
{
    /// <summary>
    /// Handles sidecar JSON persistence per Paralives saved game,
    /// leaving native .lot and .household files completely untouched.
    /// </summary>
    public class PropertySaveService
    {
        private static readonly JsonSerializerSettings JsonSettings = new()
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore
        };

        public SaveMultiPropertyState CurrentState { get; private set; } = new();
        public bool HasUnsavedChanges { get; private set; }

        public void LoadForSave(ulong savedGameGuid, string? rawSaveName = null)
        {
            if (savedGameGuid == 0 && string.IsNullOrWhiteSpace(rawSaveName))
            {
                Clear();
                return;
            }

            if (string.IsNullOrWhiteSpace(rawSaveName) && SavedGameManager.Instance?.CurrentSavedGame != null)
            {
                rawSaveName = SavedGameManager.Instance.CurrentSavedGame.FileNameNoExtension;
            }

            string exactSlotKey = ModPaths.NormalizeSaveSlotKey(rawSaveName, savedGameGuid, stripAutosaveSuffix: false);
            string legacyStrippedSlotKey = ModPaths.NormalizeSaveSlotKey(rawSaveName, savedGameGuid, stripAutosaveSuffix: true);
            string path = ModPaths.GetSaveFilePath(exactSlotKey);

            // Fallback to legacy shared manual/autosave key if migrating from pre-v0.1.2 sidecar naming.
            if (!File.Exists(path) && !string.Equals(exactSlotKey, legacyStrippedSlotKey, StringComparison.OrdinalIgnoreCase))
            {
                string strippedPath = ModPaths.GetSaveFilePath(legacyStrippedSlotKey);
                if (File.Exists(strippedPath))
                    path = strippedPath;
            }

            // Migrate legacy GUID-based sidecar file if present.
            if (!File.Exists(path) && savedGameGuid != 0)
            {
                string legacyPath = ModPaths.GetLegacyGuidSaveFilePath(savedGameGuid);
                if (File.Exists(legacyPath))
                    path = legacyPath;
            }

            // Migrate sidecar file from pre-rename ModData/ParalivesAppartments folder if present.
            if (!File.Exists(path))
            {
                string legacyFolderPath = ModPaths.GetLegacyModFolderSaveFilePath(exactSlotKey);
                if (!File.Exists(legacyFolderPath))
                    legacyFolderPath = ModPaths.GetLegacyModFolderSaveFilePath(legacyStrippedSlotKey);
                if (File.Exists(legacyFolderPath))
                {
                    path = legacyFolderPath;
                    Plugin.Log.LogInfo($"Migrating legacy save sidecar from '{legacyFolderPath}' to ModData/ParaEstate on next save.");
                }
            }

            if (!File.Exists(path))
            {
                CurrentState = new SaveMultiPropertyState
                {
                    SaveSlotKey = exactSlotKey,
                    SavedGameGuid = savedGameGuid
                };
                HasUnsavedChanges = false;
                Plugin.Log.LogInfo($"No existing multi-property data for '{exactSlotKey}' (guid={savedGameGuid}); initialized empty state.");
                return;
            }

            try
            {
                string json = File.ReadAllText(path);
                CurrentState = JsonConvert.DeserializeObject<SaveMultiPropertyState>(json, JsonSettings)
                    ?? new SaveMultiPropertyState();
                CurrentState.SaveSlotKey = exactSlotKey;
                CurrentState.SavedGameGuid = savedGameGuid;
                HasUnsavedChanges = false;

                Plugin.Log.LogInfo($"Loaded multi-property data for '{exactSlotKey}' ({CurrentState.Lots.Count} configured lots).");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Failed to load {path}: {ex}");
                CurrentState = new SaveMultiPropertyState
                {
                    SaveSlotKey = exactSlotKey,
                    SavedGameGuid = savedGameGuid
                };
                HasUnsavedChanges = false;
            }
        }

        public void EnsureLoadedFromCurrentGame()
        {
            if (!string.IsNullOrEmpty(CurrentState.SaveSlotKey))
                return;

            var sgm = SavedGameManager.Instance;
            if (sgm != null && sgm.CurrentSavedGameGUID != 0)
            {
                LoadForSave(sgm.CurrentSavedGameGUID, sgm.CurrentSavedGame?.FileNameNoExtension);
            }
        }

        /// <summary>
        /// Marks the in-memory multi-property state as modified.
        /// Sidecar JSON is flushed atomically to disk only when Paralives performs an actual manual save or autosave,
        /// preventing save desync on "Quit Without Saving" or mid-session crashes.
        /// </summary>
        public void SaveCurrent()
        {
            EnsureLoadedFromCurrentGame();
            HasUnsavedChanges = true;
            Patches.OwnershipAndPrivacyPatches.InvalidateOwnedLotsSync();
        }

        /// <summary>
        /// Atomically writes the current multi-property state to the exact 1:1 sidecar file
        /// matching the saved game being written by Paralives (supports Save, Save As, and Autosave).
        /// </summary>
        public void FlushToDisk(AssetSavedGame? savedGame = null)
        {
            var sgm = SavedGameManager.Instance;
            var targetSave = savedGame ?? sgm?.CurrentSavedGame;
            ulong targetGuid = targetSave != null && targetSave.GUID != 0
                ? targetSave.GUID
                : (sgm != null && sgm.CurrentSavedGameGUID != 0 ? sgm.CurrentSavedGameGUID : CurrentState.SavedGameGuid);
            string? targetName = !string.IsNullOrWhiteSpace(targetSave?.FileNameNoExtension)
                ? targetSave!.FileNameNoExtension
                : null;

            string slotKey = !string.IsNullOrWhiteSpace(targetName) || targetGuid != 0
                ? ModPaths.NormalizeSaveSlotKey(targetName, targetGuid, stripAutosaveSuffix: false)
                : CurrentState.SaveSlotKey;

            if (string.IsNullOrEmpty(slotKey))
                return;

            // Only update active SaveSlotKey for non-autosave manual saves / Save As so autosaves don't hijack the manual key.
            if (targetSave == null || !targetSave.IsAutosave)
            {
                CurrentState.SaveSlotKey = slotKey;
                if (targetGuid != 0)
                    CurrentState.SavedGameGuid = targetGuid;
            }

            string path = ModPaths.GetSaveFilePath(slotKey);
            string tmpPath = path + ".tmp";
            try
            {
                string previousSlotKey = CurrentState.SaveSlotKey;
                ulong previousGuid = CurrentState.SavedGameGuid;
                CurrentState.SaveSlotKey = slotKey;
                if (targetGuid != 0)
                    CurrentState.SavedGameGuid = targetGuid;

                string json = JsonConvert.SerializeObject(CurrentState, JsonSettings);

                if (targetSave != null && targetSave.IsAutosave)
                {
                    CurrentState.SaveSlotKey = previousSlotKey;
                    CurrentState.SavedGameGuid = previousGuid;
                }

                File.WriteAllText(tmpPath, json);
                File.Copy(tmpPath, path, overwrite: true);
                File.Delete(tmpPath);
                HasUnsavedChanges = false;
                Plugin.Log.LogInfo($"Saved multi-property data to {path}.");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Failed to save {path}: {ex}");
                try
                {
                    if (File.Exists(tmpPath))
                        File.Delete(tmpPath);
                }
                catch (Exception cleanupEx)
                {
                    Plugin.LogVerbose("PropertySaveService.FlushToDisk.Cleanup", cleanupEx);
                }
            }
        }

        public void Clear()
        {
            CurrentState = new SaveMultiPropertyState();
            HasUnsavedChanges = false;
        }

        public LotMultiPropertyData GetOrCreateLot(ulong lotGuid)
        {
            if (!CurrentState.Lots.TryGetValue(lotGuid, out var lotData))
            {
                lotData = new LotMultiPropertyData { LotGuid = lotGuid };
                CurrentState.Lots[lotGuid] = lotData;
            }
            return lotData;
        }
    }
}
