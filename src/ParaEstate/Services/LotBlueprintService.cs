using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using ParaEstate.Models;
using ParaEstate.UI;
using UnityEngine;

namespace ParaEstate.Services
{
    /// <summary>
    /// Manages portable multi-property blueprints for Steam Workshop / Library premade lots
    /// (.lot.meta embedding) and New Game presets.
    /// </summary>
    public class LotBlueprintService
    {
        public const string MetaKey = "ParaEstateBlueprint";

        private static readonly JsonSerializerSettings CompactJsonSettings = new()
        {
            Formatting = Formatting.None,
            NullValueHandling = NullValueHandling.Ignore,
            DefaultValueHandling = DefaultValueHandling.Ignore
        };

        private static readonly JsonSerializer CompactSerializer = JsonSerializer.Create(CompactJsonSettings);
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        private static readonly JsonSerializerSettings PrettyJsonSettings = new()
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore
        };

        private sealed class PendingPremadeSave
        {
            public ulong SourceLotGuid { get; set; }
            public ulong OverridePremadeGuid { get; set; }
            public string? PremadeLotName { get; set; }
            public float CreatedAtUnscaledTime { get; set; }
        }

        private sealed class MatchedZoneEntry
        {
            public ZoneWallObject Zone { get; set; } = null!;
            public bool IsStaffOnly { get; set; }
        }

        private sealed class PendingPremadePlacement
        {
            public ulong TargetLotGuid { get; set; }
            public ulong PremadeLotGuid { get; set; }
            public LotBlueprint Blueprint { get; set; } = null!;
            public List<List<MatchedZoneEntry>> MatchedZonesByUnit { get; set; } = new();
        }

        private readonly Dictionary<ulong, LotBlueprint> _blueprintsByPremadeGuid = new();
        private readonly Dictionary<ulong, string> _encodedByPremadeGuid = new();
        private PendingPremadeSave? _pendingSave;
        private PendingPremadePlacement? _pendingPlacement;

        public bool HasPendingPlacement => _pendingPlacement != null;

        public static string Encode(LotBlueprint blueprint)
        {
            using var ms = new MemoryStream();
            using (var gzip = new GZipStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            using (var sw = new StreamWriter(gzip, Utf8NoBom, bufferSize: 1024, leaveOpen: true))
            using (var jw = new JsonTextWriter(sw) { Formatting = Formatting.None })
            {
                CompactSerializer.Serialize(jw, blueprint);
                jw.Flush();
            }

            string encoded = Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length);
            Plugin.LogVerboseInfo($"[Blueprint] Stream-encoded {blueprint.Units?.Count ?? 0} unit(s) -> {encoded.Length} Base64 chars.");
            return encoded;
        }

