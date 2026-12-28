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
        /// Returns the true 3D world Y elevation of a room's floor surface.
        /// Uses the non-ceiling platform's baked TopRenderer / NavMeshCollider bounds (which sit on the exact floor),
        /// falling back to a sibling zone on the same FloorLayer if this zone's platform mesh is still rebuilding.
        /// </summary>
        public static float GetZoneFloorWorldY(ZoneWallObject zone)
        {
            if (TryGetPlatformFloorY(zone, out float platformY))
                return platformY;

            // If this zone was just created this frame before its platform mesh was baked,
            // borrow the exact floor Y from any sibling zone on the same lot and same FloorLayer.
            if (ZoneManager.Instance != null && zone.LotPlacedOnGUID != 0)
            {
                var lotZones = ZoneManager.Instance.GetLotZones(zone.LotPlacedOnGUID);
                if (lotZones != null)
                {
                    for (int i = 0; i < lotZones.Count; i++)
                    {
                        if (lotZones[i] is ZoneWallObject sibling &&
                            sibling != null &&
                            sibling != zone &&
                            !sibling.IsGlobal &&
                            sibling.Layer == zone.Layer &&
                            TryGetPlatformFloorY(sibling, out float siblingY))
                        {
                            return siblingY;
                        }
                    }
                }
            }

            return zone.transform != null ? zone.transform.position.y : zone.AveragePosition.y;
        }

        private static bool TryGetPlatformFloorY(ZoneWallObject zone, out float floorY)
        {
            floorY = 0f;
            if (zone.Platforms == null)
                return false;

            foreach (var platform in zone.Platforms)
            {
                if (platform == null || platform.IsCeiling)
                    continue;

                if (platform.TopRenderer?.MeshRenderer != null &&
                    platform.TopRenderer.MeshRenderer.bounds.size.sqrMagnitude > 0.001f)
                {
                    floorY = platform.TopRenderer.MeshRenderer.bounds.center.y;
                    return true;
                }

                if (platform.NavMeshCollider != null &&
                    platform.NavMeshCollider.bounds.size.sqrMagnitude > 0.001f)
                {
                    floorY = platform.NavMeshCollider.bounds.center.y;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Resolves which room zone (if any) contains the given 3D world position.
        /// Uses Paralives' own ZoneWallPlatformObjectCastAtWorldPositionByRaycast first,
        /// with a 2D XZ polygon + vertical proximity fallback (supports wall/ceiling heights up to 3.6m).
        /// </summary>
        /// <summary>
        /// Dynamically resolves the exact floor-to-ceiling height of a specific room/floor on its building,
        /// using the room's ceiling platform, WallHeightManager for (Layer + 1), or a safe fallback for open rooftops.
        /// Never assumes a fixed 2.40m floor height.
        /// </summary>
        public static float GetZoneRoomHeight(ZoneWallObject zone, float floorY)
        {
            // 1. Exact ceiling platform on this zone (handles split-levels and custom wall heights per room).
            if (zone.Platforms != null)
            {
                for (int i = 0; i < zone.Platforms.Count; i++)
                {
                    var plat = zone.Platforms[i];
                    if (plat == null || !plat.IsCeiling)
                        continue;

                    float ceilY = plat.TopRenderer?.MeshRenderer != null
                        ? plat.TopRenderer.MeshRenderer.bounds.center.y
                        : (plat.transform != null ? plat.transform.position.y : floorY);
                    float diff = ceilY - floorY;
                    if (diff > 0.5f && diff < 12.0f)
                        return diff;
                }
            }

            // 2. Exact next-floor elevation from Paralives' WallHeightManager for this specific lot and floor layer.
            if (WallHeightManager.Instance != null && zone.LotPlacedOnGUID != 0)
            {
                try
                {
                    float nextFloorY = WallHeightManager.Instance.GetFloorWorldY(zone.LotPlacedOnGUID, zone.Layer + 1);
                    float diff = nextFloorY - floorY;
                    if (diff > 0.5f && diff < 12.0f)
                        return diff;
                }
                catch (Exception ex)
                {
                    // Fallback below.
                    Plugin.LogVerbose("ZoneRegistryService", ex);
                }
            }

            // 3. Fallback for open-air top-floor balconies/terraces with no ceiling or layer above.
            return 4.0f;
        }

        public bool TryFindZoneAtWorldPosition(Vector3 worldPos, out ulong lotGuid, out ZoneWallObject? foundZone, ulong hintLotGuid = 0)
        {
            // 1. Primary: exact 2D XZ AABB + cached flat polygon + dynamic per-floor [floorY, ceilingY) interval.
            // Completely independent of physics colliders (which Paralives disables on upper floors when viewing lower floors)
            // and skips all non-overlapping lots & 3D physics raycasts on outdoor/vanilla coordinates.
            foundZone = null;
            lotGuid = 0;

            float x = worldPos.x;
            float z = worldPos.z;

            _scratchCandidateLots.Clear();
            ulong canonicalHint = ResolveCanonicalLotGuid(hintLotGuid);
            if (canonicalHint != 0)
                _scratchCandidateLots.Add(canonicalHint);

            if (LotManager.Instance != null)
            {
                ulong posLot = ResolveCanonicalLotGuid(LotManager.Instance.GetLotFromPosition(worldPos));
                if (posLot != 0 && !_scratchCandidateLots.Contains(posLot))
                    _scratchCandidateLots.Add(posLot);
            }

            var configuredLots = Plugin.SaveService.CurrentState?.Lots;
            if (configuredLots != null)
            {
                foreach (var kvp in configuredLots)
                {
                    if (kvp.Value != null && kvp.Value.IsMultiPropertyEnabled && !_scratchCandidateLots.Contains(kvp.Key))
                        _scratchCandidateLots.Add(kvp.Key);
                }
            }

            ZoneWallObject? bestZone = null;
            ulong bestLotGuid = 0;
            float bestScore = float.MaxValue;
            float bestArea = float.MaxValue;
            bool insideAnyCandidateLotBounds = false;

            for (int c = 0; c < _scratchCandidateLots.Count; c++)
            {
                ulong candLot = _scratchCandidateLots[c];
                var geom = GetOrBuildLotGeometry(candLot);
                if (geom == null || !geom.HasBounds)
                    continue;

                if (x < geom.MinX || x > geom.MaxX || z < geom.MinZ || z > geom.MaxZ)
                    continue;

                insideAnyCandidateLotBounds = true;
                var zoneBounds = geom.ZoneBounds;
                for (int i = 0; i < zoneBounds.Length; i++)
                {
                    var zb = zoneBounds[i];
                    if (zb.Zone == null)
                        continue;

                    if (x < zb.MinX || x > zb.MaxX || z < zb.MinZ || z > zb.MaxZ)
                        continue;

                    float heightAboveFloor = worldPos.y - zb.FloorY;
                    if (heightAboveFloor < -0.45f || heightAboveFloor >= zb.RoomHeight - 0.05f)
                        continue;

                    if (!IsPointInsidePolyXZ(zb.PolyXZ, x, z))
                        continue;

                    // NavMesh corners and floor-snapped positions can sit a few centimeters below the rendered
                    // platform TopRenderer Y (e.g. -0.02m .. -0.08m). Keep zero penalty within [-0.12m, 0) so a
                    // crawlspace/lower floor cannot outscore the actual floor, while applying a penalty larger
                    // than any room height (> 12m) below -0.12m so an upper floor never steals points hanging
                    // inside the top 12-45cm of the room below (e.g. ceiling lights, tall furniture, upper wall items).
                    float score = heightAboveFloor >= -0.12f
                        ? Mathf.Abs(heightAboveFloor)
                        : Mathf.Abs(heightAboveFloor) + 16.0f;
                    // Tie-break equal-elevation nested island rooms by smaller SurfaceArea.
                    if (score < bestScore - 0.05f ||
                        (Mathf.Abs(score - bestScore) <= 0.05f && zb.SurfaceArea < bestArea))
                    {
                        bestScore = score;
                        bestArea = zb.SurfaceArea;
                        bestZone = zb.Zone;
                        bestLotGuid = candLot;
                    }
                }
            }

            if (bestZone != null)
            {
                foundZone = bestZone;
                lotGuid = bestLotGuid;
                return true;
            }

            // Skip expensive 3D physics raycast when point is outside all candidate multi-property lot bounds.
            if (!insideAnyCandidateLotBounds && canonicalHint == 0)
                return false;

            // 2. Fallback: native Paralives vertical raycast validated against the hit zone's actual room height.
            try
            {
                var cast = PathfindingManager.ZoneWallPlatformObjectCastAtWorldPositionByRaycast(
                    worldPos + Vector3.up * 0.4f, Vector3.down, 6.0f);
                if (cast.Hit && cast.ZoneObject != null && !cast.ZoneObject.IsGlobal)
                {
                    ulong castLot = ResolveCanonicalLotGuid(cast.ZoneObject.LotPlacedOnGUID);
                    if (castLot != 0)
                    {
                        float floorY = GetZoneFloorWorldY(cast.ZoneObject);
                        float roomHeight = GetZoneRoomHeight(cast.ZoneObject, floorY);
                        float heightAboveFloor = worldPos.y - floorY;
                        if (heightAboveFloor >= -0.45f && heightAboveFloor < roomHeight - 0.05f)
                        {
                            foundZone = cast.ZoneObject;
                            lotGuid = castLot;
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // Ignore raycast errors.
                Plugin.LogVerbose("ZoneRegistryService", ex);
            }

            return false;
        }

        private readonly List<ulong> _scratchCeilingCandidateLots = new(8);

        /// <summary>
        /// Resolves the room zone that a ceiling-mounted item (chandelier, ceiling lamp, ceiling fan, hanging plant)
        /// physically hangs inside. In Paralives, ceiling items placed beneath an upper storey attach to the underside
        /// of the upper room's floor platform (<c>FloorPlacedOn.IsCeiling == false</c>) and have their transform origin
        /// anchored at the ceiling plane (identical to the upper room's floor Y). This method strictly requires the
        /// resolved room's floor Y to lie below the ceiling attachment point so the upstairs room can never be matched,
        /// while supporting standard rooms, split-level platforms, custom tall walls, and double-height lofts.
        /// </summary>
        public bool TryResolveCeilingItemZone(
            ItemObjectRoot? item,
            out ulong lotGuid,
            out ZoneWallObject? foundZone,
            ulong hintLotGuid = 0)
        {
            lotGuid = 0;
            foundZone = null;
            if (item == null)
                return false;

            var floorPlat = item.FloorPlacedOn;
            if (floorPlat != null && floorPlat.IsCeiling && floorPlat.WallZone != null && !floorPlat.WallZone.IsGlobal)
            {
                ulong platLot = ResolveCanonicalLotGuid(floorPlat.WallZone.LotPlacedOnGUID);
                if (platLot != 0)
                {
                    lotGuid = platLot;
                    foundZone = floorPlat.WallZone;
                    return true;
                }
            }

            Vector3 ceilingPos = item.transform != null ? item.transform.position : Vector3.zero;
            if (item.CubeTransform != null &&
                (item.transform == null || item.transform.parent == null) &&
                item.CubeTransform.LocalPosition != Vector3.zero)
            {
                ceilingPos = item.CubeTransform.LocalPosition;
            }

            ulong effectiveHint = hintLotGuid != 0
                ? hintLotGuid
                : (item.LotPlacedOnGUID != 0
                    ? item.LotPlacedOnGUID
                    : (floorPlat?.WallZone != null ? floorPlat.WallZone.LotPlacedOnGUID : 0));

            _scratchCeilingCandidateLots.Clear();
            ulong canonicalHint = ResolveCanonicalLotGuid(effectiveHint);
            if (canonicalHint != 0)
                _scratchCeilingCandidateLots.Add(canonicalHint);

            if (LotManager.Instance != null)
            {
                ulong posLot = ResolveCanonicalLotGuid(LotManager.Instance.GetLotFromPosition(ceilingPos));
                if (posLot != 0 && !_scratchCeilingCandidateLots.Contains(posLot))
                    _scratchCeilingCandidateLots.Add(posLot);
            }

            var configuredLots = Plugin.SaveService.CurrentState?.Lots;
            if (configuredLots != null)
            {
                foreach (var kvp in configuredLots)
                {
                    if (kvp.Value != null && kvp.Value.IsMultiPropertyEnabled && !_scratchCeilingCandidateLots.Contains(kvp.Key))
                        _scratchCeilingCandidateLots.Add(kvp.Key);
                }
            }

            float x = ceilingPos.x;
            float z = ceilingPos.z;
            float maxAllowedFloorY = ceilingPos.y - 0.15f;

            // Pass 1: standard, tall-wall, and split-level rooms whose ceiling reaches ceilingPos.y.
            ZoneWallObject? bestZone = null;
            ulong bestLot = 0;
            float bestFloorY = float.MinValue;
            float bestArea = float.MaxValue;

            // Pass 2: double-height lofts / mezzanines / stairwells with no active intermediate ceiling.
            ZoneWallObject? loftZone = null;
            ulong loftLot = 0;
            float loftFloorY = float.MinValue;
            float loftArea = float.MaxValue;

            for (int c = 0; c < _scratchCeilingCandidateLots.Count; c++)
            {
                ulong candLot = _scratchCeilingCandidateLots[c];
                var geom = GetOrBuildLotGeometry(candLot);
                if (geom == null || !geom.HasBounds)
                    continue;

                if (x < geom.MinX || x > geom.MaxX || z < geom.MinZ || z > geom.MaxZ)
                    continue;

                var zoneBounds = geom.ZoneBounds;
                for (int i = 0; i < zoneBounds.Length; i++)
                {
                    var zb = zoneBounds[i];
                    if (zb.Zone == null || zb.FloorY >= maxAllowedFloorY)
                        continue;

                    if (x < zb.MinX || x > zb.MaxX || z < zb.MinZ || z > zb.MaxZ)
                        continue;

                    float spanFromFloor = ceilingPos.y - zb.FloorY;
                    if (spanFromFloor >= 12.0f)
                        continue;

                    if (!IsPointInsidePolyXZ(zb.PolyXZ, x, z))
                        continue;

                    if (spanFromFloor <= zb.RoomHeight + 0.45f)
                    {
                        if (zb.FloorY > bestFloorY + 0.05f ||
                            (Mathf.Abs(zb.FloorY - bestFloorY) <= 0.05f && zb.SurfaceArea < bestArea))
                        {
                            bestFloorY = zb.FloorY;
                            bestArea = zb.SurfaceArea;
                            bestZone = zb.Zone;
                            bestLot = candLot;
                        }
                    }
                    else if (!HasActiveCeilingBelow(zb.Zone, ceilingPos.y - 0.25f))
                    {
                        if (zb.FloorY > loftFloorY + 0.05f ||
                            (Mathf.Abs(zb.FloorY - loftFloorY) <= 0.05f && zb.SurfaceArea < loftArea))
                        {
                            loftFloorY = zb.FloorY;
                            loftArea = zb.SurfaceArea;
                            loftZone = zb.Zone;
                            loftLot = candLot;
                        }
                    }
                }
            }

            if (bestZone != null)
            {
                lotGuid = bestLot;
                foundZone = bestZone;
                return true;
            }

            if (loftZone != null)
            {
                lotGuid = loftLot;
                foundZone = loftZone;
                return true;
            }

            // Fallback for uncached / non-multi-property lots: probe 0.5m below the ceiling attachment point
            // and reject any zone whose floor sits at or above the ceiling plane.
            if (TryFindZoneAtWorldPosition(ceilingPos - Vector3.up * 0.5f, out ulong fallbackLot, out var fallbackZone, effectiveHint) &&
                fallbackLot != 0 && fallbackZone != null &&
                GetZoneFloorWorldY(fallbackZone) < maxAllowedFloorY)
            {
                lotGuid = fallbackLot;
                foundZone = fallbackZone;
                return true;
            }

            return false;
        }

        private static bool HasActiveCeilingBelow(ZoneWallObject zone, float maxCeilingY)
        {
            if (zone.Platforms == null)
                return false;

            for (int i = 0; i < zone.Platforms.Count; i++)
            {
                var plat = zone.Platforms[i];
                if (plat == null || !plat.IsCeiling || plat.DisabledByUser)
                    continue;

                float ceilY = plat.TopRenderer?.MeshRenderer != null &&
                              plat.TopRenderer.MeshRenderer.bounds.size.sqrMagnitude > 0.001f
                    ? plat.TopRenderer.MeshRenderer.bounds.center.y
                    : (plat.transform != null ? plat.transform.position.y : float.MaxValue);
                if (ceilY <= maxCeilingY)
                    return true;
            }

            return false;
        }

        private static bool IsPointInsidePolyXZ(Vector2[] poly, float x, float z)
        {
            int count = poly.Length;
            if (count < 3)
                return false;

            bool inside = false;
            for (int i = 0, j = count - 1; i < count; j = i++)
            {
                Vector2 pi = poly[i];
                Vector2 pj = poly[j];

                if (((pi.y > z) != (pj.y > z)) &&
                    (x < (pj.x - pi.x) * (z - pi.y) / (pj.y - pi.y) + pi.x))
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        public static bool IsPointInsideZoneXZ(ZoneWallObject zone, float x, float z)
        {
            return IsPointInsideZoneObjectXZ(zone, x, z);
        }

        public static bool IsPointInsideZoneObjectXZ(ZoneObject? zone, float x, float z)
        {
            if (zone?.Segments == null || zone.Segments.Count < 3)
                return false;

            bool inside = false;
            int count = zone.Segments.Count;

            for (int i = 0, j = count - 1; i < count; j = i++)
            {
                var nodeI = zone.Segments[i]?.FirstNode;
                var nodeJ = zone.Segments[j]?.FirstNode;
                if (nodeI == null || nodeJ == null)
                    continue;

                Vector3 pi = nodeI.Position;
                Vector3 pj = nodeJ.Position;

                bool intersect = ((pi.z > z) != (pj.z > z)) &&
                    (x < (pj.x - pi.x) * (z - pi.z) / (pj.z - pi.z) + pi.x);
                if (intersect)
                    inside = !inside;
            }

            return inside;
        }

        /// <summary>
        /// Extracts a clean, deduplicated 2D XZ polygon from a ZoneWallObject's segments.
        /// </summary>
        internal static List<Vector2> ExtractCleanPolygonXZ(ZoneWallObject? zone)
        {
            var pts = new List<Vector2>();
            if (zone?.Segments == null || zone.Segments.Count < 3)
                return pts;

            for (int i = 0; i < zone.Segments.Count; i++)
            {
                var node = zone.Segments[i]?.FirstNode;
                if (node == null)
                    continue;

                Vector2 p = new(node.Position.x, node.Position.z);
                if (pts.Count == 0 || (p - pts[pts.Count - 1]).sqrMagnitude > 1e-4f)
                    pts.Add(p);
            }

            if (pts.Count > 1 && (pts[0] - pts[pts.Count - 1]).sqrMagnitude <= 1e-4f)
                pts.RemoveAt(pts.Count - 1);

            return pts;
        }

        /// <summary>
        /// Ear-clipping triangulation for simple 2D XZ polygons (including concave / L-shaped / U-shaped rooms).
        /// </summary>
        internal static List<int> TriangulatePolygonXZ(List<Vector2> poly)
        {
            var result = new List<int>();
            int n = poly.Count;
            if (n < 3)
                return result;

            float signedArea = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = poly[i];
                Vector2 b = poly[(i + 1) % n];
                signedArea += (a.x * b.y - b.x * a.y);
            }

            var indices = new List<int>(n);
            if (signedArea >= 0f)
            {
                for (int i = 0; i < n; i++) indices.Add(i);
            }
            else
            {
                for (int i = n - 1; i >= 0; i--) indices.Add(i);
            }

            static float Cross(Vector2 a, Vector2 b, Vector2 c) =>
                (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);

            static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
            {
                float c1 = Cross(a, b, p);
                float c2 = Cross(b, c, p);
                float c3 = Cross(c, a, p);
                return c1 >= -1e-5f && c2 >= -1e-5f && c3 >= -1e-5f;
            }

            int guard = n * n;
            while (indices.Count > 3 && guard-- > 0)
            {
                bool earFound = false;
                int count = indices.Count;

                for (int i = 0; i < count; i++)
                {
                    int prevIdx = indices[(i - 1 + count) % count];
                    int currIdx = indices[i];
                    int nextIdx = indices[(i + 1) % count];

                    Vector2 a = poly[prevIdx];
                    Vector2 b = poly[currIdx];
                    Vector2 c = poly[nextIdx];

                    if (Cross(a, b, c) <= 1e-5f)
                        continue;

                    bool containsOther = false;
                    for (int j = 0; j < count; j++)
                    {
                        int testIdx = indices[j];
                        if (testIdx == prevIdx || testIdx == currIdx || testIdx == nextIdx)
                            continue;
                        if (PointInTriangle(poly[testIdx], a, b, c))
                        {
                            containsOther = true;
                            break;
                        }
                    }

                    if (containsOther)
                        continue;

                    result.Add(prevIdx);
                    result.Add(currIdx);
                    result.Add(nextIdx);
                    indices.RemoveAt(i);
                    earFound = true;
                    break;
                }

                if (!earFound)
                    break;
            }

            if (indices.Count == 3)
            {
                result.Add(indices[0]);
                result.Add(indices[1]);
                result.Add(indices[2]);
            }

            return result;
        }

        /// <summary>
        /// Returns a 2D XZ point guaranteed to lie strictly inside the room's polygon.
        /// Uses zone.AveragePosition when inside (fast path for convex rooms); for concave / L-shaped / U-shaped
        /// rooms where AveragePosition falls outside (often inside an adjacent hallway), picks the centroid
        /// of the largest triangulated interior triangle.
        /// </summary>
        public static Vector2 GetZoneInteriorPointXZ(ZoneWallObject zone)
        {
            Vector2 avg = new(zone.AveragePosition.x, zone.AveragePosition.z);
            if (IsPointInsideZoneXZ(zone, avg.x, avg.y))
                return avg;

            var poly = ExtractCleanPolygonXZ(zone);
            if (poly.Count >= 3)
            {
                var tris = TriangulatePolygonXZ(poly);
                float bestArea = -1f;
                Vector2 bestCentroid = avg;
                bool found = false;

                for (int i = 0; i + 2 < tris.Count; i += 3)
                {
                    Vector2 a = poly[tris[i]];
                    Vector2 b = poly[tris[i + 1]];
                    Vector2 c = poly[tris[i + 2]];
                    float twiceArea = Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));
                    if (twiceArea <= 1e-4f || twiceArea <= bestArea)
                        continue;

                    Vector2 centroid = (a + b + c) / 3f;
                    if (IsPointInsideZoneXZ(zone, centroid.x, centroid.y))
                    {
                        bestArea = twiceArea;
                        bestCentroid = centroid;
                        found = true;
                    }
                }

                if (found)
                    return bestCentroid;

                // Fallback for degenerate polygons: probe slightly inset along each edge normal.
                for (int i = 0; i < poly.Count; i++)
                {
                    Vector2 a = poly[i];
                    Vector2 b = poly[(i + 1) % poly.Count];
                    Vector2 edge = b - a;
                    float lenSq = edge.sqrMagnitude;
                    if (lenSq < 1e-4f)
                        continue;

                    Vector2 mid = (a + b) * 0.5f;
                    Vector2 perp = new Vector2(-edge.y, edge.x) / Mathf.Sqrt(lenSq);
                    Vector2 pPlus = mid + perp * 0.15f;
                    if (IsPointInsideZoneXZ(zone, pPlus.x, pPlus.y))
                        return pPlus;

                    Vector2 pMinus = mid - perp * 0.15f;
                    if (IsPointInsideZoneXZ(zone, pMinus.x, pMinus.y))
                        return pMinus;
                }
            }

            return avg;
        }

        /// <summary>
        /// Collects multiple strictly-interior 2D XZ sample points distributed across a zone's triangulated
        /// footprint (covering all arms of L-shaped / T-shaped hallways and merged rooms).
        /// </summary>
        internal static List<Vector2> SampleZoneInteriorPointsXZ(ZoneWallObject zone, int maxSamples = 8)
        {
            var samples = new List<Vector2>(maxSamples);
            Vector2 primary = GetZoneInteriorPointXZ(zone);
            if (IsPointInsideZoneXZ(zone, primary.x, primary.y))
                samples.Add(primary);

            var poly = ExtractCleanPolygonXZ(zone);
            if (poly.Count >= 3)
            {
                var tris = TriangulatePolygonXZ(poly);
                if (tris.Count >= 3)
                {
                    var weighted = new List<(float Area, Vector2 Centroid)>(tris.Count / 3);
                    for (int i = 0; i + 2 < tris.Count; i += 3)
                    {
                        Vector2 a = poly[tris[i]];
                        Vector2 b = poly[tris[i + 1]];
                        Vector2 c = poly[tris[i + 2]];
                        float twiceArea = Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));
                        if (twiceArea <= 1e-4f)
                            continue;

                        Vector2 centroid = (a + b + c) / 3f;
                        if (IsPointInsideZoneXZ(zone, centroid.x, centroid.y))
                            weighted.Add((twiceArea, centroid));
                    }

                    weighted.Sort((x, y) => y.Area.CompareTo(x.Area));

                    for (int i = 0; i < weighted.Count && samples.Count < maxSamples; i++)
                    {
                        Vector2 pt = weighted[i].Centroid;
                        bool tooClose = false;
                        for (int s = 0; s < samples.Count; s++)
                        {
                            if ((samples[s] - pt).sqrMagnitude < 0.04f)
                            {
                                tooClose = true;
                                break;
                            }
                        }

                        if (!tooClose)
                            samples.Add(pt);
                    }
                }
            }

            if (samples.Count == 0)
                samples.Add(primary);

            return samples;
        }

        /// <summary>
        /// Computes the squared 2D XZ distance from <paramref name="point"/> to the nearest edge of
        /// <paramref name="zone"/>'s polygon (returns 0 if the point is inside the polygon).
        /// </summary>
        internal static float DistanceSqPointToZonePolygonXZ(ZoneWallObject zone, Vector2 point)
        {
            if (IsPointInsideZoneXZ(zone, point.x, point.y))
                return 0f;

            var poly = ExtractCleanPolygonXZ(zone);
            if (poly.Count < 2)
            {
                float dx = zone.AveragePosition.x - point.x;
                float dz = zone.AveragePosition.z - point.y;
                return dx * dx + dz * dz;
            }

            float bestSq = float.MaxValue;
            int count = poly.Count;
            for (int i = 0; i < count; i++)
            {
                Vector2 a = poly[i];
                Vector2 b = poly[(i + 1) % count];
                Vector2 ab = b - a;
                float abLenSq = ab.sqrMagnitude;
                float t = abLenSq > 1e-6f
                    ? Mathf.Clamp01(Vector2.Dot(point - a, ab) / abLenSq)
                    : 0f;
                Vector2 closest = a + ab * t;
                float distSq = (point - closest).sqrMagnitude;
                if (distSq < bestSq)
                    bestSq = distSq;
            }

            return bestSq;
        }

        public static int GetHighestVisibleLayer(IReadOnlyList<ZoneWallObject> zones)
        {
            int highest = int.MinValue;
            for (int i = 0; i < zones.Count; i++)
            {
                if (!zones[i].InvisibleBecauseOfLayers && zones[i].Layer > highest)
                    highest = zones[i].Layer;
            }
            return highest == int.MinValue ? 0 : highest;
        }

        /// <summary>
        /// Assigns a room zone to a unit (removing it from any other unit on the same lot)
        /// and updates fallback anchors for resilience against room splits/merges.
        /// </summary>
        public void AssignZoneToUnit(LotMultiPropertyData lotData, PropertyUnit targetUnit, ZoneWallObject zone)
        {
            int zoneId = zone.InstanceID;

            foreach (var unit in lotData.Units)
            {
                unit.ZoneInstanceIds.Remove(zoneId);
                unit.StaffOnlyZoneIds.Remove(zoneId);
            }

            if (!targetUnit.ZoneInstanceIds.Contains(zoneId))
            {
                targetUnit.ZoneInstanceIds.Add(zoneId);
            }

            RebuildAnchorsForLot(lotData, GetLotWallZones(lotData.LotGuid));
            RoomVisibilityService.Instance?.MarkDirty();
        }

        /// <summary>
        /// Unassigns a room zone from whichever unit currently owns it.
        /// </summary>
        public void UnassignZone(LotMultiPropertyData lotData, int zoneInstanceId)
        {
            foreach (var unit in lotData.Units)
            {
                unit.ZoneInstanceIds.Remove(zoneInstanceId);
                unit.StaffOnlyZoneIds.Remove(zoneInstanceId);
            }

            RebuildAnchorsForLot(lotData, GetLotWallZones(lotData.LotGuid));
            RoomVisibilityService.Instance?.MarkDirty();
        }

        /// <summary>
        /// Toggles whether a specific room inside a Commercial unit is Staff-Only (restricted to owners/employees).
        /// </summary>
        public bool ToggleZoneStaffOnly(LotMultiPropertyData lotData, PropertyUnit unit, int zoneInstanceId)
        {
            if (unit.Category != UnitCategory.Commercial || !unit.ZoneInstanceIds.Contains(zoneInstanceId))
                return false;

            bool isNowStaffOnly;
            if (unit.StaffOnlyZoneIds.Contains(zoneInstanceId))
            {
                unit.StaffOnlyZoneIds.Remove(zoneInstanceId);
                isNowStaffOnly = false;
            }
            else
            {
                unit.StaffOnlyZoneIds.Add(zoneInstanceId);
                isNowStaffOnly = true;
            }

            RebuildAnchorsForLot(lotData, GetLotWallZones(lotData.LotGuid));
            RoomVisibilityService.Instance?.MarkDirty();
            return isNowStaffOnly;
        }

        /// <summary>
        /// Calculates the total surface area (m²) of all rooms assigned to a unit,
        /// avoiding double-counting island rooms nested completely inside a larger room of the same unit.
        /// </summary>
        public float CalculateUnitSurfaceArea(ulong lotGuid, PropertyUnit unit)
        {
            var allZones = GetLotWallZones(lotGuid);
            if (allZones.Count == 0)
                return unit.CachedAreaSqM;

            var zonesById = allZones.ToDictionary(z => z.InstanceID);
            var unitZones = new List<ZoneWallObject>(unit.ZoneInstanceIds.Count);
            foreach (int id in unit.ZoneInstanceIds)
            {
                if (zonesById.TryGetValue(id, out var zone) && zone != null)
                    unitZones.Add(zone);
            }

            float total = 0f;
            for (int i = 0; i < unitZones.Count; i++)
            {
                var z = unitZones[i];
                bool isNestedIslandInsideSameUnit = false;

                for (int j = 0; j < unitZones.Count; j++)
                {
                    if (i == j)
                        continue;

                    var other = unitZones[j];
                    if (other.Layer == z.Layer &&
                        other.SurfaceArea > z.SurfaceArea + 0.05f &&
                        IsPointInsideZoneXZ(other, z.AveragePosition.x, z.AveragePosition.z))
                    {
                        isNestedIslandInsideSameUnit = true;
                        break;
                    }
                }

                if (!isNestedIslandInsideSameUnit)
                    total += Mathf.Max(0f, z.SurfaceArea);
            }

            if (total > 0f)
                unit.CachedAreaSqM = (float)Math.Round(total, 1);

            return total;
        }

        /// <summary>
        /// Returns a localized floor label for a unit (e.g. "Floor 0", "Floor 1", or "F0-F1" if multi-story).
        /// </summary>
        public string GetUnitFloorSummary(ulong lotGuid, PropertyUnit unit)
        {
            if (unit == null)
                return string.Empty;

            int minLayer = int.MaxValue;
            int maxLayer = int.MinValue;

            var zones = GetLotWallZones(lotGuid);
            if (zones.Count > 0 && unit.ZoneInstanceIds.Count > 0)
            {
                for (int i = 0; i < zones.Count; i++)
                {
                    var z = zones[i];
                    if (z == null || !unit.ZoneInstanceIds.Contains(z.InstanceID))
                        continue;

                    if (z.Layer < minLayer) minLayer = z.Layer;
                    if (z.Layer > maxLayer) maxLayer = z.Layer;
                }
            }

            if (minLayer == int.MaxValue && unit.FallbackAnchors != null && unit.FallbackAnchors.Count > 0)
            {
                for (int i = 0; i < unit.FallbackAnchors.Count; i++)
                {
                    int layer = unit.FallbackAnchors[i].FloorLayer;
                    if (layer < minLayer) minLayer = layer;
                    if (layer > maxLayer) maxLayer = layer;
                }
            }

            if (minLayer == int.MaxValue)
                return string.Empty;

            return minLayer == maxLayer
                ? Loc.T("lot_info.floor_single", minLayer)
                : Loc.T("lot_info.floor_range", minLayer, maxLayer);
        }

        /// <summary>
        /// Computes total room count, bedroom count, and bathroom count for a single unit
        /// using Paralives' native BuildModeCatalogTags (BedroomTags and BathroomTags).
        /// </summary>
        /// <summary>
        /// Inspects all placed floor, counter, and wall-mounted items inside a property unit to check
        /// whether essential residential amenities are present (shower/tub, toilet, sink, kitchen/cooking, bed)
        /// and computes total sleeping capacity for matching candidate tenant households.
        /// </summary>
        public UnitAmenitiesReport InspectUnitAmenities(ulong lotGuid, PropertyUnit unit)
        {
            var report = new UnitAmenitiesReport();
            var counts = GetUnitRoomCounts(lotGuid, unit);
            report.Bedrooms = counts.Bedrooms;
            report.Bathrooms = counts.Bathrooms;

            if (unit.ZoneInstanceIds.Count == 0)
                return report;

            Setting.BuildModeCatalogTags? catalogTags = null;
            Setting.Items? itemsSetting = null;
            try
            {
                catalogTags = global::Settings.Get<Setting.BuildModeCatalogTags>();
                itemsSetting = global::Settings.Get<Setting.Items>();
            }
            catch
            {
                return report;
            }

            if (catalogTags == null || itemsSetting == null)
                return report;

            ulong canonical = ResolveCanonicalLotGuid(lotGuid);
            var zoneSet = new HashSet<int>(unit.ZoneInstanceIds);
            var zonesById = GetLotWallZones(canonical).ToDictionary(z => z.InstanceID);
            var visitedIds = new HashSet<int>();

            void InspectItem(ItemObjectRoot? item)
            {
                if (item == null || !visitedIds.Add(item.InstanceID))
                    return;

                if (item.CatalogueGUID != 0)
                {
                    var catItem = itemsSetting.GetItemByGUID(item.CatalogueGUID);
                    if (catItem != null)
                    {
                        ClassifyCatalogueItem(catItem, catalogTags, report);
                    }
                }

                if (item.ItemsOnThis != null)
                {
                    for (int k = 0; k < item.ItemsOnThis.Count; k++)
                        InspectItem(item.ItemsOnThis[k]);
                }
            }

            // 1. Inspect all items on room platforms (and nested items on counters/tables).
            foreach (int zoneId in unit.ZoneInstanceIds)
            {
                if (!zonesById.TryGetValue(zoneId, out var zone) || zone?.Platforms == null)
                    continue;

                for (int p = 0; p < zone.Platforms.Count; p++)
                {
                    var plat = zone.Platforms[p];
                    if (plat == null || plat.IsCeiling || plat.ItemsOnThis == null)
                        continue;

                    for (int it = 0; it < plat.ItemsOnThis.Count; it++)
                    {
                        var platItem = plat.ItemsOnThis[it];
                        if (platItem != null && !platItem.IsCeilingItem)
                            InspectItem(platItem);
                    }
                }
            }

            // 2. Also inspect LotItems directly (catches wall-mounted showers, sinks, wall ovens, etc.).
            ulong liveGuid = ResolveLiveAssetLotGuid(canonical);
            var lotAsset = LotManager.Instance?.GetLotByGUID(liveGuid != 0 ? liveGuid : canonical)
                           ?? LotManager.Instance?.GetLotByGUID(canonical);
            var lotItems = lotAsset?.LotItems;
            if (lotItems != null)
            {
                for (int i = 0; i < lotItems.Count; i++)
                {
                    var item = lotItems[i];
                    if (item == null || visitedIds.Contains(item.InstanceID))
                        continue;

                    if (item.IsCeilingItem)
                    {
                        if (TryResolveCeilingItemZone(item, out ulong ceilLot, out var ceilZone, canonical) &&
                            ceilLot == canonical &&
                            ceilZone != null &&
                            zoneSet.Contains(ceilZone.InstanceID))
                        {
                            InspectItem(item);
                        }
                        continue;
                    }

                    var itemFloorPlat = item.FloorPlacedOn;
                    int? floorZoneId = itemFloorPlat != null
                        ? itemFloorPlat.WallZone?.InstanceID
                        : null;
                    if (floorZoneId.HasValue)
                    {
                        if (zoneSet.Contains(floorZoneId.Value))
                            InspectItem(item);
                        continue;
                    }

                    // Wall-mounted or free-placed item: check if its world position lies inside one of the unit's zones.
                    if (TryFindZoneAtWorldPosition(item.transform.position, out ulong foundLot, out var foundZone, canonical) &&
                        foundLot == canonical &&
                        foundZone != null &&
                        zoneSet.Contains(foundZone.InstanceID))
                    {
                        InspectItem(item);
                    }
                }
            }

            if (report.HasBed && report.BedCapacity < 1)
                report.BedCapacity = Math.Max(1, report.Bedrooms);

            return report;
        }

        private readonly struct CachedCatalogueAmenity
        {
            public readonly bool HasShowerOrTub;
            public readonly bool HasToilet;
            public readonly bool HasSink;
            public readonly bool HasKitchen;
            public readonly bool IsBed;
            public readonly int BedCapacity;

            public CachedCatalogueAmenity(
                bool hasShowerOrTub,
                bool hasToilet,
                bool hasSink,
                bool hasKitchen,
                bool isBed,
                int bedCapacity)
            {
                HasShowerOrTub = hasShowerOrTub;
                HasToilet = hasToilet;
                HasSink = hasSink;
                HasKitchen = hasKitchen;
                IsBed = isBed;
                BedCapacity = bedCapacity;
            }
        }

        private static readonly Dictionary<ulong, CachedCatalogueAmenity> CatalogueAmenityCache = new();

        private static void ClassifyCatalogueItem(
            Setting.CatalogueItem catItem,
            Setting.BuildModeCatalogTags catalogTags,
            UnitAmenitiesReport report)
        {
            ulong itemGuid = catItem.GUID;
            if (itemGuid == 0 || !CatalogueAmenityCache.TryGetValue(itemGuid, out var cached))
            {
                // Gather lowercase tokens from DisplayName + all direct and parent catalog tag DisplayNames.
                var tokens = new List<string>(8);
                if (!string.IsNullOrEmpty(catItem.DisplayName))
                    tokens.Add(catItem.DisplayName.ToLowerInvariant());

                bool matchesBedroomTag = false;
                if (catItem.Tag != null && catItem.Tag.Length > 0)
                {
                    if (catalogTags.BedroomTags != null && catalogTags.BedroomTags.Length > 0 &&
                        catalogTags.CompareTagsToTags(catalogTags.BedroomTags, catItem.Tag))
                    {
                        matchesBedroomTag = true;
                    }

                    for (int i = 0; i < catItem.Tag.Length; i++)
                    {
                        ulong tagGuid = catItem.Tag[i].GUID;
                        if (tagGuid == 0)
                            continue;

                        var tagObj = catalogTags.GetTagByGUID(tagGuid);
                        if (tagObj != null && !string.IsNullOrEmpty(tagObj.DisplayName))
                            tokens.Add(tagObj.DisplayName.ToLowerInvariant());

                        var parents = catalogTags.GetParentTags(tagGuid);
                        if (parents != null)
                        {
                            for (int p = 0; p < parents.Count; p++)
                            {
                                var parentTag = catalogTags.GetTagByGUID(parents[p]);
                                if (parentTag != null && !string.IsNullOrEmpty(parentTag.DisplayName))
                                    tokens.Add(parentTag.DisplayName.ToLowerInvariant());
                            }
                        }
                    }
                }

                bool AnyContains(params string[] needles)
                {
                    for (int i = 0; i < tokens.Count; i++)
                    {
                        string t = tokens[i];
                        for (int n = 0; n < needles.Length; n++)
                        {
                            if (t.Contains(needles[n]))
                                return true;
                        }
                    }
                    return false;
                }

                bool hasShowerOrTub =
                    AnyContains("shower", "bathtub", "bath_tub", "doccia", "vasca") &&
                    !AnyContains("hot_tub", "hottub", "jacuzzi");

                bool hasToilet = AnyContains("toilet", "wc", "latrine", "commode", "water");

                bool hasSink = AnyContains("sink", "washbasin", "basin", "lavatory", "lavandino", "lavabo");

                // Avoid matching generic kitchen decor/chairs/tables by requiring an appliance keyword.
                bool hasKitchen = AnyContains("stove", "oven", "cooktop", "range", "kitchenette", "burner", "hob", "cooker", "microwave", "fornelli", "forno");

                bool isBed = matchesBedroomTag ||
                             (AnyContains("bed", "letto", "bunk", "crib", "futon") &&
                              !AnyContains("flower", "garden", "pet", "dog", "cat", "bedside", "nightstand", "lamp", "rug", "pillow", "decor", "table", "curtain", "frame"));

                int bedCapacity = 0;
                if (isBed)
                {
                    bool isDouble = AnyContains("double", "queen", "king", "bunk", "matrimonial", "two", "2_");
                    bedCapacity = isDouble ? 2 : 1;
                }

                cached = new CachedCatalogueAmenity(hasShowerOrTub, hasToilet, hasSink, hasKitchen, isBed, bedCapacity);
                if (itemGuid != 0)
                    CatalogueAmenityCache[itemGuid] = cached;
            }

            if (cached.HasShowerOrTub) report.HasShowerOrTub = true;
            if (cached.HasToilet) report.HasToilet = true;
            if (cached.HasSink) report.HasSink = true;
            if (cached.HasKitchen) report.HasKitchen = true;
            if (cached.IsBed)
            {
                report.HasBed = true;
                report.TotalBeds++;
                report.BedCapacity += cached.BedCapacity;
            }
        }

        public const float MinRoomSideMeters = 1.0f;

        /// <summary>
        /// Returns true when a room's minimum oriented bounding-box width is narrower than
        /// <paramref name="minSideMeters"/> (e.g. closets, wall cavities, decorative niches, or
        /// ultra-narrow strips &lt; 1m wide). Handles L-shaped rooms and niches without false positives
        /// on individual short wall segments.
        /// </summary>
        public static bool IsMicroRoom(ZoneWallObject? zone, float minSideMeters = MinRoomSideMeters)
        {
            if (zone == null || zone.Segments == null || zone.Segments.Count < 3)
                return true;

            var pts = new List<Vector2>(zone.Segments.Count);
            for (int i = 0; i < zone.Segments.Count; i++)
            {
                var node = zone.Segments[i]?.FirstNode;
                if (node == null)
                    continue;

                Vector2 p = new(node.Position.x, node.Position.z);
                if (pts.Count == 0 || (p - pts[pts.Count - 1]).sqrMagnitude > 1e-4f)
                    pts.Add(p);
            }

            if (pts.Count > 1 && (pts[0] - pts[pts.Count - 1]).sqrMagnitude <= 1e-4f)
                pts.RemoveAt(pts.Count - 1);

            if (pts.Count < 3)
                return true;

            float minWidth = float.MaxValue;
            int n = pts.Count;

            for (int i = 0; i < n; i++)
            {
                Vector2 edge = pts[(i + 1) % n] - pts[i];
                float lenSq = edge.sqrMagnitude;
                if (lenSq < 1e-6f)
                    continue;

                float invLen = 1f / Mathf.Sqrt(lenSq);
                Vector2 axisU = edge * invLen;
                Vector2 axisV = new(-axisU.y, axisU.x);

                float minU = float.MaxValue, maxU = float.MinValue;
                float minV = float.MaxValue, maxV = float.MinValue;

                for (int j = 0; j < n; j++)
                {
                    float pu = pts[j].x * axisU.x + pts[j].y * axisU.y;
                    float pv = pts[j].x * axisV.x + pts[j].y * axisV.y;
                    if (pu < minU) minU = pu;
                    if (pu > maxU) maxU = pu;
                    if (pv < minV) minV = pv;
                    if (pv > maxV) maxV = pv;
                }

                float spanU = maxU - minU;
                float spanV = maxV - minV;
                float narrower = spanU < spanV ? spanU : spanV;
                if (narrower < minWidth)
                    minWidth = narrower;
            }

            if (minWidth == float.MaxValue)
                return true;

            // 1cm tolerance so exact 1.00m wide rooms are not rejected by floating-point drift.
            return minWidth < (minSideMeters - 0.01f);
        }

        /// <summary>
        /// Counts rooms belonging to <paramref name="unit"/> excluding micro-rooms (&lt; 1m wide).
        /// Falls back to <c>unit.ZoneInstanceIds.Count</c> if the lot's live zones are not loaded.
        /// </summary>
        public int CountSignificantUnitRooms(ulong lotGuid, PropertyUnit unit)
        {
            if (unit == null || unit.ZoneInstanceIds.Count == 0)
                return 0;

            var liveZones = GetLotWallZones(lotGuid);
            if (liveZones.Count == 0)
                return unit.ZoneInstanceIds.Count;

            var zonesById = new Dictionary<int, ZoneWallObject>(liveZones.Count);
            for (int i = 0; i < liveZones.Count; i++)
            {
                zonesById[liveZones[i].InstanceID] = liveZones[i];
            }

            int count = 0;
            for (int i = 0; i < unit.ZoneInstanceIds.Count; i++)
            {
                if (zonesById.TryGetValue(unit.ZoneInstanceIds[i], out var zone))
                {
                    if (!IsMicroRoom(zone))
                        count++;
                }
                else
                {
                    count++;
                }
            }

            return count;
        }

        public (int TotalRooms, int Bedrooms, int Bathrooms) GetUnitRoomCounts(ulong lotGuid, PropertyUnit unit)
        {
            var allZones = GetLotWallZones(lotGuid);
            if (allZones.Count == 0)
            {
                if (unit.CachedTotalRooms > 0 || unit.CachedBedrooms > 0 || unit.CachedBathrooms > 0)
                    return (unit.CachedTotalRooms, unit.CachedBedrooms, unit.CachedBathrooms);

                return (unit.FallbackAnchors?.Count ?? 0, 0, 0);
            }

            if (unit.ZoneInstanceIds.Count == 0)
                return (0, 0, 0);

            int totalRooms = CountSignificantUnitRooms(lotGuid, unit);
            var zonesById = allZones.ToDictionary(z => z.InstanceID);
            Setting.BuildModeCatalogTags? catalogTags = null;
            Setting.Items? itemsSetting = null;
            try
            {
                catalogTags = global::Settings.Get<Setting.BuildModeCatalogTags>();
                itemsSetting = global::Settings.Get<Setting.Items>();
            }
            catch
            {
                return (totalRooms, 0, 0);
            }

            if (catalogTags == null || itemsSetting == null)
                return (totalRooms, 0, 0);

            bool hasBedTags = catalogTags.BedroomTags != null && catalogTags.BedroomTags.Length > 0;
            bool hasBathTags = catalogTags.BathroomTags != null && catalogTags.BathroomTags.Length > 0;
            if (!hasBedTags && !hasBathTags)
                return (totalRooms, 0, 0);

            int bedrooms = 0;
            int bathrooms = 0;

            foreach (int zoneId in unit.ZoneInstanceIds)
            {
                if (!zonesById.TryGetValue(zoneId, out var zone) || zone == null)
                    continue;

                bool roomHasBed = false;
                bool roomHasBath = false;

                void InspectItemTree(ItemObjectRoot? item)
                {
                    if (item == null || (roomHasBed && roomHasBath))
                        return;

                    if (item.CatalogueGUID != 0)
                    {
                        var catItem = itemsSetting.GetItemByGUID(item.CatalogueGUID);
                        if (catItem?.Tag != null && catItem.Tag.Length > 0)
                        {
                            if (!roomHasBed && hasBedTags && catalogTags.CompareTagsToTags(catalogTags.BedroomTags, catItem.Tag))
                                roomHasBed = true;
                            if (!roomHasBath && hasBathTags && catalogTags.CompareTagsToTags(catalogTags.BathroomTags, catItem.Tag))
                                roomHasBath = true;
                        }
                    }

                    if (item.ItemsOnThis != null)
                    {
                        for (int k = 0; k < item.ItemsOnThis.Count; k++)
                            InspectItemTree(item.ItemsOnThis[k]);
                    }
                }

                if (zone.Platforms != null)
                {
                    for (int p = 0; p < zone.Platforms.Count; p++)
                    {
                        var plat = zone.Platforms[p];
                        if (plat == null || plat.IsCeiling || plat.ItemsOnThis == null)
                            continue;

                        for (int it = 0; it < plat.ItemsOnThis.Count; it++)
                        {
                            var platItem = plat.ItemsOnThis[it];
                            if (platItem != null && !platItem.IsCeilingItem)
                                InspectItemTree(platItem);
                        }
                    }
                }

                // Also inspect wall-mounted fixtures (e.g. wall sinks) facing inside this room.
                if ((!roomHasBed || !roomHasBath) && zone.Segments != null)
                {
                    for (int s = 0; s < zone.Segments.Count; s++)
                    {
                        if (zone.Segments[s]?.Segment is not SegmentWallObject wall || wall.WallSections == null)
                            continue;

                        for (int secIdx = 0; secIdx < wall.WallSections.Count; secIdx++)
                        {
                            var sec = wall.WallSections[secIdx];
                            if (sec?.ItemsOnThis == null)
                                continue;

                            for (int wi = 0; wi < sec.ItemsOnThis.Count; wi++)
                            {
                                var wallItem = sec.ItemsOnThis[wi];
                                if (wallItem == null)
                                    continue;

                                Vector3 probe = wallItem.transform.position + wallItem.transform.forward * 0.25f;
                                if (IsPointInsideZoneXZ(zone, probe.x, probe.z))
                                    InspectItemTree(wallItem);
                            }
                        }
                    }
                }

                if (roomHasBed)
                    bedrooms++;
                if (roomHasBath)
                    bathrooms++;
            }

            unit.CachedTotalRooms = totalRooms;
            unit.CachedBedrooms = bedrooms;
            unit.CachedBathrooms = bathrooms;

            return (totalRooms, bedrooms, bathrooms);
        }

        /// <summary>
        /// Computes the estimated value of a single room: floor + proportional bounding walls
        /// (50% for shared walls, 100% for exterior walls) + floor furnishings + wall items (doors/windows).
        /// </summary>
        public int CalculateRoomEstimatedValue(ulong lotGuid, ZoneWallObject zone)
        {
            int total = 0;

            try
            {
                total += Mathf.Max(0, zone.GetPrice());
            }
            catch (Exception ex)
            {
                // Ignore pricing exceptions on partially initialized zones.
                Plugin.LogVerbose("ZoneRegistryService", ex);
            }

            // Bounding walls and wall-mounted items (doors, windows, paintings).
            if (zone.Segments != null)
            {
                var countedWalls = new HashSet<int>();
                foreach (var zs in zone.Segments)
                {
                    if (zs?.Segment is not SegmentWallObject wall || !countedWalls.Add(wall.InstanceID))
                        continue;

                    bool isShared = TryGetWallSides(lotGuid, wall.InstanceID, out var sides) &&
                        sides != null && sides.ZoneOnSideA.HasValue && sides.ZoneOnSideB.HasValue;
                    float share = isShared ? 0.5f : 1.0f;

                    try
                    {
                        total += Mathf.RoundToInt(Mathf.Max(0, wall.GetPrice()) * share);
                    }
                    catch (Exception ex)
                    {
                        // Ignore pricing exceptions on partially initialized walls.
                        Plugin.LogVerbose("ZoneRegistryService", ex);
                    }

                    if (wall.WallSections == null)
                        continue;

                    foreach (var section in wall.WallSections)
                    {
                        if (section?.ItemsOnThis == null)
                            continue;

                        foreach (var wallItem in section.ItemsOnThis)
                        {
                            if (wallItem != null)
                                total += Mathf.RoundToInt(GetItemPriceSafe(wallItem) * share);
                        }
                    }
                }
            }

            // Furnishings placed on non-ceiling floor platforms.
            if (zone.Platforms != null)
            {
                foreach (var platform in zone.Platforms)
                {
                    if (platform == null || platform.IsCeiling || platform.ItemsOnThis == null)
                        continue;

                    foreach (var item in platform.ItemsOnThis)
                    {
                        if (item != null && !item.IsCeilingItem)
                            total += GetItemPriceSafe(item);
                    }
                }
            }

            return total;
        }

        /// <summary>
        /// Computes the unit's sale value: custom override if configured, otherwise
        /// sum of each room's structural + wall + item value plus a proportional share
        /// of any remaining lot land value.
        /// </summary>
        public int CalculateUnitEstimatedValue(ulong lotGuid, PropertyUnit unit)
        {
            if (unit.CustomSalePrice.HasValue)
                return unit.CustomSalePrice.Value;

            var allZones = GetLotWallZones(lotGuid);
            if (allZones.Count == 0)
            {
                if (unit.CachedEstimatedValue > 0)
                    return unit.CachedEstimatedValue;

                return EstimateUnloadedUnitValueFromLot(lotGuid, unit);
            }

            var zonesById = allZones.ToDictionary(z => z.InstanceID);
            int unitBaseTotal = 0;
            float unitArea = 0f;

            foreach (int id in unit.ZoneInstanceIds)
            {
                if (!zonesById.TryGetValue(id, out var zone))
                    continue;

                unitBaseTotal += CalculateRoomEstimatedValue(lotGuid, zone);
                unitArea += Mathf.Max(0f, zone.SurfaceArea);
            }

            // Add proportional share of the lot's actual terrain land cost (using MoneyManager.GetLotTerrainCost
            // instead of LotManager.GetLotValue, which can be multiplied 10x+ on commercial/mixed-use LotTypes).
            if (unitArea > 0f && ZoneManager.Instance != null)
            {
                var perimeter = ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(lotGuid);
                if (perimeter == null)
                {
                    ulong liveGuid = ResolveLiveAssetLotGuid(lotGuid);
                    if (liveGuid != 0 && liveGuid != lotGuid)
                        perimeter = ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(liveGuid);
                }

                float lotSurface = perimeter != null ? Mathf.Max(0f, perimeter.SurfaceArea) : 0f;
                int terrainCost = lotSurface > 0f ? Mathf.Max(0, MoneyManager.GetLotTerrainCost(lotSurface)) : 0;

                if (terrainCost > 0)
                {
                    float totalArea = 0f;
                    foreach (var z in allZones)
                    {
                        totalArea += Mathf.Max(0f, z.SurfaceArea);
                    }

                    if (totalArea > 0f)
                    {
                        unitBaseTotal += Mathf.RoundToInt(terrainCost * (unitArea / totalArea));
                    }
                }
            }

            if (unitBaseTotal > 0)
                unit.CachedEstimatedValue = unitBaseTotal;

            return unitBaseTotal;
        }

        private int EstimateUnloadedUnitValueFromLot(ulong lotGuid, PropertyUnit unit)
        {
            if (unit == null)
                return 0;

            int unitRooms = unit.FallbackAnchors?.Count ?? 0;
            if (unitRooms <= 0)
                return 0;

            ulong canonical = ResolveCanonicalLotGuid(lotGuid);
            int totalLotRooms = 0;
            if (Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) && lotData != null)
            {
                for (int i = 0; i < lotData.Units.Count; i++)
                {
                    totalLotRooms += Math.Max(0, lotData.Units[i].FallbackAnchors?.Count ?? 0);
                }
            }

            if (totalLotRooms <= 0)
                totalLotRooms = unitRooms;

            int lotValue = 0;
            try
            {
                if (LotManager.Instance != null)
                {
                    ulong liveGuid = ResolveLiveAssetLotGuid(canonical);
                    lotValue = LotManager.Instance.GetLotValue(liveGuid != 0 ? liveGuid : canonical, false);
                    if (lotValue <= 0 && liveGuid != canonical)
                        lotValue = LotManager.Instance.GetLotValue(canonical, false);
                }
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("ZoneRegistryService", ex);
            }

            if (lotValue <= 0)
                return 0;

            return Math.Max(1, Mathf.RoundToInt(lotValue * ((float)unitRooms / totalLotRooms)));
        }
    }
}
