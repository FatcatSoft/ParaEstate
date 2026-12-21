using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ParaEstate.Models;
using UnityEngine;

namespace ParaEstate.Services
{
    public partial class ZoneRegistryService
    {
        /// <summary>
        /// Attempts to detect the lot the player is currently viewing or playing on.
        /// Handles owned lots, non-owned lots edited via Build Mode proxy lots, and town/rabbit-hole
        /// lots currently rendered as impostors (0 loaded wall zones).
        /// </summary>
        public ulong TryDetectActiveLotGuid()
        {
            if (LotManager.Instance == null)
                return 0;

            ulong fallbackCameraLot = 0;

            // 0. If UILotInfo is currently open on a specific lot, respect it immediately.
            try
            {
                var uiLotInfo = global::UI.Instance != null ? global::UI.GetOrNull<UILotInfo>(0, false) : null;
                if (uiLotInfo != null && uiLotInfo.IsVisible)
                {
                    ulong infoLot = ResolveCanonicalLotGuid(uiLotInfo.GetLotGUID());
                    if (infoLot != 0)
                        return infoLot;
                }
            }
            catch (Exception ex)
            {
                // Ignore if UI is not initialized.
                Plugin.LogVerbose("ZoneRegistryService", ex);
            }

            // 1. Check if a player is currently editing a lot in Build Mode / looking directly at a lot.
            var players = PlayerManager.Instance?.Players;
            if (players != null && players.Count > 0 && players[0] != null)
            {
                ulong camLot = ResolveCanonicalLotGuid(players[0].CameraLookingAtLotGUID);
                if (camLot != 0)
                {
                    if (GetLotWallZones(camLot).Count > 0)
                        return camLot;
                    fallbackCameraLot = camLot;
                }
            }

            // 2. Raycast from center of main camera (RaycastAll so overhead wires/roof colliders don't mask floors).
            var cam = Camera.main;
            if (cam != null)
            {
                var ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
                var hits = Physics.RaycastAll(ray, 500f);
                Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

                foreach (var hit in hits)
                {
                    var renderer = hit.collider.GetComponent<ZoneWallPlatformRenderer>()
                        ?? hit.collider.GetComponentInParent<ZoneWallPlatformRenderer>();
                    if (renderer?.WallZonePlatform?.WallZone != null)
                    {
                        ulong hitLot = ResolveCanonicalLotGuid(renderer.WallZonePlatform.WallZone.LotPlacedOnGUID);
                        if (hitLot != 0 && GetLotWallZones(hitLot).Count > 0)
                            return hitLot;
                    }

                    var wallRenderer = hit.collider.GetComponent<SegmentWallSectionRenderer>()
                        ?? hit.collider.GetComponentInParent<SegmentWallSectionRenderer>();
                    if (wallRenderer?.WallSection?.Wall != null)
                    {
                        ulong wallLot = ResolveCanonicalLotGuid(wallRenderer.WallSection.Wall.LotPlacedOnGUID);
                        if (wallLot != 0 && GetLotWallZones(wallLot).Count > 0)
                            return wallLot;
                    }

                    ulong posLot = ResolveCanonicalLotGuid(LotManager.Instance.GetLotFromPosition(hit.point));
                    if (posLot != 0)
                    {
                        if (GetLotWallZones(posLot).Count > 0)
                            return posLot;
                        if (fallbackCameraLot == 0)
                            fallbackCameraLot = posLot;
                    }
                }
            }

            // 2b. Check HybridCamera FreeCamera LookTarget position (works reliably even on impostor/rabbit-hole lots).
            if (fallbackCameraLot == 0)
            {
                try
                {
                    var lookTarget = PlayerManager.Instance?.HybridPlayer1?.HybridCamera?.FreeCamera?.LookTarget;
                    if (lookTarget != null)
                    {
                        ulong targetLot = ResolveCanonicalLotGuid(LotManager.Instance.GetLotFromPosition(lookTarget.position));
                        if (targetLot != 0)
                        {
                            if (GetLotWallZones(targetLot).Count > 0)
                                return targetLot;
                            fallbackCameraLot = targetLot;
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Ignore if HybridCamera is not available.
                    Plugin.LogVerbose("ZoneRegistryService", ex);
                }
            }

            // If the camera is clearly looking at a town lot (even an impostor/rabbit-hole lot), return it!
            if (fallbackCameraLot != 0)
                return fallbackCameraLot;

            // 3. If a Build Mode proxy lot is currently active, prefer its RealLotGUID.
            if (LotManager.Instance.Lots != null)
            {
                foreach (var lot in LotManager.Instance.Lots)
                {
                    if (lot != null && lot.IsProxyLot && lot.RealLotGUID != 0 &&
                        GetLotWallZones(lot.RealLotGUID).Count > 0)
                    {
                        return lot.RealLotGUID;
                    }
                }
            }

            // 4. Fallback to loaded editable lot closest to camera (or first with active zones).
            var editableLots = GetLoadedEditableLots();
            if (editableLots.Count > 0)
            {
                if (cam != null)
                {
                    Vector3 camPos = cam.transform.position;
                    AssetLot? closest = null;
                    float bestDistSq = float.MaxValue;
                    foreach (var lot in editableLots)
                    {
                        Vector3 lotPos = LotManager.Instance.GetLotPosition(lot.GUID);
                        float distSq = (lotPos - camPos).sqrMagnitude;
                        if (distSq < bestDistSq)
                        {
                            bestDistSq = distSq;
                            closest = lot;
                        }
                    }

                    if (closest != null)
                        return ResolveCanonicalLotGuid(closest.GUID);
                }

                return ResolveCanonicalLotGuid(editableLots[0].GUID);
            }

            // 5. Final fallback to current player household's first owned lot.
            if (HouseholdManager.Instance != null &&
                HouseholdManager.Instance.CurrentPlayerHouseholdLotGUIDs != null &&
                HouseholdManager.Instance.CurrentPlayerHouseholdLotGUIDs.Count > 0)
            {
                return ResolveCanonicalLotGuid(HouseholdManager.Instance.CurrentPlayerHouseholdLotGUIDs[0]);
            }

            return 0;
        }

        /// <summary>
        /// Returns all loaded lots that currently have at least one active wall zone
        /// (including real lots edited via Build Mode proxy lots and loaded town premade proxy lots).
        /// </summary>
        public List<AssetLot> GetLoadedEditableLots()
        {
            var result = new List<AssetLot>();
            var seen = new HashSet<ulong>();
            if (LotManager.Instance?.Lots == null)
                return result;

            // 1. Scan active town LotPerimeterZoneObjects first so loaded premade proxy lots (e.g. Chez Maurice)
            //    are included alongside materialized/owned lots.
            var allZones = ZoneManager.Instance?.AllZones;
            if (allZones != null)
            {
                for (int i = 0; i < allZones.Count; i++)
                {
                    if (allZones[i] is not LotPerimeterZoneObject lp || lp == null || lp.IsGlobal)
                        continue;

                    ulong realGuid = lp.RealLotGUID != 0 ? lp.RealLotGUID : lp.LotGUID;
                    ulong canonicalGuid = ResolveCanonicalLotGuid(realGuid);
                    if (canonicalGuid == 0 || !seen.Add(canonicalGuid))
                        continue;

                    if (GetLotWallZones(canonicalGuid).Count > 0)
                    {
                        var liveLot = LotManager.Instance.GetLotByGUID(realGuid)
                            ?? LotManager.Instance.GetLotByGUID(canonicalGuid);
                        if (liveLot != null)
                            result.Add(liveLot);
                    }
                }
            }

            // 2. Include any remaining non-premade loaded lots (e.g. Build Mode proxy lots).
            foreach (var lot in LotManager.Instance.Lots)
            {
                if (lot == null || lot.IsPremadeLot)
                    continue;

                ulong canonicalGuid = ResolveCanonicalLotGuid(lot.IsProxyLot && lot.RealLotGUID != 0 ? lot.RealLotGUID : lot.GUID);
                if (canonicalGuid == 0 || !seen.Add(canonicalGuid))
                    continue;

                if (GetLotWallZones(canonicalGuid).Count > 0)
                {
                    var realLot = LotManager.Instance.GetLotByGUID(canonicalGuid) ?? lot;
                    result.Add(realLot);
                }
            }

            return result;
        }

        private void ReconcileUnitZones(ulong lotGuid, List<ZoneWallObject> liveZones)
        {
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out var lotData))
                return;

            if (liveZones.Count == 0 || lotData.Units.Count == 0)
                return;

            var liveZonesById = new Dictionary<int, ZoneWallObject>(liveZones.Count);
            for (int i = 0; i < liveZones.Count; i++)
            {
                var z = liveZones[i];
                if (z != null)
                    liveZonesById[z.InstanceID] = z;
            }

            var assignedIds = new HashSet<int>();
            bool changed = false;

            // 1. Remove stale IDs that no longer exist after wall edits or save reload.
            foreach (var unit in lotData.Units)
            {
                int removed = unit.ZoneInstanceIds.RemoveAll(id => !liveZonesById.ContainsKey(id));
                unit.StaffOnlyZoneIds.RemoveAll(id => !liveZonesById.ContainsKey(id) || !unit.ZoneInstanceIds.Contains(id));
                if (removed > 0)
                    changed = true;

                foreach (int id in unit.ZoneInstanceIds)
                    assignedIds.Add(id);
            }

            _preUpdateRoomSnapshots.TryGetValue(lotGuid, out var snapshots);
            _preUpdateRoomSnapshots.Remove(lotGuid);

            // 2. Pass 1 (Wall edits): Re-match unassigned live zones against pre-update room snapshots
            //    (which cover BOTH assigned units AND intentionally unassigned rooms with UnitId == null).
            var explicitlyUnassignedIds = new HashSet<int>();
            if (snapshots != null && snapshots.Count > 0)
            {
                foreach (var zone in liveZones)
                {
                    if (assignedIds.Contains(zone.InstanceID))
                        continue;

                    var match = MatchZoneAgainstSnapshots(lotData, zone, snapshots);
                    if (!match.Matched)
                        continue;

                    if (match.Unit == null)
                    {
                        // Room was intentionally unassigned before the wall update (e.g. a hallway).
                        explicitlyUnassignedIds.Add(zone.InstanceID);
                        continue;
                    }

                    AssignReconciledZone(match.Unit, zone, match.IsStaffOnly, assignedIds);
                    changed = true;
                }
            }

            // 3. Collect ONLY genuinely orphaned FallbackAnchors (anchors not already satisfied by a
            //    surviving or Pass-1-matched live zone of the same unit).
            //    When no rooms were lost (e.g. after UnassignZone), zero anchors are orphaned, so
            //    intentionally unassigned rooms (like hallways) can NEVER be auto-reassigned!
            var orphanedAnchors = CollectOrphanedAnchors(lotData, liveZonesById);

            if (orphanedAnchors.Count > 0)
            {
                // 3a. Exact 2D polygon containment (1-to-1 per orphaned anchor, smallest-area tie-break
                //     for nested island rooms). Handles save reloads, impostor-to-real loads, and blueprints.
                var stillUnmatched = new List<(PropertyUnit Unit, ZoneAnchor Anchor)>();

                for (int i = 0; i < orphanedAnchors.Count; i++)
                {
                    var entry = orphanedAnchors[i];
                    var anchor = entry.Anchor;

                    ZoneWallObject? bestZone = null;
                    float bestArea = float.MaxValue;

                    for (int zIdx = 0; zIdx < liveZones.Count; zIdx++)
                    {
                        var zone = liveZones[zIdx];
                        if (zone.Layer != anchor.FloorLayer ||
                            assignedIds.Contains(zone.InstanceID) ||
                            explicitlyUnassignedIds.Contains(zone.InstanceID))
                        {
                            continue;
                        }

                        if (IsPointInsideZoneXZ(zone, anchor.X, anchor.Z) && zone.SurfaceArea < bestArea)
                        {
                            bestArea = zone.SurfaceArea;
                            bestZone = zone;
                        }
                    }

                    if (bestZone != null)
                    {
                        AssignReconciledZone(entry.Unit, bestZone, anchor.IsStaffOnly, assignedIds);
                        changed = true;
                    }
                    else
                    {
                        stillUnmatched.Add(entry);
                    }
                }

                // 3b. Gentle boundary-distance fallback for legacy saves whose concave-room AveragePosition
                //     anchor fell slightly outside its polygon, or minor blueprint coordinate drift.
                //     Runs ONLY on load/reload (never during live wall deletions where rooms may have been demolished)
                //     and consumes each orphaned anchor 1-to-1 within 1.5m of the room polygon boundary.
                if (stillUnmatched.Count > 0 && (snapshots == null || snapshots.Count == 0))
                {
                    const float maxBoundaryDistSq = 1.5f * 1.5f;

                    for (int i = 0; i < stillUnmatched.Count; i++)
                    {
                        var entry = stillUnmatched[i];
                        var anchor = entry.Anchor;
                        Vector2 anchorPt = new(anchor.X, anchor.Z);

                        ZoneWallObject? bestZone = null;
                        float bestDistSq = maxBoundaryDistSq;

                        for (int zIdx = 0; zIdx < liveZones.Count; zIdx++)
                        {
                            var zone = liveZones[zIdx];
                            if (zone.Layer != anchor.FloorLayer ||
                                assignedIds.Contains(zone.InstanceID) ||
                                explicitlyUnassignedIds.Contains(zone.InstanceID))
                            {
                                continue;
                            }

                            float distSq = DistanceSqPointToZonePolygonXZ(zone, anchorPt);
                            if (distSq < bestDistSq)
                            {
                                bestDistSq = distSq;
                                bestZone = zone;
                            }
                        }

                        if (bestZone != null)
                        {
                            AssignReconciledZone(entry.Unit, bestZone, anchor.IsStaffOnly, assignedIds);
                            changed = true;
                        }
                    }
                }
            }

            if (changed)
            {
                RebuildAnchorsForLot(lotData, liveZones, preserveEmptyUnitAnchors: true);
                Plugin.Log.LogDebug($"Reconciled zone IDs for lot {lotGuid}.");
            }
        }

