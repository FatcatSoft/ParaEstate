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

            var liveZoneIds = new HashSet<int>(liveZones.Select(z => z.InstanceID));
            var assignedIds = new HashSet<int>();
            bool changed = false;

            // Remove stale IDs that no longer exist after wall edits.
            foreach (var unit in lotData.Units)
            {
                int removed = unit.ZoneInstanceIds.RemoveAll(id => !liveZoneIds.Contains(id));
                unit.StaffOnlyZoneIds.RemoveAll(id => !liveZoneIds.Contains(id) || !unit.ZoneInstanceIds.Contains(id));
                if (removed > 0)
                    changed = true;

                foreach (int id in unit.ZoneInstanceIds)
                    assignedIds.Add(id);
            }

            _preUpdateRoomSnapshots.TryGetValue(lotGuid, out var snapshots);
            _preUpdateRoomSnapshots.Remove(lotGuid);

            // Re-match any newly created unassigned zones:
            // 1) Exact 2D polygon containment inside a pre-update room snapshot on the same floor
            //    (handles carving out a small room in any corner of a large open-plan apartment).
            // 2) Existing FallbackAnchor lying inside the new zone (handles room merges / reloads).
            // 3) Nearest FallbackAnchor within 3m as final fallback.
            foreach (var zone in liveZones)
            {
                if (assignedIds.Contains(zone.InstanceID))
                    continue;

                PropertyUnit? bestUnit = null;
                bool matchedStaffOnly = false;

                if (snapshots != null && snapshots.Count > 0)
                {
                    bestUnit = MatchZoneAgainstSnapshots(lotData, zone, snapshots);
                }

                if (bestUnit == null)
                {
                    foreach (var unit in lotData.Units)
                    {
                        foreach (var anchor in unit.FallbackAnchors)
                        {
                            if (anchor.FloorLayer == zone.Layer && IsPointInsideZoneXZ(zone, anchor.X, anchor.Z))
                            {
                                bestUnit = unit;
                                matchedStaffOnly = anchor.IsStaffOnly;
                                break;
                            }
                        }

                        if (bestUnit != null)
                            break;
                    }
                }

                if (bestUnit == null)
                {
                    float bestDistSq = 9.0f; // Max 3 meters from an existing anchor.
                    foreach (var unit in lotData.Units)
                    {
                        foreach (var anchor in unit.FallbackAnchors)
                        {
                            if (anchor.FloorLayer != zone.Layer)
                                continue;

                            float dx = zone.AveragePosition.x - anchor.X;
                            float dz = zone.AveragePosition.z - anchor.Z;
                            float distSq = dx * dx + dz * dz;
                            if (distSq < bestDistSq)
                            {
                                bestDistSq = distSq;
                                bestUnit = unit;
                                matchedStaffOnly = anchor.IsStaffOnly;
                            }
                        }
                    }
                }

                if (bestUnit != null)
                {
                    bestUnit.ZoneInstanceIds.Add(zone.InstanceID);
                    if (matchedStaffOnly && bestUnit.Category == UnitCategory.Commercial &&
                        !bestUnit.StaffOnlyZoneIds.Contains(zone.InstanceID))
                    {
                        bestUnit.StaffOnlyZoneIds.Add(zone.InstanceID);
                    }
                    assignedIds.Add(zone.InstanceID);
                    changed = true;
                }
            }

            if (changed)
            {
                RebuildAnchorsForLot(lotData, liveZones, preserveEmptyUnitAnchors: true);
                Plugin.Log.LogDebug($"Reconciled zone IDs for lot {lotGuid}.");
            }
        }

        private static PropertyUnit? MatchZoneAgainstSnapshots(
            LotMultiPropertyData lotData,
            ZoneWallObject zone,
            List<RoomPolygonSnapshot> snapshots)
        {
            // Collect interior sample points for the new zone (centroid + slightly inset points from vertices
            // so even concave / L-shaped rooms match reliably).
            var samples = new List<Vector2>(8);
            var avg = new Vector2(zone.AveragePosition.x, zone.AveragePosition.z);
            if (IsPointInsideZoneXZ(zone, avg.x, avg.y))
            {
                samples.Add(avg);
            }

            if (zone.Segments != null && zone.Segments.Count >= 3)
            {
                int step = Math.Max(1, zone.Segments.Count / 6);
                for (int i = 0; i < zone.Segments.Count; i += step)
                {
                    var nA = zone.Segments[i]?.FirstNode;
                    var nB = zone.Segments[(i + 1) % zone.Segments.Count]?.FirstNode;
                    if (nA == null || nB == null)
                        continue;

                    var mid = new Vector2((nA.Position.x + nB.Position.x) * 0.5f, (nA.Position.z + nB.Position.z) * 0.5f);
                    var dir = avg - mid;
                    if (dir.sqrMagnitude > 1e-4f)
                    {
                        var inset = mid + dir.normalized * 0.25f;
                        if (IsPointInsideZoneXZ(zone, inset.x, inset.y))
                            samples.Add(inset);
                    }
                }
            }

            if (samples.Count == 0)
                samples.Add(avg);

            string? bestUnitId = null;
            int bestHits = 0;

            for (int i = 0; i < snapshots.Count; i++)
            {
                var snap = snapshots[i];
                if (snap.FloorLayer != zone.Layer)
                    continue;

                int hits = 0;
                for (int s = 0; s < samples.Count; s++)
                {
                    if (IsPointInsidePolygonXZ(snap.PolygonXZ, samples[s].x, samples[s].y))
                        hits++;
                }

                if (hits > bestHits)
                {
                    bestHits = hits;
                    bestUnitId = snap.UnitId;
                }
            }

            return bestUnitId != null
                ? lotData.Units.FirstOrDefault(u => u.UnitId == bestUnitId)
                : null;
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

                    unit.FallbackAnchors.Add(new ZoneAnchor
                    {
                        FloorLayer = zone.Layer,
                        X = zone.AveragePosition.x,
                        Y = zone.AveragePosition.y,
                        Z = zone.AveragePosition.z,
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