        public static bool TryDecode(string encoded, out LotBlueprint? blueprint)
        {
            blueprint = null;
            if (string.IsNullOrWhiteSpace(encoded))
                return false;

            try
            {
                byte[] compressed = Convert.FromBase64String(encoded.Trim());
                using var input = new MemoryStream(compressed, writable: false);
                using var gzip = new GZipStream(input, CompressionMode.Decompress);
                using var sr = new StreamReader(gzip, Encoding.UTF8);
                using var jr = new JsonTextReader(sr);
                blueprint = CompactSerializer.Deserialize<LotBlueprint>(jr);
                return blueprint != null && blueprint.Units != null && blueprint.Units.Count > 0;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Blueprint] Failed to decode {MetaKey}: {ex.Message}");
                return false;
            }
        }

        public static string SerializePrettyJson(LotBlueprint blueprint) =>
            JsonConvert.SerializeObject(blueprint, PrettyJsonSettings);

        public static bool TryDeserializePrettyJson(string json, out LotBlueprint? blueprint)
        {
            blueprint = null;
            if (string.IsNullOrWhiteSpace(json))
                return false;

            try
            {
                blueprint = JsonConvert.DeserializeObject<LotBlueprint>(json, PrettyJsonSettings);
                return blueprint != null && blueprint.Units != null && blueprint.Units.Count > 0;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Blueprint] Failed to parse preset JSON: {ex.Message}");
                return false;
            }
        }

        public void RegisterFromMeta(ulong premadeAssetGuid, string encodedValue)
        {
            if (premadeAssetGuid == 0 || string.IsNullOrWhiteSpace(encodedValue))
                return;

            if (TryDecode(encodedValue, out var bp) && bp != null)
            {
                _blueprintsByPremadeGuid[premadeAssetGuid] = bp;
                _encodedByPremadeGuid[premadeAssetGuid] = encodedValue.Trim();
                Plugin.Log.LogInfo($"[Blueprint] Loaded embedded ParaEstate blueprint for premade lot {premadeAssetGuid} ({bp.Units.Count} units).");
            }
        }

        public bool TryGetBlueprint(ulong premadeAssetGuid, out LotBlueprint? blueprint) =>
            _blueprintsByPremadeGuid.TryGetValue(premadeAssetGuid, out blueprint);

        /// <summary>
        /// Gets the cached blueprint for a premade AssetLot, lazily reading its .lot.meta file on disk
        /// if it was loaded before our ReadMetaFileLine patch ran.
        /// </summary>
        public bool TryGetBlueprint(AssetLot? premadeLot, out LotBlueprint? blueprint)
        {
            blueprint = null;
            if (premadeLot == null || premadeLot.GUID == 0)
                return false;

            if (_blueprintsByPremadeGuid.TryGetValue(premadeLot.GUID, out blueprint))
                return true;

            try
            {
                string? metaPath = premadeLot.MetaFilePath;
                if (!string.IsNullOrEmpty(metaPath) && File.Exists(metaPath))
                {
                    foreach (string line in File.ReadLines(metaPath))
                    {
                        if (line.StartsWith(MetaKey + ":", StringComparison.Ordinal))
                        {
                            string encoded = line.Substring(MetaKey.Length + 1).Trim();
                            RegisterFromMeta(premadeLot.GUID, encoded);
                            return _blueprintsByPremadeGuid.TryGetValue(premadeLot.GUID, out blueprint);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Blueprint] Lazy meta read failed for {premadeLot.GUID}: {ex.Message}");
            }

            return false;
        }

        public bool TryGetEncodedBlueprint(ulong premadeAssetGuid, out string encoded) =>
            _encodedByPremadeGuid.TryGetValue(premadeAssetGuid, out encoded!);

        public void ClearBlueprintForPremade(ulong premadeAssetGuid)
        {
            _blueprintsByPremadeGuid.Remove(premadeAssetGuid);
            _encodedByPremadeGuid.Remove(premadeAssetGuid);
        }

        /// <summary>
        /// Captures a sanitized, household-agnostic LotBlueprint from a live multi-property lot.
        /// </summary>
        public LotBlueprint? CaptureFromLiveLot(ulong lotGuid, string? customLotName = null)
        {
            ulong canonicalGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (canonicalGuid == 0)
                return null;

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonicalGuid, out var lotData) ||
                !lotData.IsMultiPropertyEnabled ||
                lotData.Units.Count == 0)
            {
                return null;
            }

            Vector3 lotCenter = GetLotCenterWorld(canonicalGuid);
            var liveZonesById = Plugin.ZoneRegistry.GetLotWallZones(canonicalGuid)
                .GroupBy(z => z.InstanceID)
                .ToDictionary(g => g.Key, g => g.First());

            var assetLot = LotManager.Instance?.GetLotByGUID(canonicalGuid);
            string? resolvedName = !string.IsNullOrWhiteSpace(customLotName)
                ? customLotName
                : (!string.IsNullOrWhiteSpace(assetLot?.PremadeLotName)
                    ? assetLot.PremadeLotName
                    : assetLot?.GetAddress());

            var blueprint = new LotBlueprint
            {
                SchemaVersion = 1,
                LotName = resolvedName,
                SourceLotGuid = canonicalGuid,
                OriginalLotTypeGuid = lotData.OriginalLotTypeGuid != 0
                    ? lotData.OriginalLotTypeGuid
                    : (assetLot?.Data?.LotTypeGUID ?? 0UL),
                PreservedCompanyGuids = lotData.PreservedCompanyGuids != null
                    ? new List<ulong>(lotData.PreservedCompanyGuids)
                    : new List<ulong>()
            };

            if (blueprint.PreservedCompanyGuids.Count == 0 && assetLot?.Data?.Companies != null)
            {
                foreach (ulong c in assetLot.Data.Companies)
                {
                    if (c != 0 && !blueprint.PreservedCompanyGuids.Contains(c))
                        blueprint.PreservedCompanyGuids.Add(c);
                }
            }

            foreach (var unit in lotData.Units)
            {
                OccupancyStatus defaultOcc;
                if (unit.Category == UnitCategory.Common)
                {
                    defaultOcc = OccupancyStatus.Unassigned;
                }
                else if (unit.IsTownOperated())
                {
                    defaultOcc = OccupancyStatus.Unassigned;
                }
                else if (unit.Occupancy == OccupancyStatus.ForRent || unit.Occupancy == OccupancyStatus.Rented)
                {
                    defaultOcc = OccupancyStatus.ForRent;
                }
                else
                {
                    defaultOcc = OccupancyStatus.ForSale;
                }

                var (totalRm, bedRm, bathRm) = Plugin.ZoneRegistry.GetUnitRoomCounts(canonicalGuid, unit);
                float unitArea = Plugin.ZoneRegistry.CalculateUnitSurfaceArea(canonicalGuid, unit);
                int estVal = Plugin.ZoneRegistry.CalculateUnitEstimatedValue(canonicalGuid, unit);

                var ub = new UnitBlueprint
                {
                    DisplayName = unit.DisplayName,
                    Category = unit.Category,
                    CommonAccess = unit.CommonAccess,
                    IsOfficeOrCompany = unit.IsOfficeOrCompany,
                    AssignedCompanyGuid = unit.AssignedCompanyGuid,
                    CommercialLotTypeGuid = unit.CommercialLotTypeGuid,
                    CommercialOpenHour = unit.CommercialOpenHour,
                    CommercialCloseHour = unit.CommercialCloseHour,
                    DefaultOccupancy = defaultOcc,
                    CustomSalePrice = unit.CustomSalePrice,
                    CachedEstimatedValue = estVal,
                    CachedAreaSqM = (float)Math.Round(unitArea, 1),
                    CachedTotalRooms = totalRm,
                    CachedBedrooms = bedRm,
                    CachedBathrooms = bathRm
                };

                if (defaultOcc == OccupancyStatus.ForRent && unit.Lease != null)
                {
                    ub.DefaultRentPerPeriod = unit.Lease.RentPerPeriod > 0 ? unit.Lease.RentPerPeriod : null;
                    ub.DefaultRentPeriodDays = unit.Lease.PeriodDays > 0 ? unit.Lease.PeriodDays : 7;
                    ub.DefaultSecurityDeposit = unit.Lease.SecurityDeposit > 0 ? unit.Lease.SecurityDeposit : null;
                }

                // Prefer live ZoneWallObject coordinates; fall back to stored FallbackAnchors if lot is impostor/unloaded.
                if (liveZonesById.Count > 0 && unit.ZoneInstanceIds.Count > 0)
                {
                    foreach (int zoneId in unit.ZoneInstanceIds)
                    {
                        if (!liveZonesById.TryGetValue(zoneId, out var zone) || zone == null)
                            continue;

                        Vector2 interiorXZ = ZoneRegistryService.GetZoneInteriorPointXZ(zone);
                        Vector3 worldAnchor = new(interiorXZ.x, zone.AveragePosition.y, interiorXZ.y);
                        Vector3 local = worldAnchor - lotCenter;
                        ub.LocalAnchors.Add(new LocalZoneAnchor
                        {
                            FloorLayer = zone.Layer,
                            LocalX = (float)Math.Round(local.x, 3),
                            LocalY = (float)Math.Round(local.y, 3),
                            LocalZ = (float)Math.Round(local.z, 3),
                            IsStaffOnly = unit.IsZoneStaffOnly(zoneId),
                            SourceZoneId = zoneId
                        });
                    }
                }
                else if (unit.FallbackAnchors != null && unit.FallbackAnchors.Count > 0)
                {
                    foreach (var anchor in unit.FallbackAnchors)
                    {
                        Vector3 world = new Vector3(anchor.X, anchor.Y, anchor.Z);
                        Vector3 local = world - lotCenter;
                        ub.LocalAnchors.Add(new LocalZoneAnchor
                        {
                            FloorLayer = anchor.FloorLayer,
                            LocalX = (float)Math.Round(local.x, 3),
                            LocalY = (float)Math.Round(local.y, 3),
                            LocalZ = (float)Math.Round(local.z, 3),
                            IsStaffOnly = anchor.IsStaffOnly,
                            SourceZoneId = 0
                        });
                    }
                }

                blueprint.Units.Add(ub);
            }

            return blueprint.Units.Count > 0 ? blueprint : null;
        }

        public void NotifyPremadeSaveStarted(ulong sourceLotGuid, string? premadeLotName, ulong overridePremadeGuid = 0)
        {
            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(sourceLotGuid);
            _pendingSave = new PendingPremadeSave
            {
                SourceLotGuid = canonical != 0 ? canonical : sourceLotGuid,
                OverridePremadeGuid = overridePremadeGuid,
                PremadeLotName = premadeLotName,
                CreatedAtUnscaledTime = Time.unscaledTime
            };
        }

        /// <summary>
        /// Called from AssetLot.WriteMetaFileData. If this premade lot is being freshly saved or overwritten
        /// from a multi-property lot, captures and caches its blueprint before writing the meta line.
        /// </summary>
        public void ResolveAndCacheForMetaWrite(AssetLot premadeLot)
        {
            if (premadeLot == null || !premadeLot.IsPremadeLot || premadeLot.GUID == 0)
                return;

            if (_pendingSave == null)
                return;

            // Expire stale pending saves after 20 seconds (thumbnail generation normally takes < 2s).
            if (Time.unscaledTime - _pendingSave.CreatedAtUnscaledTime > 20f)
            {
                _pendingSave = null;
                return;
            }

            bool matches =
                (_pendingSave.OverridePremadeGuid != 0 && _pendingSave.OverridePremadeGuid == premadeLot.GUID) ||
                (_pendingSave.OverridePremadeGuid == 0 &&
                 (string.IsNullOrEmpty(_pendingSave.PremadeLotName) ||
                  string.Equals(_pendingSave.PremadeLotName, premadeLot.PremadeLotName, StringComparison.OrdinalIgnoreCase)));

            if (!matches)
                return;

            ulong sourceGuid = _pendingSave.SourceLotGuid;
            string? lotName = premadeLot.PremadeLotName;
            _pendingSave = null;

            var blueprint = CaptureFromLiveLot(sourceGuid, lotName);
            if (blueprint != null)
            {
                string encoded = Encode(blueprint);
                _blueprintsByPremadeGuid[premadeLot.GUID] = blueprint;
                _encodedByPremadeGuid[premadeLot.GUID] = encoded;
                Plugin.Log.LogInfo($"[Blueprint] Embedded ParaEstate blueprint into premade lot '{lotName}' ({premadeLot.GUID}): {blueprint.Units.Count} units, {encoded.Length} chars.");
            }
            else
            {
                // Source lot is not multi-property: remove any stale blueprint if overwriting an old premade.
                ClearBlueprintForPremade(premadeLot.GUID);
            }
        }

        /// <summary>
        /// Called right after LotManager.LoadPremadeLot spawns the premade building's zones at lotCenter
        /// with identity rotation (before the player drags or rotates it).
        /// Captures direct ZoneWallObject references so any subsequent move/rotation is handled with zero math drift.
        /// </summary>
        public void OnPremadeLotLoadedForPlacement(AssetLot premadeLotAsset, ulong targetLotGuid)
        {
            _pendingPlacement = null;

            if (premadeLotAsset == null || targetLotGuid == 0)
                return;

            if (!TryGetBlueprint(premadeLotAsset, out var blueprint) || blueprint == null || blueprint.Units.Count == 0)
                return;

            ulong canonicalTarget = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(targetLotGuid);
            if (canonicalTarget == 0)
                canonicalTarget = targetLotGuid;

            Vector3 lotCenter = GetLotCenterWorld(canonicalTarget);
            var liveZones = Plugin.ZoneRegistry.GetLotWallZones(canonicalTarget);

            var pending = new PendingPremadePlacement
            {
                TargetLotGuid = canonicalTarget,
                PremadeLotGuid = premadeLotAsset.GUID,
                Blueprint = blueprint
            };

            var claimedZoneIds = new HashSet<int>();
            foreach (var ub in blueprint.Units)
            {
                var matchedList = new List<MatchedZoneEntry>();
                foreach (var anchor in ub.LocalAnchors)
                {
                    ZoneWallObject? matched = FindBestMatchingZone(liveZones, claimedZoneIds, lotCenter, anchor);
                    if (matched != null)
                    {
                        claimedZoneIds.Add(matched.InstanceID);
                        matchedList.Add(new MatchedZoneEntry
                        {
                            Zone = matched,
                            IsStaffOnly = anchor.IsStaffOnly
                        });
                    }
                }
                pending.MatchedZonesByUnit.Add(matchedList);
            }

            _pendingPlacement = pending;
            int totalMatched = pending.MatchedZonesByUnit.Sum(l => l.Count);
            Plugin.Log.LogInfo($"[Blueprint] Tracked premade placement '{premadeLotAsset.PremadeLotName}' on lot {canonicalTarget}: matched {totalMatched} rooms across {blueprint.Units.Count} units.");
        }

        /// <summary>
        /// Called when EndMoveLot finishes confirming the placement of a premade lot.
        /// Commits the tracked ZoneWallObjects (now at their final moved/rotated positions) into LotMultiPropertyData.
        /// </summary>
        public void OnPremadePlacementConfirmed()
        {
            if (_pendingPlacement == null)
                return;

            var pending = _pendingPlacement;
            _pendingPlacement = null;

            ulong canonicalGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(pending.TargetLotGuid);
            if (canonicalGuid == 0)
                canonicalGuid = pending.TargetLotGuid;

            var lotData = Plugin.SaveService.GetOrCreateLot(canonicalGuid);
            lotData.IsMultiPropertyEnabled = true;
            lotData.Units.Clear();

            if (pending.Blueprint.OriginalLotTypeGuid != 0)
                lotData.OriginalLotTypeGuid = pending.Blueprint.OriginalLotTypeGuid;

            if (pending.Blueprint.PreservedCompanyGuids != null && pending.Blueprint.PreservedCompanyGuids.Count > 0)
            {
                lotData.PreservedCompanyGuids = new List<ulong>(pending.Blueprint.PreservedCompanyGuids);
            }

            var liveZones = Plugin.ZoneRegistry.GetLotWallZones(canonicalGuid);
            var liveZonesById = liveZones.GroupBy(z => z.InstanceID).ToDictionary(g => g.Key, g => g.First());
            Vector3 lotCenter = GetLotCenterWorld(canonicalGuid);

            // If this lot is already owned by a household (e.g. player placing a building from the Library
            // onto their own lot), keep all non-Common, non-TownOp units owned by that household.
            ulong existingLotOwnerHh = 0;
            if (HouseholdManager.Instance != null)
            {
                existingLotOwnerHh = HouseholdManager.Instance.GetHouseholdOwnerOfLot(canonicalGuid)?.GUID ?? 0;
                if (existingLotOwnerHh == 0 && pending.TargetLotGuid != canonicalGuid)
                    existingLotOwnerHh = HouseholdManager.Instance.GetHouseholdOwnerOfLot(pending.TargetLotGuid)?.GUID ?? 0;
            }

            for (int i = 0; i < pending.Blueprint.Units.Count; i++)
            {
                var ub = pending.Blueprint.Units[i];
                var unit = CreateUnitFromBlueprint(ub);

                if (existingLotOwnerHh != 0 &&
                    unit.Category != UnitCategory.Common &&
                    !unit.IsTownOperated())
                {
                    unit.OwnerHouseholdGuid = existingLotOwnerHh;
                    unit.Occupancy = OccupancyStatus.OwnerOccupied;
                }

                var matchedEntries = i < pending.MatchedZonesByUnit.Count
                    ? pending.MatchedZonesByUnit[i]
                    : new List<MatchedZoneEntry>();

                foreach (var entry in matchedEntries)
                {
                    if (entry.Zone == null)
                        continue;

                    // Verify zone is still alive after EndMoveLot
                    if (!liveZonesById.TryGetValue(entry.Zone.InstanceID, out var liveZone))
                        liveZone = entry.Zone;

                    if (liveZone == null)
                        continue;

                    if (!unit.ZoneInstanceIds.Contains(liveZone.InstanceID))
                        unit.ZoneInstanceIds.Add(liveZone.InstanceID);

                    if (entry.IsStaffOnly && !unit.StaffOnlyZoneIds.Contains(liveZone.InstanceID))
                        unit.StaffOnlyZoneIds.Add(liveZone.InstanceID);

                    Vector2 interiorXZ = ZoneRegistryService.GetZoneInteriorPointXZ(liveZone);
                    unit.FallbackAnchors.Add(new ZoneAnchor
                    {
                        FloorLayer = liveZone.Layer,
                        X = interiorXZ.x,
                        Y = liveZone.AveragePosition.y,
                        Z = interiorXZ.y,
                        IsStaffOnly = entry.IsStaffOnly
                    });
                }

                // Fallback if no direct zone refs survived (e.g., all zones were regenerated)
                if (unit.ZoneInstanceIds.Count == 0 && ub.LocalAnchors.Count > 0)
                {
                    foreach (var anchor in ub.LocalAnchors)
                    {
                        Vector3 world = lotCenter + new Vector3(anchor.LocalX, anchor.LocalY, anchor.LocalZ);
                        unit.FallbackAnchors.Add(new ZoneAnchor
                        {
                            FloorLayer = anchor.FloorLayer,
                            X = world.x,
                            Y = world.y,
                            Z = world.z,
                            IsStaffOnly = anchor.IsStaffOnly
                        });
                    }
                }

                lotData.Units.Add(unit);
            }

            SyncCompaniesToAssetLot(canonicalGuid, lotData);
            Plugin.ZoneRegistry.RefreshLot(canonicalGuid);
            Plugin.LotIntegrity.CaptureAndAuditLotIntegrity(canonicalGuid);
            Plugin.SaveService.SaveCurrent();
            HouseholdManager.Instance?.RefreshPlayerLots();

            Plugin.Log.LogInfo($"[Blueprint] Applied blueprint to lot {canonicalGuid}: {lotData.Units.Count} units configured.");
            UnitEditorWindow.Instance?.ShowNotificationToast(
                Loc.T("blueprint.applied_toast", lotData.Units.Count));
        }

        public void OnPremadePlacementCancelled()
        {
            if (_pendingPlacement != null)
            {
                Plugin.Log.LogInfo($"[Blueprint] Cancelled pending premade placement for lot {_pendingPlacement.TargetLotGuid}.");
                _pendingPlacement = null;
            }
        }

        /// <summary>
        /// Directly applies a LotBlueprint to a town lot (used by NewGamePresetService).
        /// Works whether the lot is currently loaded in 3D or still represented as an impostor.
        /// </summary>
        public bool ApplyBlueprintDirectlyToLot(
            ulong targetLotGuid,
            LotBlueprint blueprint,
            bool preserveExistingVanillaOwner = false)
        {
            if (targetLotGuid == 0 || blueprint == null || blueprint.Units.Count == 0)
                return false;

            ulong canonicalGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(targetLotGuid);
            if (canonicalGuid == 0)
                canonicalGuid = targetLotGuid;

            ulong existingOwnerHh = 0;
            if (preserveExistingVanillaOwner && HouseholdManager.Instance != null)
            {
                existingOwnerHh = HouseholdManager.Instance.GetHouseholdOwnerOfLot(canonicalGuid)?.GUID ?? 0;
                if (existingOwnerHh == 0 && targetLotGuid != canonicalGuid)
                    existingOwnerHh = HouseholdManager.Instance.GetHouseholdOwnerOfLot(targetLotGuid)?.GUID ?? 0;
            }

            Vector3 lotCenter = GetLotCenterWorld(canonicalGuid);
            var liveZones = Plugin.ZoneRegistry.GetLotWallZones(canonicalGuid);
            var claimedZoneIds = new HashSet<int>();

            var lotData = Plugin.SaveService.GetOrCreateLot(canonicalGuid);
            lotData.IsMultiPropertyEnabled = true;
            lotData.Units.Clear();

            if (blueprint.OriginalLotTypeGuid != 0)
                lotData.OriginalLotTypeGuid = blueprint.OriginalLotTypeGuid;

            if (blueprint.PreservedCompanyGuids != null && blueprint.PreservedCompanyGuids.Count > 0)
                lotData.PreservedCompanyGuids = new List<ulong>(blueprint.PreservedCompanyGuids);

            bool assignedOwnerToPrimaryUnit = false;

            foreach (var ub in blueprint.Units)
            {
                var unit = CreateUnitFromBlueprint(ub);

                // In New Games, if a vanilla family already lives on this lot, keep them in the first Residential unit
                // as OwnerOccupied + Primary Home instead of evicting them.
                if (preserveExistingVanillaOwner &&
                    existingOwnerHh != 0 &&
                    !assignedOwnerToPrimaryUnit &&
                    unit.Category == UnitCategory.Residential)
                {
                    unit.OwnerHouseholdGuid = existingOwnerHh;
                    unit.Occupancy = OccupancyStatus.OwnerOccupied;
                    assignedOwnerToPrimaryUnit = true;

                    Plugin.SaveService.CurrentState.PrimaryHomes[existingOwnerHh] = new PrimaryHomeRef
                    {
                        LotGuid = canonicalGuid,
                        UnitId = unit.UnitId
                    };
                }

                foreach (var anchor in ub.LocalAnchors)
                {
                    Vector3 world = lotCenter + new Vector3(anchor.LocalX, anchor.LocalY, anchor.LocalZ);
                    unit.FallbackAnchors.Add(new ZoneAnchor
                    {
                        FloorLayer = anchor.FloorLayer,
                        X = world.x,
                        Y = world.y,
                        Z = world.z,
                        IsStaffOnly = anchor.IsStaffOnly
                    });

                    if (liveZones.Count > 0)
                    {
                        var matched = FindBestMatchingZone(liveZones, claimedZoneIds, lotCenter, anchor);
                        if (matched != null)
                        {
                            claimedZoneIds.Add(matched.InstanceID);
                            if (!unit.ZoneInstanceIds.Contains(matched.InstanceID))
                                unit.ZoneInstanceIds.Add(matched.InstanceID);
                            if (anchor.IsStaffOnly && !unit.StaffOnlyZoneIds.Contains(matched.InstanceID))
                                unit.StaffOnlyZoneIds.Add(matched.InstanceID);
                        }
                    }
                }

                lotData.Units.Add(unit);
            }

            SyncCompaniesToAssetLot(canonicalGuid, lotData);
            if (liveZones.Count > 0)
            {
                Plugin.ZoneRegistry.RefreshLot(canonicalGuid);
            }
            Plugin.LotIntegrity.CaptureAndAuditLotIntegrity(canonicalGuid);
            return true;
        }

        private static PropertyUnit CreateUnitFromBlueprint(UnitBlueprint ub)
        {
            var unit = new PropertyUnit
            {
                UnitId = Guid.NewGuid().ToString("N"),
                DisplayName = string.IsNullOrWhiteSpace(ub.DisplayName) ? "Unit" : ub.DisplayName,
                Category = ub.Category,
                CommonAccess = ub.CommonAccess,
                IsOfficeOrCompany = ub.IsOfficeOrCompany,
                AssignedCompanyGuid = ub.AssignedCompanyGuid,
                CommercialLotTypeGuid = ub.CommercialLotTypeGuid,
                CommercialOpenHour = ub.CommercialOpenHour,
                CommercialCloseHour = ub.CommercialCloseHour,
                OwnerHouseholdGuid = 0,
                Occupancy = ub.DefaultOccupancy,
                CustomSalePrice = ub.CustomSalePrice,
                CachedEstimatedValue = ub.CachedEstimatedValue,
                CachedAreaSqM = ub.CachedAreaSqM,
                CachedTotalRooms = ub.CachedTotalRooms,
                CachedBedrooms = ub.CachedBedrooms,
                CachedBathrooms = ub.CachedBathrooms
            };

            if (ub.DefaultOccupancy == OccupancyStatus.ForRent &&
                (ub.DefaultRentPerPeriod.HasValue || ub.DefaultSecurityDeposit.HasValue))
            {
                unit.Lease = new LeaseConfig
                {
                    TenantHouseholdGuid = 0,
                    RentPerPeriod = ub.DefaultRentPerPeriod ?? 0,
                    PeriodDays = ub.DefaultRentPeriodDays ?? 7,
                    SecurityDeposit = ub.DefaultSecurityDeposit ?? 0
                };
            }

            return unit;
        }

        private static ZoneWallObject? FindBestMatchingZone(
            List<ZoneWallObject> liveZones,
            HashSet<int> claimedZoneIds,
            Vector3 lotCenter,
            LocalZoneAnchor anchor)
        {
            if (liveZones.Count == 0)
                return null;

            // 1. Exact SourceZoneId match on the same floor layer if not already claimed.
            if (anchor.SourceZoneId != 0 && !claimedZoneIds.Contains(anchor.SourceZoneId))
            {
                var exact = liveZones.FirstOrDefault(z =>
                    z != null && z.InstanceID == anchor.SourceZoneId && z.Layer == anchor.FloorLayer);
                if (exact != null)
                    return exact;
            }

            // 2. Exact 2D polygon containment on the same floor layer (smallest-area tie-breaker for nested island rooms).
            Vector3 expectedWorld = lotCenter + new Vector3(anchor.LocalX, anchor.LocalY, anchor.LocalZ);
            ZoneWallObject? containedBest = null;
            float bestContainedArea = float.MaxValue;
            for (int i = 0; i < liveZones.Count; i++)
            {
                var z = liveZones[i];
                if (z == null || z.Layer != anchor.FloorLayer || claimedZoneIds.Contains(z.InstanceID))
                    continue;

                if (ZoneRegistryService.IsPointInsideZoneXZ(z, expectedWorld.x, expectedWorld.z) &&
                    z.SurfaceArea < bestContainedArea)
                {
                    bestContainedArea = z.SurfaceArea;
                    containedBest = z;
                }
            }

            if (containedBest != null)
                return containedBest;

            // 3. Fallback: closest unclaimed ZoneWallObject on the same floor layer to (lotCenter + localAnchor).
            ZoneWallObject? best = null;
            float bestDistSq = 16f; // 4.0m max radius

            for (int i = 0; i < liveZones.Count; i++)
            {
                var z = liveZones[i];
                if (z == null || z.Layer != anchor.FloorLayer || claimedZoneIds.Contains(z.InstanceID))
                    continue;

                float dx = z.AveragePosition.x - expectedWorld.x;
                float dz = z.AveragePosition.z - expectedWorld.z;
                float distSq = dx * dx + dz * dz;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    best = z;
                }
            }

            return best;
        }

        private static Vector3 GetLotCenterWorld(ulong lotGuid)
        {
            if (LotManager.Instance != null)
            {
                try
                {
                    return LotManager.Instance.GetLotPosition(lotGuid);
                }
                catch (Exception ex)
                {
                    // Fallback to perimeter average position below.
                    Plugin.LogVerbose("LotBlueprintService", ex);
                }
            }

            var allZones = ZoneManager.Instance?.AllZones;
            if (allZones != null)
            {
                for (int i = 0; i < allZones.Count; i++)
                {
                    if (allZones[i] is LotPerimeterZoneObject p &&
                        (p.RealLotGUID == lotGuid || p.LotGUID == lotGuid))
                    {
                        return p.AveragePosition;
                    }
                }
            }

            return Vector3.zero;
        }

        private static void SyncCompaniesToAssetLot(ulong canonicalGuid, LotMultiPropertyData lotData)
        {
            ulong liveGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalGuid);
            var assetLot = (liveGuid != 0 ? LotManager.Instance?.GetLotByGUID(liveGuid) : null)
                ?? LotManager.Instance?.GetLotByGUID(canonicalGuid);
            if (assetLot?.Data == null)
                return;

            var companies = new HashSet<ulong>();
            if (assetLot.Data.Companies != null)
            {
                foreach (ulong c in assetLot.Data.Companies)
                {
                    if (c != 0)
                        companies.Add(c);
                }
            }

            foreach (var unit in lotData.Units)
            {
                if (unit.AssignedCompanyGuid != 0)
                    companies.Add(unit.AssignedCompanyGuid);
            }

            if (lotData.PreservedCompanyGuids != null)
            {
                foreach (ulong c in lotData.PreservedCompanyGuids)
                {
                    if (c != 0)
                        companies.Add(c);
                }
            }

            if (companies.Count > 0)
            {
                assetLot.Data.Companies = companies.ToArray();
                assetLot.IsSaveDirty = true;
                lotData.PreservedCompanyGuids = companies.ToList();
            }
        }
    }
}