        private static void AssignReconciledZone(
            PropertyUnit unit,
            ZoneWallObject zone,
            bool isStaffOnly,
            HashSet<int> assignedIds)
        {
            if (!unit.ZoneInstanceIds.Contains(zone.InstanceID))
                unit.ZoneInstanceIds.Add(zone.InstanceID);

            if (isStaffOnly && unit.Category == UnitCategory.Commercial &&
                !unit.StaffOnlyZoneIds.Contains(zone.InstanceID))
            {
                unit.StaffOnlyZoneIds.Add(zone.InstanceID);
            }

            assignedIds.Add(zone.InstanceID);
        }

        /// <summary>
        /// Returns only FallbackAnchors that are NOT already satisfied by any live zone currently
        /// assigned to the same unit. Handles merged rooms (multiple anchors inside one merged zone)
        /// and legacy concave-room AveragePosition anchors cleanly.
        /// </summary>
        private static List<(PropertyUnit Unit, ZoneAnchor Anchor)> CollectOrphanedAnchors(
            LotMultiPropertyData lotData,
            Dictionary<int, ZoneWallObject> liveZonesById)
        {
            var orphaned = new List<(PropertyUnit Unit, ZoneAnchor Anchor)>();

            for (int u = 0; u < lotData.Units.Count; u++)
            {
                var unit = lotData.Units[u];
                if (unit.FallbackAnchors == null || unit.FallbackAnchors.Count == 0)
                    continue;

                var unitLiveZones = new List<ZoneWallObject>(unit.ZoneInstanceIds.Count);
                for (int i = 0; i < unit.ZoneInstanceIds.Count; i++)
                {
                    if (liveZonesById.TryGetValue(unit.ZoneInstanceIds[i], out var z) && z != null)
                        unitLiveZones.Add(z);
                }

                for (int a = 0; a < unit.FallbackAnchors.Count; a++)
                {
                    var anchor = unit.FallbackAnchors[a];
                    bool satisfied = false;

                    for (int zIdx = 0; zIdx < unitLiveZones.Count; zIdx++)
                    {
                        var z = unitLiveZones[zIdx];
                        if (z.Layer != anchor.FloorLayer)
                            continue;

                        if (IsPointInsideZoneXZ(z, anchor.X, anchor.Z))
                        {
                            satisfied = true;
                            break;
                        }

                        // Legacy save compatibility: anchor stored as concave room's AveragePosition.
                        float dx = z.AveragePosition.x - anchor.X;
                        float dz = z.AveragePosition.z - anchor.Z;
                        if (dx * dx + dz * dz <= 0.04f)
                        {
                            satisfied = true;
                            break;
                        }
                    }

                    if (!satisfied)
                        orphaned.Add((unit, anchor));
                }
            }

            return orphaned;
        }

