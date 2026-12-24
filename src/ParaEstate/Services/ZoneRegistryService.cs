using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ParaEstate.Models;
using UnityEngine;

namespace ParaEstate.Services
{
    /// <summary>
    /// Represents which room zones sit on Side A and Side B of a wall segment.
    /// Used both for inspection and for Phase 3 Build Mode boundary-wall rules.
    /// </summary>
    public sealed class WallSideInfo
    {
        public int SegmentInstanceId { get; }
        public int? ZoneOnSideA { get; set; }
        public int? ZoneOnSideB { get; set; }

        public WallSideInfo(int segmentInstanceId)
        {
            SegmentInstanceId = segmentInstanceId;
        }
    }

    /// <summary>
    /// Maintains a live mapping of rooms (ZoneWallObject) and wall sides (Side A / Side B)
    /// per loaded lot, reconciles ZoneAnchors when rooms are rebuilt, and calculates unit values.
    /// </summary>
    public sealed class UnitAmenitiesReport
    {
        public bool HasShowerOrTub { get; set; }
        public bool HasToilet { get; set; }
        public bool HasSink { get; set; }
        public bool HasKitchen { get; set; }
        public bool HasBed { get; set; }
        public int TotalBeds { get; set; }
        public int BedCapacity { get; set; }
        public int Bedrooms { get; set; }
        public int Bathrooms { get; set; }

        public bool IsHabitableForRent =>
            HasShowerOrTub && HasToilet && HasSink && HasKitchen && HasBed;

        public List<string> GetMissingEssentials()
        {
            var missing = new List<string>(5);
            if (!HasShowerOrTub) missing.Add(Loc.T("amenity.shower"));
            if (!HasToilet) missing.Add(Loc.T("amenity.toilet"));
            if (!HasSink) missing.Add(Loc.T("amenity.sink"));
            if (!HasKitchen) missing.Add(Loc.T("amenity.kitchen"));
            if (!HasBed) missing.Add(Loc.T("amenity.bed"));
            return missing;
        }
    }

    public partial class ZoneRegistryService
    {
        private static readonly HarmonyLib.AccessTools.FieldRef<ItemObjectRoot, int>? ItemPriceFieldRef =
            CreateItemPriceFieldRef();

        private static HarmonyLib.AccessTools.FieldRef<ItemObjectRoot, int>? CreateItemPriceFieldRef()
        {
            try
            {
                return HarmonyLib.AccessTools.FieldRefAccess<ItemObjectRoot, int>("_price");
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("ZoneRegistryService.CreateItemPriceFieldRef", ex);
                return null;
            }
        }

        private sealed class RoomPolygonSnapshot
        {
            public string? UnitId { get; }
            public int FloorLayer { get; }
            public float SurfaceArea { get; }
            public bool IsStaffOnly { get; }
            public List<Vector2> PolygonXZ { get; }

            public RoomPolygonSnapshot(string? unitId, int floorLayer, float surfaceArea, bool isStaffOnly, List<Vector2> polygonXZ)
            {
                UnitId = unitId;
                FloorLayer = floorLayer;
                SurfaceArea = surfaceArea;
                IsStaffOnly = isStaffOnly;
                PolygonXZ = polygonXZ;
            }
        }

        internal sealed class CachedZoneGeometry
        {
            public ZoneWallObject Zone = null!;
            public int InstanceId;
            public int Layer;
            public float SurfaceArea;
            public float MinX;
            public float MaxX;
            public float MinZ;
            public float MaxZ;
            public float FloorY;
            public float RoomHeight;
            public Vector2[] PolyXZ = Array.Empty<Vector2>();
        }

        internal sealed class CachedLotGeometry
        {
            public ulong CanonicalLotGuid;
            public List<ZoneWallObject> SortedZones = new();
            public CachedZoneGeometry[] ZoneBounds = Array.Empty<CachedZoneGeometry>();
            public bool HasBounds;
            public float MinX;
            public float MaxX;
            public float MinZ;
            public float MaxZ;
            public List<(ItemObjectRoot Item, ItemObjectDoor Door)> CachedDoors = new();
            public bool DoorsCached;
        }

        private readonly Dictionary<ulong, Dictionary<int, WallSideInfo>> _wallSidesByLot = new();
        private readonly Dictionary<ulong, (string TargetUnitId, string SourceUnitId)> _pendingUnitMerges = new();
        private readonly Dictionary<ulong, List<RoomPolygonSnapshot>> _preUpdateRoomSnapshots = new();
        private readonly Dictionary<ulong, CachedLotGeometry> _lotGeometryCache = new();
        private readonly List<LotPerimeterZoneObject> _cachedPerimeters = new();
        private readonly Dictionary<ulong, ulong> _proxyToPerimeterGuid = new();
        private readonly Dictionary<ulong, ulong> _perimeterToProxyGuid = new();
        private readonly Dictionary<ulong, ulong> _lotToRealGuid = new();
        private readonly List<ulong> _scratchCandidateLots = new(8);
        private static readonly List<(ItemObjectRoot Item, ItemObjectDoor Door)> EmptyDoorsList = new(0);
        private ZoneManager? _indexedZoneManager;
        private int _indexedAllZonesCount = -1;

