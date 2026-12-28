using System;
using System.Collections.Generic;
using ParaEstate.Models;
using ParaEstate.UI;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace ParaEstate.Services
{
    public partial class AccessControlService
    {
        /// <summary>
        /// Pre-resolved per-batch context for filtering autonomous candidate items on a multi-property lot
        /// without re-resolving the character's current room/unit or PrimaryHome status for every item.
        /// </summary>
        internal readonly struct AutonomyBatchContext
        {
            public readonly ulong LotGuid;
            public readonly LotMultiPropertyData LotData;
            public readonly PropertyUnit? CharacterUnit;
            public readonly ulong CharacterHouseholdGuid;
            public readonly string? PrimaryHomeUnitIdOnLot;

            public AutonomyBatchContext(
                ulong lotGuid,
                LotMultiPropertyData lotData,
                PropertyUnit? characterUnit,
                ulong characterHouseholdGuid,
                string? primaryHomeUnitIdOnLot)
            {
                LotGuid = lotGuid;
                LotData = lotData;
                CharacterUnit = characterUnit;
                CharacterHouseholdGuid = characterHouseholdGuid;
                PrimaryHomeUnitIdOnLot = primaryHomeUnitIdOnLot;
            }
        }

        internal bool TryCreateAutonomyBatchContext(
            AssetCharacter? character,
            ulong rawLotGuid,
            out AutonomyBatchContext context)
        {
            context = default;
            if (character == null || rawLotGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(rawLotGuid);
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || !lots.TryGetValue(canonical, out var lotData) ||
                lotData == null || !lotData.IsMultiPropertyEnabled)
            {
                return false;
            }

            PropertyUnit? charUnit = null;
            if (character.Data != null &&
                Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(character.Data.Position, out ulong charLotGuid, out var charZone, canonical) &&
                charLotGuid == canonical &&
                charZone != null)
            {
                charUnit = lotData.FindUnitByZoneId(charZone.InstanceID);
            }

            ulong hhGuid = GetCharacterHouseholdGuid(character);
            string? primaryHomeUnitId = null;
            if (hhGuid != 0)
            {
                for (int i = 0; i < lotData.Units.Count; i++)
                {
                    var u = lotData.Units[i];
                    if (u.Category == UnitCategory.Residential &&
                        u.GetEffectiveControllerHouseholdGuid() == hhGuid &&
                        Plugin.Ownership.IsPrimaryHome(hhGuid, canonical, u.UnitId))
                    {
                        primaryHomeUnitId = u.UnitId;
                        break;
                    }
                }
            }

            context = new AutonomyBatchContext(canonical, lotData, charUnit, hhGuid, primaryHomeUnitId);
            return true;
        }

        /// <summary>
        /// Batch-optimized autonomy check using pre-resolved lot and character unit context.
        /// </summary>
        internal bool CanCharacterAutonomouslyUseItemInBatch(
            AssetCharacter character,
            ItemObjectRoot item,
            in AutonomyBatchContext ctx)
        {
            if (character == null || item == null)
                return true;

            if (!TryResolveItemZone(item, out ulong itemLotGuid, out int itemZoneId, out bool isDoor, out var doorSides))
                return true;

            if (!CanCharacterUseResolvedItem(character, item, itemLotGuid, itemZoneId, isDoor, doorSides))
                return false;

            if (isDoor || itemLotGuid != ctx.LotGuid)
                return true;

            var itemUnit = ctx.LotData.FindUnitByZoneId(itemZoneId);
            if (itemUnit == null)
                return true;

            if (itemUnit.Category == UnitCategory.Commercial)
            {
                if (ctx.CharacterUnit != null &&
                    ctx.CharacterUnit.Category == UnitCategory.Residential &&
                    ctx.CharacterUnit.UnitId != itemUnit.UnitId)
                {
                    return false;
                }

                return true;
            }

            if (itemUnit.Category == UnitCategory.Residential &&
                ctx.CharacterHouseholdGuid != 0 &&
                !string.IsNullOrEmpty(ctx.PrimaryHomeUnitIdOnLot) &&
                ctx.PrimaryHomeUnitIdOnLot != itemUnit.UnitId &&
                itemUnit.GetEffectiveControllerHouseholdGuid() == ctx.CharacterHouseholdGuid &&
                (ctx.CharacterUnit == null || ctx.CharacterUnit.UnitId != itemUnit.UnitId))
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// Checks whether a character is allowed to autonomously pick/use an item on a multi-property lot.
        /// In addition to standard access control, prevents a character currently inside their own Residential unit
        /// from autonomously wandering into a downstairs Commercial venue on the same lot (e.g. carrying home-cooked food
        /// downstairs to sit at a restaurant table). Explicit player clicks on the restaurant remain allowed.
        /// </summary>
        public bool CanCharacterAutonomouslyUseItem(AssetCharacter character, ItemObjectRoot item)
        {
            if (character == null || item == null)
                return true;

            if (!TryResolveItemZone(item, out ulong itemLotGuid, out int itemZoneId, out bool isDoor, out var doorSides))
                return true;

            if (!CanCharacterUseResolvedItem(character, item, itemLotGuid, itemZoneId, isDoor, doorSides))
                return false;

            if (isDoor || character.Data == null)
                return true;

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(itemLotGuid, out var lotData) ||
                lotData == null || !lotData.IsMultiPropertyEnabled)
            {
                return true;
            }

            var itemUnit = lotData.FindUnitByZoneId(itemZoneId);
            if (itemUnit == null)
                return true;

            // Find which unit the character is currently standing in (if on the same lot).
            PropertyUnit? charUnit = null;
            if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(character.Data.Position, out ulong charLotGuid, out var charZone, itemLotGuid) &&
                charLotGuid == itemLotGuid &&
                charZone != null)
            {
                charUnit = lotData.FindUnitByZoneId(charZone.InstanceID);
            }

            if (itemUnit.Category == UnitCategory.Commercial)
            {
                // Prevent a character inside their own Residential unit from autonomously wandering
                // into a downstairs Commercial venue on the same lot.
                if (charUnit != null && charUnit.Category == UnitCategory.Residential && charUnit.UnitId != itemUnit.UnitId)
                    return false;

                return true;
            }

            // Prevent a landlord/owner who owns multiple vacant Residential apartments on the same building
            // from autonomously wandering into a non-Primary-Home apartment (unless they are already inside it).
            if (itemUnit.Category == UnitCategory.Residential)
            {
                ulong hhGuid = GetCharacterHouseholdGuid(character);
                if (hhGuid != 0 &&
                    itemUnit.GetEffectiveControllerHouseholdGuid() == hhGuid &&
                    !Plugin.Ownership.IsPrimaryHome(hhGuid, itemLotGuid, itemUnit.UnitId) &&
                    (charUnit == null || charUnit.UnitId != itemUnit.UnitId))
                {
                    for (int i = 0; i < lotData.Units.Count; i++)
                    {
                        var u = lotData.Units[i];
                        if (u.UnitId != itemUnit.UnitId &&
                            u.Category == UnitCategory.Residential &&
                            u.GetEffectiveControllerHouseholdGuid() == hhGuid &&
                            Plugin.Ownership.IsPrimaryHome(hhGuid, itemLotGuid, u.UnitId))
                        {
                            return false;
                        }
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Resolves the canonical lot and room zone containing an item, handling:
        /// - items placed on top of another item/surface (e.g. TV on a TV stand, computer on a desk) via ItemPlacedOn;
        /// - floor-placed items via FloorPlacedOn;
        /// - wall-mounted items via WallSectionPlacedOn + WallSideOn (strictly checking the mounted side for
        ///   non-door items like wall TVs, mirrors, and lights, while doors remain pass-through across both sides);
        /// - spatial fallback via TryFindZoneAtWorldPosition.
        /// </summary>
        private bool TryResolveItemZone(
            ItemObjectRoot item,
            out ulong canonicalLotGuid,
            out int zoneId,
            out bool isPassThroughDoor,
            out WallSideInfo? doorWallSides)
        {
            canonicalLotGuid = 0;
            zoneId = 0;
            isPassThroughDoor = false;
            doorWallSides = null;

            if (item == null)
                return false;

            // 1. Walk up the ItemPlacedOn chain (e.g. TV on a console, laptop on a desk, plate on a counter).
            ItemObjectRoot rootItem = item;
            for (int depth = 0; depth < 8 && rootItem.ItemPlacedOn != null && rootItem.ItemPlacedOn != rootItem; depth++)
            {
                rootItem = rootItem.ItemPlacedOn;
            }

            // 2. Ceiling-mounted items (lamps, fans, chandeliers, hanging plants):
            //    Always resolve to the room strictly BELOW the ceiling plane so the upstairs apartment's
            //    floor platform (!IsCeiling) or elevation never claims ceiling fixtures hanging below it.
            bool isCeilingItem = rootItem.IsCeilingItem || item.IsCeilingItem;
            if (isCeilingItem)
            {
                var ceilingTarget = rootItem.IsCeilingItem ? rootItem : item;
                if (Plugin.ZoneRegistry.TryResolveCeilingItemZone(ceilingTarget, out ulong ceilLot, out var ceilZone, item.LotPlacedOnGUID) &&
                    ceilLot != 0 && ceilZone != null)
                {
                    canonicalLotGuid = ceilLot;
                    zoneId = ceilZone.InstanceID;
                    return true;
                }

                return false;
            }

            // 3. Direct floor placement.
            var floorPlacedOn = rootItem.FloorPlacedOn;
            var wallZone = floorPlacedOn != null ? floorPlacedOn.WallZone : null;
            if (wallZone != null && wallZone.LotPlacedOnGUID != 0)
            {
                canonicalLotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(wallZone.LotPlacedOnGUID);
                zoneId = wallZone.InstanceID;
                return canonicalLotGuid != 0;
            }

            // 4. Wall-mounted items (doors vs wall TVs, lights, mirrors, wall sinks, paintings, etc.).
            if (rootItem.WallSectionPlacedOn?.Wall != null)
            {
                var wall = rootItem.WallSectionPlacedOn.Wall;
                canonicalLotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(wall.LotPlacedOnGUID);
                if (canonicalLotGuid != 0 &&
                    Plugin.ZoneRegistry.TryGetWallSides(canonicalLotGuid, wall.InstanceID, out var sides) &&
                    sides != null)
                {
                    if (rootItem.GetComponentInChildren<ItemObjectDoor>() != null)
                    {
                        isPassThroughDoor = true;
                        doorWallSides = sides;
                        return true;
                    }

                    // Non-door wall item: resolve the exact room side the item is mounted on.
                    if (rootItem.WallSideOn == WallVerticalSectionPartSides.SideA && sides.ZoneOnSideA.HasValue)
                    {
                        zoneId = sides.ZoneOnSideA.Value;
                        return true;
                    }

                    if (rootItem.WallSideOn == WallVerticalSectionPartSides.SideB && sides.ZoneOnSideB.HasValue)
                    {
                        zoneId = sides.ZoneOnSideB.Value;
                        return true;
                    }

                    // If mounted on SideA/SideB and that side is explicitly exterior (null), it is an exterior wall item.
                    if (rootItem.WallSideOn == WallVerticalSectionPartSides.SideA ||
                        rootItem.WallSideOn == WallVerticalSectionPartSides.SideB)
                    {
                        // Double-check with world position slightly forward in case WallSideOn is inverted on this item.
                        Vector3 probe = item.transform.position + item.transform.forward * 0.25f;
                        if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(probe, out ulong probeLot, out var probeZone, canonicalLotGuid) &&
                            probeLot == canonicalLotGuid && probeZone != null)
                        {
                            zoneId = probeZone.InstanceID;
                            return true;
                        }

                        return false;
                    }
                }
            }

            // 5. Spatial fallback using the item's world position.
            ulong hintLot = rootItem.LotPlacedOnGUID != 0
                ? rootItem.LotPlacedOnGUID
                : (item.LotPlacedOnGUID != 0
                    ? item.LotPlacedOnGUID
                    : (floorPlacedOn?.WallZone != null ? floorPlacedOn.WallZone.LotPlacedOnGUID : 0));
            if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(item.transform.position, out ulong foundLot, out var foundZone, hintLot) &&
                foundLot != 0 && foundZone != null)
            {
                canonicalLotGuid = foundLot;
                zoneId = foundZone.InstanceID;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Resolves the world-space floor elevation (Y) of the room containing <paramref name="item"/>.
        /// Used to project ceiling-item click coordinates down onto the floor of the room underneath.
        /// </summary>
        internal bool TryGetResolvedItemFloorY(ItemObjectRoot? item, out float floorY)
        {
            floorY = 0f;
            if (item == null)
                return false;

            if (item.IsCeilingItem &&
                Plugin.ZoneRegistry.TryResolveCeilingItemZone(item, out _, out var ceilZone, item.LotPlacedOnGUID) &&
                ceilZone != null)
            {
                floorY = ZoneRegistryService.GetZoneFloorWorldY(ceilZone);
                return true;
            }

            if (!TryResolveItemZone(item, out ulong lotGuid, out int zoneId, out bool isDoor, out _) ||
                isDoor || lotGuid == 0 || zoneId == 0)
            {
                return false;
            }

            var zones = Plugin.ZoneRegistry.GetLotWallZones(lotGuid);
            for (int i = 0; i < zones.Count; i++)
            {
                if (zones[i] != null && zones[i].InstanceID == zoneId)
                {
                    floorY = ZoneRegistryService.GetZoneFloorWorldY(zones[i]);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Checks whether a character is allowed to use an item on a multi-property lot.
        /// Always returns true on vanilla lots or unassigned rooms.
        /// </summary>
        public bool CanCharacterUseItem(AssetCharacter character, ItemObjectRoot item)
        {
            if (character == null || item == null)
                return true;

            if (!TryResolveItemZone(item, out ulong lotGuid, out int zoneId, out bool isDoor, out var doorSides))
                return true;

            return CanCharacterUseResolvedItem(character, item, lotGuid, zoneId, isDoor, doorSides);
        }

        private bool CanCharacterUseResolvedItem(
            AssetCharacter character,
            ItemObjectRoot item,
            ulong lotGuid,
            int zoneId,
            bool isDoor,
            WallSideInfo? doorSides)
        {
            if (isDoor && doorSides != null)
            {
                bool canA = !doorSides.ZoneOnSideA.HasValue || CanCharacterAccessZone(lotGuid, doorSides.ZoneOnSideA.Value, character);
                bool canB = !doorSides.ZoneOnSideB.HasValue || CanCharacterAccessZone(lotGuid, doorSides.ZoneOnSideB.Value, character);
                if (canA || canB)
                    return true;

                // Allow a character already standing inside a restricted zone to use its exit door
                // (or doors leading into a ResidentsOnly hallway/stairwell on the same lot) to leave.
                if (character.Data != null &&
                    IsCharacterExitingRestrictedZoneVia(character, character.Data.Position, item.transform.position))
                {
                    return true;
                }

                return false;
            }

            return CanCharacterAccessZone(lotGuid, zoneId, character);
        }

        /// <summary>
        /// Checks whether a character can access a specific room zone on a lot.
        /// </summary>
        public bool CanCharacterAccessZone(ulong lotGuid, int zoneInstanceId, AssetCharacter character)
        {
            if (lotGuid == 0 || character == null)
                return true;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                !lotData.IsMultiPropertyEnabled)
            {
                return true;
            }

            var unit = lotData.FindUnitByZoneId(zoneInstanceId);
            if (unit == null)
                return true;

            return CanCharacterAccessUnit(canonical, unit, character, zoneInstanceId);
        }

        /// <summary>
        /// Checks whether a character is allowed to walk to or stand at a world position.
        /// Always returns true outside multi-property lots or on unassigned areas.
        /// </summary>
        public bool CanCharacterAccessPosition(AssetCharacter character, Vector3 worldPos, ulong hintLotGuid = 0)
        {
            if (character == null)
                return true;

            if (!Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(worldPos, out ulong lotGuid, out var zone, hintLotGuid) || zone == null)
                return true;

            return CanCharacterAccessZone(lotGuid, zone.InstanceID, character);
        }

        /// <summary>
        /// Returns true when a character currently standing inside a restricted zone on a multi-property lot
        /// is allowed to move through the target position in order to exit (within the same unit, through a
        /// ResidentsOnly common area such as a stairwell/hallway on that same lot, or to any accessible area).
        /// Always returns false if the character is not currently inside a restricted zone, or if the target
        /// belongs to a different private unit or a StaffOnly room.
        /// </summary>
        public bool IsCharacterExitingRestrictedZoneVia(AssetCharacter character, Vector3 fromPosition, Vector3 targetPosition)
        {
            if (character == null || fromPosition == Vector3.zero)
                return false;

            if (!Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(fromPosition, out ulong startLot, out var startZone) ||
                startLot == 0 || startZone == null ||
                CanCharacterAccessZone(startLot, startZone.InstanceID, character))
            {
                return false;
            }

            if (!Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(targetPosition, out ulong targetLot, out var targetZone, startLot) ||
                targetLot != startLot || targetZone == null)
            {
                return true;
            }

            if (CanCharacterAccessZone(targetLot, targetZone.InstanceID, character))
                return true;

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(startLot, out var lotData) ||
                !lotData.IsMultiPropertyEnabled)
            {
                return false;
            }

            var startUnit = lotData.FindUnitByZoneId(startZone.InstanceID);
            var targetUnit = lotData.FindUnitByZoneId(targetZone.InstanceID);
            if (targetUnit == null)
                return true;

            if (startUnit != null && targetUnit.UnitId == startUnit.UnitId)
                return true;

            if (targetUnit.Category == UnitCategory.Common && targetUnit.CommonAccess == CommonAccessScope.ResidentsOnly)
                return true;

            return false;
        }

        /// <summary>
        /// Inspects the corners and intermediate segment midpoints of a calculated NavMeshPath to detect
        /// whether the path cuts through any room/zone on a multi-property lot that the character is not
        /// allowed to enter (e.g. taking a shortcut through a StaffOnly kitchen or a locked apartment).
        /// Always allows the character to exit a restricted zone if they are already standing inside it.
        /// </summary>
        public bool DoesPathCrossRestrictedZone(
            AssetCharacter? character,
            NavMeshPath? path,
            out HashSet<ulong> crossedLotGuids)
        {
            return DoesPathCrossRestrictedZone(character, path, out crossedLotGuids, out _);
        }

        public bool DoesPathCrossRestrictedZone(
            AssetCharacter? character,
            NavMeshPath? path,
            out HashSet<ulong> crossedLotGuids,
            out string? firstBlockDetail)
        {
            crossedLotGuids = null!;
            firstBlockDetail = null;
            if (character == null || path == null || path.status == NavMeshPathStatus.PathInvalid)
                return false;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return false;

            Vector3[] corners = path.corners;
            if (corners == null || corners.Length < 2)
                return false;

            // Fast path AABB overlap check against all loaded multi-property lots.
            float pathMinX = corners[0].x;
            float pathMaxX = corners[0].x;
            float pathMinZ = corners[0].z;
            float pathMaxZ = corners[0].z;
            for (int i = 1; i < corners.Length; i++)
            {
                Vector3 c = corners[i];
                if (c.x < pathMinX) pathMinX = c.x;
                if (c.x > pathMaxX) pathMaxX = c.x;
                if (c.z < pathMinZ) pathMinZ = c.z;
                if (c.z > pathMaxZ) pathMaxZ = c.z;
            }

            if (!Plugin.ZoneRegistry.DoesBoundsOverlapAnyMultiPropertyLotXZ(pathMinX, pathMaxX, pathMinZ, pathMaxZ))
                return false;

            // If the character is currently standing inside a restricted zone (e.g. after ending a visit
            // or a guest pass expiring while they were inside) and is trying to reach an ACCESSIBLE
            // destination, allow the path to pass through the restricted apartment's rooms so they can exit!
            ulong startRestrictedLot = 0;
            int startRestrictedZoneId = -1;
            if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(corners[0], out ulong sLot, out var sZone) &&
                sLot != 0 && sZone != null &&
                !CanCharacterAccessZone(sLot, sZone.InstanceID, character))
            {
                startRestrictedLot = sLot;
                startRestrictedZoneId = sZone.InstanceID;

                Vector3 destination = corners[corners.Length - 1];
                if (CanCharacterAccessPosition(character, destination) ||
                    IsCharacterExitingRestrictedZoneVia(character, corners[0], destination))
                {
                    return false;
                }
            }

            string? capturedDetail = null;

            bool IsForbiddenSample(Vector3 point, out ulong lotGuid)
            {
                lotGuid = 0;
                if (!Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(point, out ulong foundLot, out var zone) ||
                    foundLot == 0 || zone == null)
                {
                    return false;
                }

                if (foundLot == startRestrictedLot && zone.InstanceID == startRestrictedZoneId)
                    return false;

                if (startRestrictedLot != 0 && IsCharacterExitingRestrictedZoneVia(character, corners[0], point))
                    return false;

                if (!CanCharacterAccessZone(foundLot, zone.InstanceID, character))
                {
                    // Raised foundations / crawlspaces (< 1.5m ceiling height) are non-walkable structural voids:
                    // exterior entrance stairs or porch ramps climbing over a foundation must never be treated
                    // as trespassing into a private room.
                    float fy = ZoneRegistryService.GetZoneFloorWorldY(zone);
                    float rh = ZoneRegistryService.GetZoneRoomHeight(zone, fy);
                    if (rh < 1.5f)
                        return false;

                    lotGuid = foundLot;
                    if (capturedDetail == null && Plugin.Settings?.VerboseLogging?.Value == true)
                    {
                        string unitName = "unknown";
                        if (Plugin.SaveService.CurrentState.Lots.TryGetValue(foundLot, out var ld))
                        {
                            var u = ld.FindUnitByZoneId(zone.InstanceID);
                            if (u != null) unitName = $"{u.DisplayName}({u.Category})";
                        }
                        capturedDetail = $"pt={point} zone={zone.InstanceID} layer={zone.Layer} floorY={fy:F2} h={rh:F2} unit='{unitName}' charHh={GetCharacterHouseholdGuid(character)}";
                    }
                    return true;
                }

                return false;
            }

            for (int i = 0; i < corners.Length - 1; i++)
            {
                Vector3 a = corners[i];
                Vector3 b = corners[i + 1];

                // Check endpoint corner b.
                if (IsForbiddenSample(b, out ulong lotB))
                    (crossedLotGuids ??= new HashSet<ulong>()).Add(lotB);

                // Check segment midpoint (and quarter points on longer straight segments).
                float dist = Vector3.Distance(a, b);
                if (dist > 0.35f)
                {
                    if (IsForbiddenSample((a + b) * 0.5f, out ulong lotMid))
                        (crossedLotGuids ??= new HashSet<ulong>()).Add(lotMid);
                }

                if (dist > 2.2f)
                {
                    if (IsForbiddenSample(Vector3.Lerp(a, b, 0.25f), out ulong lotQ1))
                        (crossedLotGuids ??= new HashSet<ulong>()).Add(lotQ1);
                    if (IsForbiddenSample(Vector3.Lerp(a, b, 0.75f), out ulong lotQ3))
                        (crossedLotGuids ??= new HashSet<ulong>()).Add(lotQ3);
                }
            }

            firstBlockDetail = capturedDetail;
            return crossedLotGuids != null && crossedLotGuids.Count > 0;
        }

        /// <summary>
        /// Temporarily disables NavMeshLinks on doors leading into restricted zones on the crossed
        /// multi-property lot(s) and recalculates the NavMeshPath so the character routes around
        /// forbidden areas (e.g. walking around to a restaurant's main entrance instead of cutting
        /// through a StaffOnly kitchen back door). Immediately re-enables all door links in finally.
        /// </summary>
        public bool TryRecalculatePathAvoidingRestrictedDoors(
            AssetCharacter character,
            Vector3 fromPosition,
            Vector3 targetPosition,
            HashSet<ulong> crossedLotGuids,
            out NavMeshPath safePath)
        {
            safePath = new NavMeshPath();
            if (character == null || crossedLotGuids == null || crossedLotGuids.Count == 0)
                return false;

            // Allow exiting the zone the character is currently standing in (if restricted).
            ulong startRestrictedLot = 0;
            int startRestrictedZoneId = -1;
            if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(fromPosition, out ulong sLot, out var sZone) &&
                sLot != 0 && sZone != null &&
                !CanCharacterAccessZone(sLot, sZone.InstanceID, character))
            {
                startRestrictedLot = sLot;
                startRestrictedZoneId = sZone.InstanceID;
            }

            var disabledLinks = new List<NavMeshLink>();

            try
            {
                foreach (ulong canonicalLot in crossedLotGuids)
                {
                    if (canonicalLot == 0)
                        continue;

                    var cachedDoors = Plugin.ZoneRegistry.GetLotDoors(canonicalLot);
                    for (int d = 0; d < cachedDoors.Count; d++)
                    {
                        var item = cachedDoors[d].Item;
                        var door = cachedDoors[d].Door;
                        if (item == null || door == null || door.Links == null || door.Links.Count == 0)
                            continue;

                        var wall = item.WallSectionPlacedOn?.Wall;
                        if (wall == null)
                            continue;

                        if (!Plugin.ZoneRegistry.TryGetWallSides(canonicalLot, wall.InstanceID, out var sides) || sides == null)
                            continue;

                        bool sideABlocked = sides.ZoneOnSideA.HasValue &&
                            !(canonicalLot == startRestrictedLot && sides.ZoneOnSideA.Value == startRestrictedZoneId) &&
                            !CanCharacterAccessZone(canonicalLot, sides.ZoneOnSideA.Value, character);

                        bool sideBBlocked = sides.ZoneOnSideB.HasValue &&
                            !(canonicalLot == startRestrictedLot && sides.ZoneOnSideB.Value == startRestrictedZoneId) &&
                            !CanCharacterAccessZone(canonicalLot, sides.ZoneOnSideB.Value, character);

                        if (!sideABlocked && !sideBBlocked)
                            continue;

                        for (int l = 0; l < door.Links.Count; l++)
                        {
                            var link = door.Links[l];
                            if (link != null && link.enabled)
                            {
                                link.enabled = false;
                                disabledLinks.Add(link);
                            }
                        }
                    }
                }

                if (disabledLinks.Count == 0)
                    return false;

                int areaMask = PathfindingManager.GetCharacterNavmeshAreaMaskUsable(character);
                bool ok = NavMesh.CalculatePath(fromPosition, targetPosition, areaMask, safePath);
                if (!ok || safePath.status != NavMeshPathStatus.PathComplete)
                    return false;

                return !DoesPathCrossRestrictedZone(character, safePath, out _);
            }
            finally
            {
                for (int i = 0; i < disabledLinks.Count; i++)
                {
                    if (disabledLinks[i] != null)
                        disabledLinks[i].enabled = true;
                }
            }
        }

        /// <summary>
        /// Returns a human-readable denial reason if the character cannot access the clicked item or world position,
        /// or null if access is allowed.
        /// </summary>
        public string? GetAccessDenialReason(AssetCharacter character, Vector3 worldPos, ItemObjectRoot? item, ulong hintLotGuid = 0)
        {
            if (character == null)
                return null;

            ulong lotGuid = 0;
            int? zoneId = null;

            if (item != null)
            {
                if (CanCharacterUseItem(character, item))
                    return null;

                if (TryResolveItemZone(item, out ulong resolvedLot, out int resolvedZoneId, out bool isDoor, out var doorSides))
                {
                    lotGuid = resolvedLot;
                    if (!isDoor)
                    {
                        zoneId = resolvedZoneId;
                    }
                    else if (doorSides != null)
                    {
                        zoneId = doorSides.ZoneOnSideA ?? doorSides.ZoneOnSideB;
                    }
                }
            }
            else if (worldPos != Vector3.zero)
            {
                if (!Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(worldPos, out lotGuid, out var zone, hintLotGuid) || zone == null)
                    return null;

                zoneId = zone.InstanceID;
                if (CanCharacterAccessZone(lotGuid, zoneId.Value, character))
                    return null;
            }
            else
            {
                return null;
            }

            if (lotGuid != 0 && zoneId.HasValue &&
                Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out var lotData))
            {
                var unit = lotData.FindUnitByZoneId(zoneId.Value);
                if (unit != null)
                    return FormatDenialMessage(unit, zoneId.Value);
            }

            return Loc.T("access.inaccessible_area");
        }

        private static string FormatDenialMessage(PropertyUnit unit, int? zoneInstanceId = null)
        {
            if (unit.Category == UnitCategory.Common && unit.CommonAccess == CommonAccessScope.ResidentsOnly)
                return Loc.T("access.residents_only", unit.DisplayName);

            if (unit.Category == UnitCategory.Commercial)
            {
                if (unit.Occupancy == OccupancyStatus.ForSale)
                    return Loc.T("access.for_sale", unit.DisplayName);
                if (unit.Occupancy == OccupancyStatus.ForRent)
                    return Loc.T("access.for_rent", unit.DisplayName);

                if (unit.IsOfficeOrCompany || (zoneInstanceId.HasValue && unit.IsZoneStaffOnly(zoneInstanceId.Value)))
                {
                    return Loc.T(unit.IsOfficeOrCompany ? "access.office_staff_only" : "access.staff_only", unit.DisplayName);
                }

                string hours = Plugin.MixedUse.FormatOpeningHours(unit);
                return Loc.T("access.closed_hours", unit.DisplayName, hours);
            }

            if (unit.Occupancy == OccupancyStatus.ForRent)
                return Loc.T("access.for_rent", unit.DisplayName);

            ulong controller = unit.GetEffectiveControllerHouseholdGuid();
            if (controller == 0)
                return Loc.T("access.for_sale", unit.DisplayName);

            string ownerName = Plugin.Ownership.GetHouseholdDisplayName(controller);
            string roleTag = Loc.T(unit.Occupancy == OccupancyStatus.Rented ? "access.role_tenant" : "access.role_private");
            return Loc.T("access.private_unit", unit.DisplayName, roleTag, ownerName);
        }

        /// <summary>
        /// Core unit access policy shared by pathfinding, autonomy, doors, mixed-use hours, and lease rules.
        /// </summary>
        public bool CanCharacterAccessUnit(ulong lotGuid, PropertyUnit unit, AssetCharacter character, int? zoneInstanceId = null)
        {
            if (unit.Category == UnitCategory.Common)
            {
                if (unit.CommonAccess == CommonAccessScope.Public)
                    return true;

                // ResidentsOnly common area (e.g., condo stairs, hallways):
                // allowed for any household owning/renting a unit on the lot, their guests, and employees working on the lot.
                ulong charHouseholdGuid = GetCharacterHouseholdGuid(character);
                if (charHouseholdGuid != 0 && Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(lotGuid, charHouseholdGuid))
                    return true;

                if (IsCharacterEmployeeOnLot(lotGuid, character))
                    return true;

                return IsGuestOfAnyLotResident(lotGuid, character.GUID);
            }

            ulong controllerHouseholdGuid = unit.GetEffectiveControllerHouseholdGuid();

            if (unit.Category == UnitCategory.Commercial)
            {
                ulong charHh = GetCharacterHouseholdGuid(character);

                // The commercial unit's controller (owner or tenant) and their guests can always enter, even after hours.
                if (controllerHouseholdGuid != 0)
                {
                    if (charHh == controllerHouseholdGuid ||
                        HasExplicitGuestPass(lotGuid, unit.UnitId, character.GUID) ||
                        IsInSocialGroupWithHousehold(character.GUID, controllerHouseholdGuid))
                    {
                        return true;
                    }
                }

                // Employees working at this unit's company (or any company on the lot if unassigned)
                // can enter commercial spaces, offices, and StaffOnly backrooms even outside public hours.
                if (Plugin.MixedUse.IsCommercialUnitOperational(unit) &&
                    IsCharacterEmployeeForUnit(lotGuid, unit, character))
                {
                    return true;
                }

                // Pure Office / Company units are restricted strictly to staff, owners, and invited guests —
                // never open to random public passersby/customers.
                if (unit.IsOfficeOrCompany)
                    return false;

                // StaffOnly rooms (kitchen, backroom, private office) are closed to customers/public.
                if (zoneInstanceId.HasValue && unit.IsZoneStaffOnly(zoneInstanceId.Value))
                    return false;

                // Public customers / NPCs can enter only while the commercial unit is operational and open.
                return Plugin.MixedUse.IsCommercialUnitOpen(unit);
            }

            if (controllerHouseholdGuid == 0)
            {
                // Unowned / For Sale / For Rent residential units are locked until purchased or rented.
                return false;
            }

            // Residential private unit:
            ulong householdGuid = GetCharacterHouseholdGuid(character);
            if (householdGuid == controllerHouseholdGuid)
                return true;

            // Check explicit guest pass or active SocialGroup with a member of the unit's controlling household.
            if (HasExplicitGuestPass(lotGuid, unit.UnitId, character.GUID))
                return true;

            return IsInSocialGroupWithHousehold(character.GUID, controllerHouseholdGuid);
        }

        private bool IsGuestOfAnyLotResident(ulong lotGuid, ulong characterGuid)
        {
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out var lotData))
                return false;

            foreach (var unit in lotData.Units)
            {
                if (unit.Category == UnitCategory.Common)
                    continue;

                if (HasExplicitGuestPass(lotGuid, unit.UnitId, characterGuid))
                    return true;

                ulong controller = unit.GetEffectiveControllerHouseholdGuid();
                if (controller != 0 && IsInSocialGroupWithHousehold(characterGuid, controller))
                    return true;
            }

            return false;
        }

        public bool HasExplicitGuestPass(ulong lotGuid, string unitId, ulong characterGuid)
        {
            if (lotGuid == 0 || string.IsNullOrEmpty(unitId) || characterGuid == 0 || _explicitGuests.Count == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            return _explicitGuests.ContainsKey((canonical, unitId, characterGuid));
        }

        /// <summary>
        /// Returns true if the character works at the specific company bound to this unit
        /// (or any company on the lot if the unit does not specify an AssignedCompanyGuid).
        /// </summary>
        public static bool IsCharacterEmployeeForUnit(ulong lotGuid, PropertyUnit unit, AssetCharacter? character)
        {
            if (character == null || OccupationsManager.Instance == null)
                return false;

            if (unit.AssignedCompanyGuid != 0)
            {
                var occMgr = OccupationsManager.Instance;
                if (occMgr.HasCharacterOccupationInCompany(character, unit.AssignedCompanyGuid, Setting.SchoolJobTypes.Job) ||
                    occMgr.HasCharacterOccupationInCompany(character, unit.AssignedCompanyGuid, Setting.SchoolJobTypes.School))
                {
                    return true;
                }

                if (character.Data != null)
                {
                    int[] candidateIndices =
                    {
                        character.Data.TownAutonomyForcedOccupation,
                        character.Data.OccupationIndexToGoTo,
                        character.Data.CurrentOccupationIndex
                    };

                    for (int i = 0; i < candidateIndices.Length; i++)
                    {
                        int idx = candidateIndices[i];
                        if (idx < 0)
                            continue;

                        var occ = occMgr.GetOccupationByIndex(character, idx);
                        if (occ != null && occ.Company == unit.AssignedCompanyGuid)
                            return true;
                    }
                }

                return false;
            }

            return IsCharacterEmployeeOnLot(lotGuid, character);
        }

        /// <summary>
        /// Returns true if the character works (or attends school) at any Setting.Company attached to this lot
        /// (including open commercial workplaces like Chez Maurice and rabbit-hole office companies).
        /// </summary>
        public static bool IsCharacterEmployeeOnLot(ulong lotGuid, AssetCharacter? character)
        {
            if (lotGuid == 0 || character == null || OccupationsManager.Instance == null)
                return false;

            var companies = Plugin.LotIntegrity.GetLotCompanyGuids(lotGuid);
            if (companies.Count == 0)
                return false;

            var occMgr = OccupationsManager.Instance;
            for (int i = 0; i < companies.Count; i++)
            {
                ulong companyGuid = companies[i];
                if (companyGuid == 0)
                    continue;

                if (occMgr.HasCharacterOccupationInCompany(character, companyGuid, Setting.SchoolJobTypes.Job) ||
                    occMgr.HasCharacterOccupationInCompany(character, companyGuid, Setting.SchoolJobTypes.School))
                {
                    return true;
                }
            }

            // Also recognize workers heading to or dispatched by TownAutonomy / OccupationIndexToGoTo.
            if (character.Data != null)
            {
                int[] candidateIndices =
                {
                    character.Data.TownAutonomyForcedOccupation,
                    character.Data.OccupationIndexToGoTo,
                    character.Data.CurrentOccupationIndex
                };

                for (int idxPos = 0; idxPos < candidateIndices.Length; idxPos++)
                {
                    int occIdx = candidateIndices[idxPos];
                    if (occIdx < 0)
                        continue;

                    var occ = occMgr.GetOccupationByIndex(character, occIdx);
                    if (occ != null && occ.Company != 0 && companies.Contains(occ.Company))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Returns true if the given lot has ParaEstate multi-property mode enabled and outputs its lot data.
        /// </summary>
        public bool IsMultiPropertyLot(ulong lotGuid, out LotMultiPropertyData? lotData)
        {
            lotData = null;
            if (lotGuid == 0 || Plugin.SaveService?.CurrentState?.Lots == null)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (canonical == 0)
                return false;

            if (Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var found) &&
                found != null && found.IsMultiPropertyEnabled)
            {
                lotData = found;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Computes the combined estimated value of the units belonging to <paramref name="householdGuid"/>
        /// on a multi-property lot. Returns false on vanilla lots so callers fall back to LotManager.GetLotValue.
        /// </summary>
        /// <param name="ownedOnly">
        /// When true (e.g. "Own a house worth X" goals), counts only units with OwnerHouseholdGuid == householdGuid.
        /// When false (e.g. bills/taxes), counts units effectively controlled/occupied by householdGuid.
        /// </param>
        public bool TryGetHouseholdLotPropertyValue(ulong lotGuid, ulong householdGuid, bool ownedOnly, out int totalValue)
        {
            totalValue = 0;
            if (!IsMultiPropertyLot(lotGuid, out var lotData) || lotData == null)
                return false;

            if (householdGuid == 0)
                return true;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            int sum = 0;
            for (int i = 0; i < lotData.Units.Count; i++)
            {
                var unit = lotData.Units[i];
                if (unit == null)
                    continue;

                bool matches = ownedOnly
                    ? unit.OwnerHouseholdGuid == householdGuid
                    : unit.GetEffectiveControllerHouseholdGuid() == householdGuid;

                if (!matches)
                    continue;

                sum += Math.Max(0, Plugin.ZoneRegistry.CalculateUnitEstimatedValue(canonical, unit));
            }

            totalValue = sum;
            return true;
        }

        /// <summary>
        /// Returns true if <paramref name="item"/> belongs to a unit controlled by <paramref name="householdGuid"/>
        /// on a multi-property lot. Always returns true on vanilla (non-multi-property) lots.
        /// </summary>
        public bool DoesItemBelongToHouseholdOnMultiPropertyLot(ItemObjectRoot? item, ulong lotGuid, ulong householdGuid)
        {
            if (!IsMultiPropertyLot(lotGuid, out var lotData) || lotData == null)
                return true;

            if (item == null || householdGuid == 0)
                return false;

            if (!TryResolveItemZone(item, out _, out int zoneId, out bool isDoor, out var doorSides))
                return false;

            if (isDoor && doorSides != null)
            {
                if (doorSides.ZoneOnSideA.HasValue)
                {
                    var unitA = lotData.FindUnitByZoneId(doorSides.ZoneOnSideA.Value);
                    if (unitA != null && unitA.GetEffectiveControllerHouseholdGuid() == householdGuid)
                        return true;
                }

                if (doorSides.ZoneOnSideB.HasValue)
                {
                    var unitB = lotData.FindUnitByZoneId(doorSides.ZoneOnSideB.Value);
                    if (unitB != null && unitB.GetEffectiveControllerHouseholdGuid() == householdGuid)
                        return true;
                }

                return false;
            }

            var unit = lotData.FindUnitByZoneId(zoneId);
            return unit != null && unit.GetEffectiveControllerHouseholdGuid() == householdGuid;
        }

        /// <summary>
        /// Returns true if <paramref name="item"/> is relevant to <paramref name="character"/> on a multi-property lot:
        /// either inside a unit controlled by their household, or inside the specific unit they are currently standing in.
        /// Always returns true on vanilla lots.
        /// </summary>
        public bool DoesItemBelongToCharacterScopeOnMultiPropertyLot(ItemObjectRoot? item, ulong lotGuid, AssetCharacter? character)
        {
            if (!IsMultiPropertyLot(lotGuid, out var lotData) || lotData == null)
                return true;

            if (item == null || character == null)
                return false;

            ulong hhGuid = GetCharacterHouseholdGuid(character);
            if (hhGuid != 0 && DoesItemBelongToHouseholdOnMultiPropertyLot(item, lotGuid, hhGuid))
                return true;

            if (character.Data != null &&
                TryResolveItemZone(item, out ulong itemLotGuid, out int itemZoneId, out _, out _) &&
                Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(character.Data.Position, out ulong charLotGuid, out var charZone, itemLotGuid) &&
                charLotGuid == itemLotGuid &&
                charZone != null)
            {
                var charUnit = lotData.FindUnitByZoneId(charZone.InstanceID);
                var itemUnit = lotData.FindUnitByZoneId(itemZoneId);
                if (charUnit != null && itemUnit != null && charUnit.UnitId == itemUnit.UnitId)
                    return true;
            }

            return false;
        }

        internal static ulong GetCharacterHouseholdGuid(AssetCharacter character)
        {
            if (character.Household != null)
                return character.Household.GUID;

            var hh = HouseholdManager.Instance?.GetHouseholdOfCharacter(character);
            return hh != null ? hh.GUID : 0;
        }

        private static bool IsInSocialGroupWithHousehold(ulong characterGuid, ulong targetHouseholdGuid)
        {
            if (characterGuid == 0 || targetHouseholdGuid == 0)
                return false;

            var group = SocialGroupManager.Instance?.GetCharacterCurrentSocialGroup(characterGuid);
            if (group?.CharactersInGroup == null || HouseholdManager.Instance == null)
                return false;

            foreach (ulong memberGuid in group.CharactersInGroup)
            {
                if (memberGuid == characterGuid)
                    continue;

                var memberHousehold = HouseholdManager.Instance.GetHouseholdOfCharacter(memberGuid);
                if (memberHousehold != null && memberHousehold.GUID == targetHouseholdGuid)
                    return true;
            }

            return false;
        }
    }
}