        private static (bool Matched, PropertyUnit? Unit, bool IsStaffOnly) MatchZoneAgainstSnapshots(
            LotMultiPropertyData lotData,
            ZoneWallObject zone,
            List<RoomPolygonSnapshot> snapshots)
        {
            // Sample strictly interior points across all triangulated sections of the room
            // (so concave / L-shaped / U-shaped hallways never fall outside their own polygon).
            var samples = SampleZoneInteriorPointsXZ(zone, maxSamples: 8);

            int unassignedHits = 0;
            Dictionary<string, (int Hits, int StaffHits)>? unitVotes = null;

            for (int s = 0; s < samples.Count; s++)
            {
                Vector2 pt = samples[s];
                RoomPolygonSnapshot? smallestContaining = null;

                // Resolve nested island rooms by picking the smallest-area containing snapshot.
                for (int i = 0; i < snapshots.Count; i++)
                {
                    var snap = snapshots[i];
                    if (snap.FloorLayer != zone.Layer)
                        continue;

                    if (!IsPointInsidePolygonXZ(snap.PolygonXZ, pt.x, pt.y))
                        continue;

                    if (smallestContaining == null || snap.SurfaceArea < smallestContaining.SurfaceArea)
                        smallestContaining = snap;
                }

                if (smallestContaining == null)
                    continue;

                if (string.IsNullOrEmpty(smallestContaining.UnitId))
                {
                    unassignedHits++;
                }
                else
                {
                    unitVotes ??= new Dictionary<string, (int Hits, int StaffHits)>(4);
                    string uid = smallestContaining.UnitId!;
                    unitVotes.TryGetValue(uid, out var cur);
                    cur.Hits++;
                    if (smallestContaining.IsStaffOnly)
                        cur.StaffHits++;
                    unitVotes[uid] = cur;
                }
            }

            string? bestUnitId = null;
            int bestUnitHits = 0;
            int bestStaffHits = 0;

            if (unitVotes != null)
            {
                foreach (var kvp in unitVotes)
                {
                    if (kvp.Value.Hits > bestUnitHits)
                    {
                        bestUnitHits = kvp.Value.Hits;
                        bestStaffHits = kvp.Value.StaffHits;
                        bestUnitId = kvp.Key;
                    }
                }
            }

            if (bestUnitHits == 0 && unassignedHits == 0)
                return (false, null, false);

            if (unassignedHits >= bestUnitHits)
                return (true, null, false);

            var matchedUnit = bestUnitId != null
                ? lotData.Units.FirstOrDefault(u => u.UnitId == bestUnitId)
                : null;
            return matchedUnit != null
                ? (true, matchedUnit, bestStaffHits * 2 >= bestUnitHits)
                : (false, null, false);
        }