        public void Clear()
        {
            _wallSidesByLot.Clear();
            _pendingUnitMerges.Clear();
            _preUpdateRoomSnapshots.Clear();
            _lotGeometryCache.Clear();
            InvalidatePerimeterIndex();
        }

        public void InvalidatePerimeterIndex()
        {
            _cachedPerimeters.Clear();
            _proxyToPerimeterGuid.Clear();
            _perimeterToProxyGuid.Clear();
            _lotToRealGuid.Clear();
            _indexedZoneManager = null;
            _indexedAllZonesCount = -1;
        }

        public bool HasWallSideCache(ulong lotGuid)
        {
            ulong canonical = ResolveCanonicalLotGuid(lotGuid);
            return canonical != 0 && _wallSidesByLot.ContainsKey(canonical);
        }

        private void EnsurePerimeterIndexFresh()
        {
            var zm = ZoneManager.Instance;
            var allZones = zm?.AllZones;
            if (zm == null || allZones == null)
                return;

            if (_indexedZoneManager == zm && _indexedAllZonesCount == allZones.Count)
                return;

            _cachedPerimeters.Clear();
            _proxyToPerimeterGuid.Clear();
            _perimeterToProxyGuid.Clear();
            _lotToRealGuid.Clear();

            for (int i = 0; i < allZones.Count; i++)
            {
                if (allZones[i] is not LotPerimeterZoneObject lp || lp == null)
                    continue;

                _cachedPerimeters.Add(lp);

                ulong realGuid = lp.RealLotGUID;
                if (lp.LotGUID != 0 && realGuid != 0)
                    _lotToRealGuid[lp.LotGUID] = realGuid;

                if (lp.IsUsingProxyPremadeLot && lp.ProxyPremadeLotGUID != 0)
                {
                    if (lp.LotGUID != 0)
                    {
                        _proxyToPerimeterGuid[lp.ProxyPremadeLotGUID] = lp.LotGUID;
                        _perimeterToProxyGuid[lp.LotGUID] = lp.ProxyPremadeLotGUID;
                    }

                    if (realGuid != 0)
                        _lotToRealGuid[lp.ProxyPremadeLotGUID] = realGuid;
                }
            }

            _indexedZoneManager = zm;
            _indexedAllZonesCount = allZones.Count;
        }

        public IReadOnlyList<LotPerimeterZoneObject> GetCachedLotPerimeters()
        {
            EnsurePerimeterIndexFresh();
            return _cachedPerimeters;
        }

        /// <summary>
        /// Snapshots the 2D XZ polygons of all currently assigned rooms on the lot right before
        /// ZoneManager.UpdateZonesForLot destroys/splits/merges rooms, so any carved-out sub-room
        /// (even far from the original room's center) inherits its parent unit accurately.
        /// </summary>
        public void CapturePreUpdateRoomSnapshot(ulong lotGuid)
        {
            lotGuid = ResolveCanonicalLotGuid(lotGuid);
            if (lotGuid == 0)
                return;

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out var lotData) ||
                !lotData.IsMultiPropertyEnabled ||
                lotData.Units.Count == 0)
            {
                return;
            }

            var liveZones = GetLotWallZones(lotGuid);
            if (liveZones.Count == 0)
                return;

            var snapshots = new List<RoomPolygonSnapshot>(liveZones.Count);
            for (int i = 0; i < liveZones.Count; i++)
            {
                var zone = liveZones[i];
                if (zone == null || zone.Segments == null || zone.Segments.Count < 3)
                    continue;

                var unit = lotData.FindUnitByZoneId(zone.InstanceID);
                bool isStaffOnly = unit != null && unit.IsZoneStaffOnly(zone.InstanceID);

                var poly = ExtractCleanPolygonXZ(zone);
                if (poly.Count >= 3)
                {
                    snapshots.Add(new RoomPolygonSnapshot(unit?.UnitId, zone.Layer, zone.SurfaceArea, isStaffOnly, poly));
                }
            }

