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

            string slotKey = ModPaths.NormalizeSaveSlotKey(rawSaveName, savedGameGuid);
            string path = ModPaths.GetSaveFilePath(slotKey);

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
                string legacyFolderPath = ModPaths.GetLegacyModFolderSaveFilePath(slotKey);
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
                    SaveSlotKey = slotKey,
                    SavedGameGuid = savedGameGuid
                };
                Plugin.Log.LogInfo($"No existing multi-property data for '{slotKey}' (guid={savedGameGuid}); initialized empty state.");
                return;
            }

            try
            {
                string json = File.ReadAllText(path);
                CurrentState = JsonConvert.DeserializeObject<SaveMultiPropertyState>(json, JsonSettings)
                    ?? new SaveMultiPropertyState();
                CurrentState.SaveSlotKey = slotKey;
                CurrentState.SavedGameGuid = savedGameGuid;

                Plugin.Log.LogInfo($"Loaded multi-property data for '{slotKey}' ({CurrentState.Lots.Count} configured lots).");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Failed to load {path}: {ex}");
                CurrentState = new SaveMultiPropertyState
                {
                    SaveSlotKey = slotKey,
                    SavedGameGuid = savedGameGuid
                };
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

        public void SaveCurrent()
        {
            EnsureLoadedFromCurrentGame();

            if (string.IsNullOrEmpty(CurrentState.SaveSlotKey))
                return;

            string path = ModPaths.GetSaveFilePath(CurrentState.SaveSlotKey);
            try
            {
                string json = JsonConvert.SerializeObject(CurrentState, JsonSettings);
                File.WriteAllText(path, json);
                Plugin.Log.LogInfo($"Saved multi-property data to {path}.");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Failed to save {path}: {ex}");
            }
        }

        public void Clear()
        {
            CurrentState = new SaveMultiPropertyState();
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