        private static bool IsPointInsidePolygonXZ(List<Vector2> poly, float x, float z)
        {
            if (poly.Count < 3)
                return false;

            bool inside = false;
            int count = poly.Count;
            for (int i = 0, j = count - 1; i < count; j = i++)
            {
                Vector2 pi = poly[i];
                Vector2 pj = poly[j];
                bool intersect = ((pi.y > z) != (pj.y > z)) &&
                    (x < (pj.x - pi.x) * (z - pi.y) / ((pj.y - pi.y) + 1e-6f) + pi.x);
                if (intersect)
                    inside = !inside;
            }

            return inside;
        }

        private static void RebuildAnchorsForLot(
            LotMultiPropertyData lotData,
            List<ZoneWallObject> liveZones,
            bool preserveEmptyUnitAnchors = false)
        {
            var zonesById = liveZones.ToDictionary(z => z.InstanceID);

            foreach (var unit in lotData.Units)
            {
                if (preserveEmptyUnitAnchors && unit.ZoneInstanceIds.Count == 0 && unit.FallbackAnchors.Count > 0)
                    continue;

                unit.FallbackAnchors.Clear();
                foreach (int id in unit.ZoneInstanceIds)
                {
                    if (!zonesById.TryGetValue(id, out var zone))
                        continue;

                    Vector2 interiorXZ = GetZoneInteriorPointXZ(zone);
                    unit.FallbackAnchors.Add(new ZoneAnchor
                    {
                        FloorLayer = zone.Layer,
                        X = interiorXZ.x,
                        Y = zone.AveragePosition.y,
                        Z = interiorXZ.y,
                        IsStaffOnly = unit.StaffOnlyZoneIds.Contains(id)
                    });
                }
            }
        }

        private static int GetItemPriceSafe(ItemObjectRoot item)
        {
            try
            {
                if (ItemPriceField != null && ItemPriceField.GetValue(item) is int price)
                    return Mathf.Max(0, price);
            }
            catch (Exception ex)
            {
                // Ignore if internal field layout changes in future updates.
                Plugin.LogVerbose("ZoneRegistryService", ex);
            }

            return 0;
        }
    }
}