            if (snapshots.Count > 0)
            {
                _preUpdateRoomSnapshots[lotGuid] = snapshots;
            }
        }

        /// <summary>
        /// Checks whether deleting the given wall segment would tear down the boundary between
        /// two different private units owned by the same household. If so, queues an automatic
        /// merge to execute as soon as ZoneManager.UpdateZonesForLot recalculates the rooms.
        /// </summary>
        public void NotifyWallAboutToBeDeleted(SegmentObject? segment)
        {
            if (segment == null || segment.LotPlacedOnGUID == 0)
                return;

            ulong lotGuid = segment.LotPlacedOnGUID;
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out var lotData) ||
                !lotData.IsMultiPropertyEnabled)
            {
                return;
            }

            if (!TryGetWallSides(lotGuid, segment.InstanceID, out var sides) ||
                sides == null ||
                !sides.ZoneOnSideA.HasValue ||
                !sides.ZoneOnSideB.HasValue)
            {
                return;
            }

            var unitA = lotData.FindUnitByZoneId(sides.ZoneOnSideA.Value);
            var unitB = lotData.FindUnitByZoneId(sides.ZoneOnSideB.Value);
            if (unitA == null || unitB == null || unitA.UnitId == unitB.UnitId)
                return;

            if (unitA.Category == UnitCategory.Common || unitB.Category == UnitCategory.Common)
                return;

            // Merge automatically only when both units share the same owner (e.g. a household combining two owned units).
            if (unitA.OwnerHouseholdGuid == 0 || unitA.OwnerHouseholdGuid != unitB.OwnerHouseholdGuid)
                return;

            _pendingUnitMerges[lotGuid] = (unitA.UnitId, unitB.UnitId);
            Plugin.Log.LogInfo($"[UnitMerge] Queued automatic merge on lot {lotGuid}: '{unitB.DisplayName}' -> '{unitA.DisplayName}'.");
        }

        /// <summary>
        /// Resolves any lot GUID (perimeter LotGUID, town ProxyPremadeLotGUID, or temporary Build Mode proxy lot)
        /// to its canonical persistent key used in SaveService.CurrentState.Lots.
        /// </summary>
        public ulong ResolveCanonicalLotGuid(ulong lotGuid)
        {
            if (lotGuid == 0)
                return 0;

            var savedLots = Plugin.SaveService?.CurrentState?.Lots;
            if (savedLots != null && savedLots.ContainsKey(lotGuid))
                return lotGuid;

            if (LotManager.Instance != null)
            {
                var lot = LotManager.Instance.GetLotByGUID(lotGuid);
                if (lot != null && lot.IsProxyLot && lot.RealLotGUID != 0)
                {
                    if (savedLots != null && savedLots.ContainsKey(lot.RealLotGUID))
                        return lot.RealLotGUID;
                    lotGuid = lot.RealLotGUID;
                }
            }

            // O(1) lookup via cached perimeter index (replaces O(AllZones) linear scan).
            EnsurePerimeterIndexFresh();

            if (_proxyToPerimeterGuid.TryGetValue(lotGuid, out ulong perimeterGuid) && perimeterGuid != 0)
            {
                if (savedLots != null && savedLots.ContainsKey(lotGuid))
                    return lotGuid;
                return perimeterGuid;
            }

            if (savedLots != null &&
                _perimeterToProxyGuid.TryGetValue(lotGuid, out ulong proxyGuid) &&
                proxyGuid != 0 &&
                savedLots.ContainsKey(proxyGuid))
            {
                return proxyGuid;
            }

            return lotGuid;
        }

        /// <summary>
        /// Returns true if the given GUID corresponds to an actual registered AssetLot in AssetManager
        /// (as opposed to a town-only LotPerimeterZoneObject slot GUID, which would throw in ItemManager.DestroyAllItems).
        /// </summary>
        public static bool IsValidAssetLotGuid(ulong guid)
        {
            if (guid == 0)
                return false;

            if (AssetManager.Instance != null)
                return AssetManager.Instance.GetAsset(guid) is AssetLot;

            return LotManager.Instance?.GetLotByGUID(guid) != null;
        }

        /// <summary>
        /// Removes any non-AssetLot GUIDs (e.g. perimeter-only slot GUIDs) from a household's OwnedLots list.
        /// </summary>
        public static void SanitizeHouseholdOwnedLots(List<ulong>? ownedLots)
        {
            if (ownedLots == null || ownedLots.Count == 0 || AssetManager.Instance == null)
                return;

            for (int i = ownedLots.Count - 1; i >= 0; i--)
            {
                if (AssetManager.Instance.GetAsset(ownedLots[i]) is not AssetLot)
                {
                    ownedLots.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// Resolves a canonical lot GUID to the live AssetLot GUID where walls, rooms, and items
        /// are actually spawned at runtime (for town premade lots, this is LotPerimeterZoneObject.RealLotGUID / ProxyPremadeLotGUID).
        /// </summary>
        public ulong ResolveLiveAssetLotGuid(ulong lotGuid)
        {
            if (lotGuid == 0)
                return 0;

            EnsurePerimeterIndexFresh();
            if (_lotToRealGuid.TryGetValue(lotGuid, out ulong realGuid) && realGuid != 0)
                return realGuid;

            ulong proxy = TryFindLoadedProxyLotGuid(lotGuid);
            return proxy != 0 ? proxy : lotGuid;
        }

        /// <summary>
        /// If the given lot is still backed by a read-only town premade template (IsUsingProxyPremadeLot == true),
        /// materializes a per-savegame AssetLot copy in CurrentTown via LotManager.CopyProxyLot (at $0 extra cost)
        /// so all Build Mode edits on secondary/mixed-use lots are permanently persisted when saving the game.
        /// Returns the resulting canonical LotGUID.
        /// </summary>
        public ulong EnsureLotMaterializedInSave(ulong lotGuid)
        {
            ulong canonical = ResolveCanonicalLotGuid(lotGuid);
            if (canonical == 0 || LotManager.Instance == null || ZoneManager.Instance?.AllZones == null)
                return canonical;

            LotPerimeterZoneObject? targetPerimeter = null;
            var allZones = ZoneManager.Instance.AllZones;
            for (int i = 0; i < allZones.Count; i++)
            {
                if (allZones[i] is LotPerimeterZoneObject lp && lp != null && lp.IsUsingProxyPremadeLot &&
                    (lp.LotGUID == canonical || lp.ProxyPremadeLotGUID == canonical))
                {
                    targetPerimeter = lp;
                    break;
                }
            }

            if (targetPerimeter == null || targetPerimeter.ProxyPremadeLotGUID == 0)
                return canonical;

            ulong oldLotGuid = targetPerimeter.LotGUID;
            ulong oldProxyGuid = targetPerimeter.ProxyPremadeLotGUID;

            // Flush any live edits already made in the scene into the proxy lot's Data in LOT-LOCAL coordinates
            // (isPremade = true!) because CopyProxyLot will subsequently add lotPerimeter.AveragePosition to every
            // node and item. Only do this if the proxy lot is currently loaded (not an impostor).
            var proxyAsset = LotManager.Instance.GetLotByGUID(oldProxyGuid);
            if (proxyAsset != null && GetLotWallZones(oldProxyGuid).Count > 0)
            {
                try
                {
                    LotManager.Instance.FetchLotData(proxyAsset, true);
                    LotManager.Instance.FetchItems(proxyAsset, true);
                }
                catch (Exception ex)
                {
                    Plugin.LogVerbose("ZoneRegistryService", ex);
                }
            }

            int moneyBefore = MoneyManager.Instance != null ? MoneyManager.Instance.Money : 0;

            ulong newLotGuid = 0;
            try
            {
                newLotGuid = LotManager.Instance.CopyProxyLot(oldLotGuid, oldProxyGuid, 0);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[ZoneRegistry] CopyProxyLot failed for lot {oldLotGuid}: {ex.Message}");
                return canonical;
            }

            // CopyProxyLot adjusts MoneyManager for vanilla full-lot purchase; revert any money delta since
            // unit purchase/rent handles the exact unit price separately.
            if (MoneyManager.Instance != null && MoneyManager.Instance.Money != moneyBefore)
            {
                int delta = moneyBefore - MoneyManager.Instance.Money;
                MoneyManager.Instance.ChangeMoney(delta, 0, nameof(EnsureLotMaterializedInSave), string.Empty, 0, false);
            }

            if (newLotGuid != 0)
            {
                // CopyProxyLot only bulldozes oldLotGuid (the perimeter slot) and leaves live 3D walls/items
                // spawned under oldProxyGuid in the scene, causing duplicate overlapping walls (Z-fighting)
                // when CreateRequest loads newLotGuid. Cleanly clear oldProxyGuid's live scene objects now.
                if (oldProxyGuid != 0 && oldProxyGuid != newLotGuid)
                {
                    try
                    {
                        LotManager.Instance.BulldozeLot(oldProxyGuid, 0, true, true, true, false);
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogWarning($"[ZoneRegistry] Cleanup bulldoze of old proxy {oldProxyGuid} skipped: {ex.Message}");
                    }
                }

                MigrateLotKeyIfNeeded(oldLotGuid, oldProxyGuid, newLotGuid);
                LotManager.Instance.SetLotAssetOrTownLotSaveDirty(newLotGuid);
                // Critical: CopyProxyLot updates LotPerimeterZoneObject (IsUsingProxyPremadeLot = false, LotGUID = newLotGuid)
                // inside CurrentTown.LotPerimeters, but does NOT mark LotPerimeters.IsSaveDirty = true (vanilla UILotInfo.BuyLot
                // does that explicitly). Without this flag, Paralives skips writing the .lotperimeters asset on save and the lot
                // reverts to the old read-only proxy GUID upon reload!
                if (TownManager.Instance?.CurrentTown != null)
                {
                    TownManager.Instance.CurrentTown.IsSaveDirty = true;
                    if (TownManager.Instance.CurrentTown.LotPerimeters != null)
                        TownManager.Instance.CurrentTown.LotPerimeters.IsSaveDirty = true;
                }
                if (SavedGameManager.Instance?.CurrentSavedGame != null)
                {
                    SavedGameManager.Instance.CurrentSavedGame.IsSaveDirty = true;
                }
                Plugin.Log.LogInfo($"[ZoneRegistry] Materialized town premade lot {oldLotGuid} (proxy {oldProxyGuid}) -> savegame lot {newLotGuid} (CurrentTown marked dirty).");
                return newLotGuid;
            }

            return canonical;
        }

        /// <summary>
        /// Migrates multi-property configuration if Paralives replaces a proxy premade lot with a new savegame LotGUID via CopyProxyLot.
        /// </summary>
        public void MigrateLotKeyIfNeeded(ulong oldLotGuid, ulong oldProxyGuid, ulong newLotGuid)
        {
            if (newLotGuid == 0)
                return;

            bool changed = false;
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots != null && !lots.ContainsKey(newLotGuid))
            {
                if (oldLotGuid != 0 && lots.TryGetValue(oldLotGuid, out var dataFromLot))
                {
                    lots.Remove(oldLotGuid);
                    dataFromLot.LotGuid = newLotGuid;
                    lots[newLotGuid] = dataFromLot;
                    changed = true;
                    Plugin.Log.LogInfo($"[ZoneRegistry] Migrated multi-property lot key {oldLotGuid} -> {newLotGuid}");
                }
                else if (oldProxyGuid != 0 && lots.TryGetValue(oldProxyGuid, out var dataFromProxy))
                {
                    lots.Remove(oldProxyGuid);
                    dataFromProxy.LotGuid = newLotGuid;
                    lots[newLotGuid] = dataFromProxy;
                    changed = true;
                    Plugin.Log.LogInfo($"[ZoneRegistry] Migrated multi-property proxy lot key {oldProxyGuid} -> {newLotGuid}");
                }
            }

            var primaryHomes = Plugin.SaveService?.CurrentState?.PrimaryHomes;
            if (primaryHomes != null)
            {
                foreach (var kvp in primaryHomes)
                {
                    var pref = kvp.Value;
                    if (pref == null || pref.LotGuid == newLotGuid)
                        continue;

                    if ((oldLotGuid != 0 && pref.LotGuid == oldLotGuid) ||
                        (oldProxyGuid != 0 && pref.LotGuid == oldProxyGuid))
                    {
                        pref.LotGuid = newLotGuid;
                        changed = true;
                    }
                }
            }

            if (oldLotGuid != 0 && oldLotGuid != newLotGuid)
            {
                if (_wallSidesByLot.TryGetValue(oldLotGuid, out var oldWalls))
                {
                    _wallSidesByLot.Remove(oldLotGuid);
                    _wallSidesByLot[newLotGuid] = oldWalls;
                }
                _lotGeometryCache.Remove(oldLotGuid);
            }
            if (oldProxyGuid != 0 && oldProxyGuid != newLotGuid)
            {
                if (_wallSidesByLot.TryGetValue(oldProxyGuid, out var proxyWalls) && !_wallSidesByLot.ContainsKey(newLotGuid))
                    _wallSidesByLot[newLotGuid] = proxyWalls;
                _wallSidesByLot.Remove(oldProxyGuid);
                _lotGeometryCache.Remove(oldProxyGuid);
            }
            InvalidatePerimeterIndex();

            if (changed)
            {
                Plugin.SaveService!.SaveCurrent();
            }
        }

        /// <summary>
        /// Returns all non-global wall zones (rooms) currently loaded on the specified lot.
        /// Transparently resolves temporary Build Mode proxy lots when editing a non-owned lot.
        /// </summary>
        public List<ZoneWallObject> GetLotWallZones(ulong lotGuid)
        {
            var result = new List<ZoneWallObject>();
            if (lotGuid == 0 || ZoneManager.Instance == null)
                return result;

            var zones = ZoneManager.Instance.GetLotZones(lotGuid);
            if (zones == null || !zones.Any(z => z is ZoneWallObject wz && wz != null && !wz.IsGlobal))
            {
                ulong proxyGuid = TryFindLoadedProxyLotGuid(lotGuid);
                if (proxyGuid != 0 && proxyGuid != lotGuid)
                {
                    zones = ZoneManager.Instance.GetLotZones(proxyGuid);
                }
            }

            if (zones == null)
                return result;

            foreach (var zone in zones)
            {
                if (zone is ZoneWallObject wallZone && wallZone != null && !wallZone.IsGlobal)
                {
                    result.Add(wallZone);
                }
            }

            result.Sort((a, b) =>
            {
                int layerCmp = a.Layer.CompareTo(b.Layer);
                return layerCmp != 0 ? layerCmp : a.InstanceID.CompareTo(b.InstanceID);
            });

            return result;
        }

        private static ulong TryFindLoadedProxyLotGuid(ulong realLotGuid)
        {
            if (realLotGuid == 0 || LotManager.Instance == null)
                return 0;

            try
            {
                ulong proxy = LotManager.Instance.GetProxyLot(realLotGuid);
                if (proxy != 0 && proxy != realLotGuid)
                    return proxy;
            }
            catch (Exception ex)
            {
                // Ignore if GetProxyLot throws when no proxy is active.
                Plugin.LogVerbose("ZoneRegistryService", ex);
            }

            if (LotManager.Instance.Lots != null)
            {
                foreach (var lot in LotManager.Instance.Lots)
                {
                    if (lot != null && lot.IsProxyLot && lot.RealLotGUID == realLotGuid && lot.GUID != 0)
                        return lot.GUID;
                }
            }

            return 0;
        }

        /// <summary>
        /// Rebuilds the SegmentInstanceID -> (ZoneSideA, ZoneSideB) map for a lot
        /// and reconciles saved unit zone references via FallbackAnchors.
        /// </summary>
        public void RefreshLot(ulong lotGuid)
        {
            lotGuid = ResolveCanonicalLotGuid(lotGuid);
            if (lotGuid == 0)
                return;

            var wallZones = GetLotWallZones(lotGuid);
            var wallMap = new Dictionary<int, WallSideInfo>();

            foreach (var zone in wallZones)
            {
                if (zone.Segments == null)
                    continue;

                foreach (var zs in zone.Segments)
                {
                    if (zs?.Segment == null)
                        continue;

                    int segId = zs.Segment.InstanceID;
                    if (!wallMap.TryGetValue(segId, out var sideInfo))
                    {
                        sideInfo = new WallSideInfo(segId);
                        wallMap[segId] = sideInfo;
                    }

                    bool isSideA = ResolveZoneWallSideIsA(zs, zone);
                    if (isSideA)
                        sideInfo.ZoneOnSideA = zone.InstanceID;
                    else
                        sideInfo.ZoneOnSideB = zone.InstanceID;
                }
            }

            _wallSidesByLot[lotGuid] = wallMap;
            RebuildLotGeometryCache(lotGuid, wallZones);
            ProcessPendingUnitMerge(lotGuid);
            ReconcileUnitZones(lotGuid, wallZones);
            MarkLotPlatformsMaterialDirty(wallZones);
        }

        private CachedLotGeometry RebuildLotGeometryCache(ulong canonicalLotGuid, List<ZoneWallObject> wallZones)
        {
            var geom = new CachedLotGeometry
            {
                CanonicalLotGuid = canonicalLotGuid,
                SortedZones = wallZones
            };

            if (wallZones.Count > 0)
            {
                var list = new List<CachedZoneGeometry>(wallZones.Count);
                float lotMinX = float.MaxValue;
                float lotMaxX = float.MinValue;
                float lotMinZ = float.MaxValue;
                float lotMaxZ = float.MinValue;

                for (int i = 0; i < wallZones.Count; i++)
                {
                    var zone = wallZones[i];
                    if (zone == null || zone.IsGlobal || zone.Segments == null || zone.Segments.Count < 3)
                        continue;

                    int segCount = zone.Segments.Count;
                    var poly = new List<Vector2>(segCount);
                    float zMinX = float.MaxValue;
                    float zMaxX = float.MinValue;
                    float zMinZ = float.MaxValue;
                    float zMaxZ = float.MinValue;

                    for (int s = 0; s < segCount; s++)
                    {
                        var node = zone.Segments[s]?.FirstNode;
                        if (node == null)
                            continue;

                        Vector3 p = node.Position;
                        poly.Add(new Vector2(p.x, p.z));
                        if (p.x < zMinX) zMinX = p.x;
                        if (p.x > zMaxX) zMaxX = p.x;
                        if (p.z < zMinZ) zMinZ = p.z;
                        if (p.z > zMaxZ) zMaxZ = p.z;
                    }

                    if (poly.Count < 3)
                        continue;

                    float floorY = GetZoneFloorWorldY(zone);
                    float roomHeight = GetZoneRoomHeight(zone, floorY);
                    list.Add(new CachedZoneGeometry
                    {
                        Zone = zone,
                        InstanceId = zone.InstanceID,
                        Layer = zone.Layer,
                        SurfaceArea = zone.SurfaceArea,
                        MinX = zMinX,
                        MaxX = zMaxX,
                        MinZ = zMinZ,
                        MaxZ = zMaxZ,
                        FloorY = floorY,
                        RoomHeight = roomHeight,
                        PolyXZ = poly.ToArray()
                    });

                    if (zMinX < lotMinX) lotMinX = zMinX;
                    if (zMaxX > lotMaxX) lotMaxX = zMaxX;
                    if (zMinZ < lotMinZ) lotMinZ = zMinZ;
                    if (zMaxZ > lotMaxZ) lotMaxZ = zMaxZ;
                }

                if (list.Count > 0)
                {
                    geom.ZoneBounds = list.ToArray();
                    geom.HasBounds = true;
                    // Expand lot AABB by 2.0m for safe conservative overlap gating.
                    geom.MinX = lotMinX - 2.0f;
                    geom.MaxX = lotMaxX + 2.0f;
                    geom.MinZ = lotMinZ - 2.0f;
                    geom.MaxZ = lotMaxZ + 2.0f;
                }
            }

            _lotGeometryCache[canonicalLotGuid] = geom;
            return geom;
        }

        private CachedLotGeometry? GetOrBuildLotGeometry(ulong canonicalLotGuid)
        {
            if (canonicalLotGuid == 0)
                return null;

            if (_lotGeometryCache.TryGetValue(canonicalLotGuid, out var existing))
            {
                // Verify zones haven't been destroyed (e.g. lot unloaded/reloaded).
                if (existing.ZoneBounds.Length == 0 || existing.ZoneBounds[0].Zone != null)
                    return existing;
            }

            var zones = GetLotWallZones(canonicalLotGuid);
            return RebuildLotGeometryCache(canonicalLotGuid, zones);
        }

        public bool IsPointNearAnyMultiPropertyLotXZ(Vector3 worldPos)
        {
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return false;

            float x = worldPos.x;
            float z = worldPos.z;

            foreach (var kvp in lots)
            {
                var ld = kvp.Value;
                if (ld == null || !ld.IsMultiPropertyEnabled)
                    continue;

                var geom = GetOrBuildLotGeometry(kvp.Key);
                if (geom == null || !geom.HasBounds)
                    continue;

                if (x >= geom.MinX && x <= geom.MaxX && z >= geom.MinZ && z <= geom.MaxZ)
                    return true;
            }

            return false;
        }

        public bool DoesSegmentOverlapAnyMultiPropertyLotXZ(Vector3 a, Vector3 b)
        {
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return false;

            float minX = a.x < b.x ? a.x : b.x;
            float maxX = a.x > b.x ? a.x : b.x;
            float minZ = a.z < b.z ? a.z : b.z;
            float maxZ = a.z > b.z ? a.z : b.z;

            foreach (var kvp in lots)
            {
                var ld = kvp.Value;
                if (ld == null || !ld.IsMultiPropertyEnabled)
                    continue;

                var geom = GetOrBuildLotGeometry(kvp.Key);
                if (geom == null || !geom.HasBounds)
                    continue;

                if (maxX >= geom.MinX && minX <= geom.MaxX && maxZ >= geom.MinZ && minZ <= geom.MaxZ)
                    return true;
            }

            return false;
        }

        public bool DoesBoundsOverlapAnyMultiPropertyLotXZ(float minX, float maxX, float minZ, float maxZ)
        {
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return false;

            foreach (var kvp in lots)
            {
                var ld = kvp.Value;
                if (ld == null || !ld.IsMultiPropertyEnabled)
                    continue;

                var geom = GetOrBuildLotGeometry(kvp.Key);
                if (geom == null || !geom.HasBounds)
                    continue;

                if (maxX >= geom.MinX && minX <= geom.MaxX && maxZ >= geom.MinZ && minZ <= geom.MaxZ)
                    return true;
            }

            return false;
        }

        public IReadOnlyList<(ItemObjectRoot Item, ItemObjectDoor Door)> GetLotDoors(ulong canonicalLotGuid)
        {
            if (canonicalLotGuid == 0)
                return EmptyDoorsList;

            var geom = GetOrBuildLotGeometry(canonicalLotGuid);
            if (geom == null)
                return EmptyDoorsList;

            if (geom.DoorsCached)
            {
                // Quick sanity check that cached items haven't been destroyed.
                bool allValid = true;
                for (int i = 0; i < geom.CachedDoors.Count; i++)
                {
                    if (geom.CachedDoors[i].Item == null || geom.CachedDoors[i].Door == null)
                    {
                        allValid = false;
                        break;
                    }
                }
                if (allValid)
                    return geom.CachedDoors;
            }

            geom.CachedDoors.Clear();
            ulong liveLot = ResolveLiveAssetLotGuid(canonicalLotGuid);
            var assetLot = LotManager.Instance?.GetLotByGUID(liveLot != 0 ? liveLot : canonicalLotGuid)
                ?? LotManager.Instance?.GetLotByGUID(canonicalLotGuid);

            if (assetLot?.LoadedItems != null)
            {
                foreach (var item in assetLot.LoadedItems.Values)
                {
                    if (item == null || item.WallSectionPlacedOn?.Wall == null)
                        continue;

                    var door = item.GetComponentInChildren<ItemObjectDoor>();
                    if (door != null && door.Links != null && door.Links.Count > 0)
                    {
                        geom.CachedDoors.Add((item, door));
                    }
                }
            }

            geom.DoorsCached = true;
            return geom.CachedDoors;
        }

        private static void MarkLotPlatformsMaterialDirty(List<ZoneWallObject> wallZones)
        {
            var dirtyMaterials = ZoneManager.Instance?.DirtyPlatformMaterials;
            if (dirtyMaterials == null)
                return;

            for (int i = 0; i < wallZones.Count; i++)
            {
                var platforms = wallZones[i]?.Platforms;
                if (platforms == null)
                    continue;

                for (int p = 0; p < platforms.Count; p++)
                {
                    var plat = platforms[p];
                    if (plat != null && !dirtyMaterials.Contains(plat))
                    {
                        dirtyMaterials.Add(plat);
                    }
                }
            }
        }

        /// <summary>
        /// Geometrically determines whether a room zone sits on Side A or Side B of a wall segment
        /// using the wall section's SideA/SideB renderers, falling back to ZoneSegment.FromAToB.
        /// </summary>
        private static bool ResolveZoneWallSideIsA(ZoneSegment zs, ZoneWallObject zone)
        {
            if (zs.Segment is SegmentWallObject wall && wall.WallSections != null)
            {
                foreach (var sec in wall.WallSections)
                {
                    if (sec?.SideA?.MeshRenderer == null || sec.SideB?.MeshRenderer == null)
                        continue;

                    Vector3 centerA = sec.SideA.MeshRenderer.bounds.center;
                    Vector3 centerB = sec.SideB.MeshRenderer.bounds.center;
                    Vector3 dirBToA = new Vector3(centerA.x - centerB.x, 0f, centerA.z - centerB.z);
                    if (dirBToA.sqrMagnitude <= 1e-6f)
                        continue;

                    dirBToA.Normalize();
                    Vector3 mid = (centerA + centerB) * 0.5f;
                    Vector3 probeA = mid + dirBToA * 0.35f;
                    Vector3 probeB = mid - dirBToA * 0.35f;

                    bool inA = IsPointInsideZoneXZ(zone, probeA.x, probeA.z);
                    bool inB = IsPointInsideZoneXZ(zone, probeB.x, probeB.z);
                    if (inA && !inB)
                        return true;
                    if (inB && !inA)
                        return false;
                }
            }

            return zs.FromAToB;
        }

        private void ProcessPendingUnitMerge(ulong lotGuid)
        {
            if (!_pendingUnitMerges.TryGetValue(lotGuid, out var pending))
                return;

            _pendingUnitMerges.Remove(lotGuid);

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out var lotData))
                return;

            var targetUnit = lotData.Units.FirstOrDefault(u => u.UnitId == pending.TargetUnitId);
            var sourceUnit = lotData.Units.FirstOrDefault(u => u.UnitId == pending.SourceUnitId);
            if (targetUnit == null || sourceUnit == null || targetUnit.UnitId == sourceUnit.UnitId)
                return;

            if (Plugin.Ownership.TryMergeUnits(lotGuid, targetUnit, sourceUnit, out string message))
            {
                UI.UnitEditorWindow.Instance?.ShowAccessToast(message);
            }
        }

        public int GetMappedWallCount(ulong lotGuid)
        {
            return _wallSidesByLot.TryGetValue(lotGuid, out var map) ? map.Count : 0;
        }

        public bool TryGetWallSides(ulong lotGuid, int segmentInstanceId, out WallSideInfo? info)
        {
            if (_wallSidesByLot.TryGetValue(lotGuid, out var map) &&
                map.TryGetValue(segmentInstanceId, out info))
            {
                return true;
            }

            info = null;
            return false;
        }
    }
}
