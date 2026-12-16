using System;
using System.Collections.Generic;
using System.IO;
using ParaEstate.Core;
using ParaEstate.Models;

namespace ParaEstate.Services
{
    /// <summary>
    /// Separates initialization between existing saves and New Games.
    /// Loads optional JSON lot presets from BundledPresetsDirectory and UserPresetsDirectory
    /// strictly when SavedGameManager.LoadGame is invoked with isNewGame == true,
    /// leaving existing saves and vanilla map files completely untouched.
    /// </summary>
    public class NewGamePresetService
    {
        private readonly Dictionary<ulong, LotBlueprint> _pendingPresetsByLotGuid = new();
        private readonly Dictionary<string, LotBlueprint> _pendingPresetsByAddress = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _pendingAddressTimestamps = new(StringComparer.OrdinalIgnoreCase);
        private bool _isNewGameSession;
        private bool _initialTownSweepDone;

        public bool IsNewGameSession => _isNewGameSession;
        public int PendingPresetCount => _pendingPresetsByLotGuid.Count + _pendingPresetsByAddress.Count;
        public bool NeedsTownSweep => _isNewGameSession && !_initialTownSweepDone && PendingPresetCount > 0;

        /// <summary>
        /// Called from SavedGameManager.LoadGame postfix.
        /// Only arms New Game presets when isNewGame == true; existing saves are never modified.
        /// </summary>
        public void OnSaveLoading(bool isNewGame)
        {
            _pendingPresetsByLotGuid.Clear();
            _pendingPresetsByAddress.Clear();
            _pendingAddressTimestamps.Clear();
            _isNewGameSession = isNewGame;

            if (!isNewGame)
                return;

            if (!Plugin.Settings.EnableNewGamePresets.Value)
            {
                Plugin.Log.LogInfo("[NewGamePresets] New Game detected, but EnableNewGamePresets is disabled in config.");
                return;
            }

            int bundled = LoadPresetsFromDirectory(ModPaths.BundledPresetsDirectory, overwriteExisting: false);
            int user = LoadPresetsFromDirectory(ModPaths.UserPresetsDirectory, overwriteExisting: true);

            if (PendingPresetCount > 0)
            {
                Plugin.Log.LogInfo(
                    $"[NewGamePresets] Armed presets for New Game " +
                    $"(bundled={bundled}, user={user}, byGuid={_pendingPresetsByLotGuid.Count}, byAddress={_pendingPresetsByAddress.Count}).");
            }
            else
            {
                Plugin.Log.LogInfo("[NewGamePresets] New Game detected; no preset files found in Presets folders.");
            }
        }

        public void ClearPending()
        {
            _pendingPresetsByLotGuid.Clear();
            _pendingPresetsByAddress.Clear();
            _pendingAddressTimestamps.Clear();
            _isNewGameSession = false;
            _initialTownSweepDone = false;
        }

        /// <summary>
        /// Immediately applies any loaded New Game presets to matching town lots already present in ZoneManager
        /// (covering both loaded 3D lots and impostor/proxy lots that didn't trigger LoadLot after LoadGame).
        /// Runs once per town load to avoid continuous per-frame scans when optional presets don't match this map.
        /// </summary>
        public void ApplyPendingPresetsToAllTownLots()
        {
            if (!_isNewGameSession || _initialTownSweepDone || PendingPresetCount == 0)
                return;

            var perimeters = Plugin.ZoneRegistry.GetCachedLotPerimeters();
            if (perimeters.Count == 0)
                return;

            var visited = new HashSet<ulong>();
            for (int i = 0; i < perimeters.Count; i++)
            {
                var lp = perimeters[i];
                if (lp == null)
                    continue;

                ulong canonicalGuid = lp.LotGUID != 0 ? lp.LotGUID : lp.RealLotGUID;
                if (canonicalGuid == 0 || !visited.Add(canonicalGuid))
                    continue;

                ulong liveGuid = lp.RealLotGUID != 0 ? lp.RealLotGUID : canonicalGuid;
                var assetLot = LotManager.Instance?.GetLotByGUID(liveGuid)
                    ?? LotManager.Instance?.GetLotByGUID(canonicalGuid);

                TryApplyPendingPresetForLot(canonicalGuid, assetLot, lp.GetAddress());
            }

            _initialTownSweepDone = true;
        }

        /// <summary>
        /// Called when a lot loads during a New Game session. Applies a matching preset (by GUID or lot address)
        /// if present and if the lot is not already configured in the save state.
        /// </summary>
        public void TryApplyPendingPresetForLot(ulong canonicalLotGuid, AssetLot? assetLot, string? knownAddress = null)
        {
            if (!_isNewGameSession || PendingPresetCount == 0)
                return;

            LotBlueprint? matched = null;
            ulong matchedGuidKey = 0;
            string? matchedAddressKey = null;

            if (canonicalLotGuid != 0 && _pendingPresetsByLotGuid.TryGetValue(canonicalLotGuid, out var byCanonical))
            {
                matched = byCanonical;
                matchedGuidKey = canonicalLotGuid;
            }
            else if (assetLot != null && assetLot.GUID != 0 && _pendingPresetsByLotGuid.TryGetValue(assetLot.GUID, out var byAsset))
            {
                matched = byAsset;
                matchedGuidKey = assetLot.GUID;
            }
            else if (assetLot != null && assetLot.RealLotGUID != 0 && _pendingPresetsByLotGuid.TryGetValue(assetLot.RealLotGUID, out var byReal))
            {
                matched = byReal;
                matchedGuidKey = assetLot.RealLotGUID;
            }

            // Fallback: match by normalized lot address (handles lots that were materialized via CopyProxyLot before export).
            if (matched == null && _pendingPresetsByAddress.Count > 0)
            {
                string? addr = !string.IsNullOrWhiteSpace(knownAddress)
                    ? knownAddress
                    : ResolveLotAddress(canonicalLotGuid, assetLot);
                if (!string.IsNullOrWhiteSpace(addr) && _pendingPresetsByAddress.TryGetValue(addr!.Trim(), out var byAddr))
                {
                    matched = byAddr;
                    matchedAddressKey = addr.Trim();
                }
            }

            if (matched == null)
                return;

            ulong targetGuid = canonicalLotGuid != 0 ? canonicalLotGuid : matchedGuidKey;
            if (targetGuid == 0)
                return;

            void RemoveMatchedKeys()
            {
                if (matchedGuidKey != 0)
                    _pendingPresetsByLotGuid.Remove(matchedGuidKey);
                if (matched.SourceLotGuid != 0)
                    _pendingPresetsByLotGuid.Remove(matched.SourceLotGuid);
                if (!string.IsNullOrEmpty(matchedAddressKey))
                    _pendingPresetsByAddress.Remove(matchedAddressKey!);
                if (!string.IsNullOrWhiteSpace(matched.LotName))
                    _pendingPresetsByAddress.Remove(matched.LotName!.Trim());
            }

            // Never overwrite a lot that already has multi-property data.
            if (Plugin.SaveService.CurrentState.Lots.TryGetValue(targetGuid, out var existing) &&
                existing.IsMultiPropertyEnabled &&
                existing.Units.Count > 0)
            {
                RemoveMatchedKeys();
                return;
            }

            if (Plugin.Blueprints.ApplyBlueprintDirectlyToLot(targetGuid, matched, preserveExistingVanillaOwner: true))
            {
                RemoveMatchedKeys();
                Plugin.SaveService.SaveCurrent();
                Plugin.Log.LogInfo(
                    $"[NewGamePresets] Applied New Game preset '{matched.LotName ?? targetGuid.ToString()}' " +
                    $"to lot {targetGuid} ({matched.Units.Count} units).");
            }
        }

        /// <summary>
        /// Exports a live multi-property lot to a readable JSON preset file in UserPresetsDirectory
        /// so creators can easily author New Game presets in-game without touching vanilla files.
        /// </summary>
        public bool ExportLotPreset(ulong lotGuid, out string? savedFilePath, out string? error)
        {
            savedFilePath = null;
            error = null;

            ulong canonicalGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (canonicalGuid == 0)
            {
                error = Loc.T("preset.export_no_lot");
                return false;
            }

            var blueprint = Plugin.Blueprints.CaptureFromLiveLot(canonicalGuid);
            if (blueprint == null || blueprint.Units.Count == 0)
            {
                error = Loc.T("preset.export_not_multiproperty");
                return false;
            }

            string rawName = string.IsNullOrWhiteSpace(blueprint.LotName) ? "lot" : blueprint.LotName!;
            string safeName = SanitizeFileName(rawName);
            string fileName = $"{safeName}_{canonicalGuid}.json";
            string fullPath = Path.Combine(ModPaths.UserPresetsDirectory, fileName);

            try
            {
                string json = LotBlueprintService.SerializePrettyJson(blueprint);
                File.WriteAllText(fullPath, json);
                savedFilePath = fullPath;
                Plugin.Log.LogInfo($"[NewGamePresets] Exported preset for lot {canonicalGuid} to {fullPath}.");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Plugin.Log.LogError($"[NewGamePresets] Failed to export preset for lot {canonicalGuid}: {ex}");
                return false;
            }
        }

        private int LoadPresetsFromDirectory(string directoryPath, bool overwriteExisting)
        {
            if (string.IsNullOrEmpty(directoryPath) || !Directory.Exists(directoryPath))
                return 0;

            int count = 0;
            try
            {
                // Process oldest files first so the most recently modified preset for the same address always wins.
                var files = Directory.GetFiles(directoryPath, "*.json", SearchOption.TopDirectoryOnly);
                Array.Sort(files, (a, b) => File.GetLastWriteTimeUtc(a).CompareTo(File.GetLastWriteTimeUtc(b)));

                foreach (string file in files)
                {
                    try
                    {
                        DateTime fileTime = File.GetLastWriteTimeUtc(file);
                        string json = File.ReadAllText(file);
                        if (!LotBlueprintService.TryDeserializePrettyJson(json, out var bp) || bp == null)
                            continue;

                        bool added = false;
                        if (bp.SourceLotGuid != 0 && (overwriteExisting || !_pendingPresetsByLotGuid.ContainsKey(bp.SourceLotGuid)))
                        {
                            _pendingPresetsByLotGuid[bp.SourceLotGuid] = bp;
                            added = true;
                        }

                        if (!string.IsNullOrWhiteSpace(bp.LotName))
                        {
                            string addrKey = bp.LotName!.Trim();
                            bool isNewer = !_pendingAddressTimestamps.TryGetValue(addrKey, out var existingTime) || fileTime >= existingTime;
                            if (!_pendingPresetsByAddress.ContainsKey(addrKey) || (overwriteExisting && isNewer))
                            {
                                _pendingPresetsByAddress[addrKey] = bp;
                                _pendingAddressTimestamps[addrKey] = fileTime;
                                added = true;
                            }
                        }

                        if (added)
                            count++;
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogWarning($"[NewGamePresets] Failed to read '{Path.GetFileName(file)}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[NewGamePresets] Failed scanning '{directoryPath}': {ex.Message}");
            }

            return count;
        }

        private static string? ResolveLotAddress(ulong canonicalLotGuid, AssetLot? assetLot)
        {
            try
            {
                string? addr = assetLot?.GetAddress();
                if (!string.IsNullOrWhiteSpace(addr))
                    return addr;

                var perim = ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(canonicalLotGuid);
                addr = perim?.GetAddress();
                if (!string.IsNullOrWhiteSpace(addr))
                    return addr;
            }
            catch (Exception ex)
            {
                // Ignore address lookup errors.
                Plugin.LogVerbose("NewGamePresetService", ex);
            }

            return null;
        }

        private static string SanitizeFileName(string name)
        {
            string cleaned = name.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                cleaned = cleaned.Replace(c, '_');
            cleaned = cleaned.Replace(' ', '_');
            return string.IsNullOrWhiteSpace(cleaned) ? "lot" : cleaned;
        }
    }
}
