using System;
using ParaEstate.Models;
using ParaEstate.UI;
using UnityEngine;

namespace ParaEstate.Services
{
    /// <summary>
    /// Describes the active household's Build Mode permissions on a wall segment.
    /// </summary>
    public enum WallBuildPermission
    {
        /// <summary>Neither side is controlled by the active household.</summary>
        None = 0,
        /// <summary>Only Side A is controlled by the active household (paint/decorations on Side A only).</summary>
        SideAOnly = 1,
        /// <summary>Only Side B is controlled by the active household (paint/decorations on Side B only).</summary>
        SideBOnly = 2,
        /// <summary>Both sides are controlled (or unrestricted mode): full structural editing allowed.</summary>
        Full = 3
    }

    /// <summary>
    /// Evaluates Build Mode constraints for multi-property lots:
    /// - Unrestricted on vanilla lots, in Edit Town / Free Build mode, when no household is active,
    ///   or when the active household owns all private units on the lot.
    /// - Under partial ownership:
    ///   * Wall owned on both sides (Side A &amp; Side B): full structural editing and demolition allowed
    ///     (including tearing down a dividing wall to merge two owned units).
    ///   * Wall owned on one side only: painting and non-cutout decorations allowed on the owned side only;
    ///     structural edits, demolition, movement, and pass-through doors/windows are blocked.
    ///   * Wall owned on neither side: all edits blocked.
    ///   * Floors &amp; items: allowed only inside rooms controlled by the active household.
    /// </summary>
    public class BuildPermissionService
    {
        private float _lastToastTime = -10f;
        private string _lastToastMessage = string.Empty;

        /// <summary>
        /// Sandbox override toggled from the F8 Unit Editor: when true, bypasses all unit/boundary-wall
        /// restrictions AND enables Paralives' native Edit Town / Build Outside Lot mode.
        /// </summary>
        public bool SandboxBuildAnywhere { get; private set; }

        public void SetSandboxBuildAnywhere(bool enabled)
        {
            SandboxBuildAnywhere = enabled;

            var player = ResolvePlayer(0);
            if (player != null && player.IsEditingTown != enabled)
            {
                try
                {
                    new ProcessCheatCommandEvent().TOGGLEEDITTOWN();
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"[Sandbox] TOGGLEEDITTOWN fallback: {ex.Message}");
                    player.IsEditingTown = enabled;
                }
            }

            if (SegmentManager.Instance != null)
            {
                SegmentManager.Instance.ToggleWallColliders(true, 0);
            }

            RoomVisibilityService.Instance?.MarkDirty();
        }

        /// <summary>
        /// Resolves the Player instance corresponding to a MessageBase.PlayerIndex (or primary player).
        /// </summary>
        public static Player? ResolvePlayer(int playerIndex = 0)
        {
            var players = PlayerManager.Instance?.Players;
            if (players == null || players.Count == 0)
                return null;

            if (playerIndex >= 0 && playerIndex < players.Count)
                return players[playerIndex];

            return players[0];
        }

        /// <summary>
        /// Returns true if Build Mode partial-ownership restrictions should be enforced on the given lot.
        /// </summary>
        public bool ShouldEnforceBuildRestrictions(
            ulong lotGuid,
            Player? player,
            out ulong activeHouseholdGuid,
            out LotMultiPropertyData? lotData)
        {
            activeHouseholdGuid = 0;
            lotData = null;

            lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (lotGuid == 0)
                return false;

            // Sandbox / Build Anywhere or Free Build / Edit Town mode always bypasses restrictions.
            if (SandboxBuildAnywhere || (player != null && player.IsEditingTown))
                return false;

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out lotData) ||
                lotData == null ||
                !lotData.IsMultiPropertyEnabled)
            {
                return false;
            }

            // If no active household is selected (e.g. town/map editor), allow full editing.
            if (HouseholdManager.Instance == null || HouseholdManager.Instance.CurrentHouseholdGUID == 0)
                return false;

            activeHouseholdGuid = HouseholdManager.Instance.CurrentHouseholdGUID;

            // Owning and directly controlling all private units on the lot (none leased out)
            // grants full vanilla Build Mode permissions.
            if (lotData.ControlsAllPrivateUnits(activeHouseholdGuid))
                return false;

            return true;
        }

        /// <summary>
        /// Returns true if the given household controls the specified room zone for decorating/furnishing
        /// (either as owner-occupier, as active tenant, or as full-lot owner over Common/unassigned rooms).
        /// </summary>
        public static bool DoesHouseholdControlZone(LotMultiPropertyData lotData, int zoneInstanceId, ulong householdGuid)
        {
            if (householdGuid == 0)
                return false;

            var unit = lotData.FindUnitByZoneId(zoneInstanceId);
            if (unit == null || unit.Category == UnitCategory.Common)
                return lotData.OwnsAllPrivateUnits(householdGuid);

            return unit.GetEffectiveControllerHouseholdGuid() == householdGuid;
        }

        /// <summary>
        /// Returns true if the given household owns (and is not merely renting) the specified room zone
        /// and has full structural modification rights over it (including Common/unassigned rooms for a full-lot owner).
        /// </summary>
        public static bool DoesHouseholdOwnZoneStructurally(LotMultiPropertyData lotData, int zoneInstanceId, ulong householdGuid)
        {
            if (householdGuid == 0)
                return false;

            var unit = lotData.FindUnitByZoneId(zoneInstanceId);
            if (unit == null || unit.Category == UnitCategory.Common)
                return lotData.OwnsAllPrivateUnits(householdGuid);

            return unit.OwnerHouseholdGuid == householdGuid && unit.Occupancy != OccupancyStatus.Rented;
        }

        /// <summary>
        /// Returns true if the given household is a tenant (not owner) of the specified room zone.
        /// </summary>
        public static bool IsHouseholdTenantOfZone(LotMultiPropertyData lotData, int zoneInstanceId, ulong householdGuid)
        {
            if (householdGuid == 0)
                return false;

            var unit = lotData.FindUnitByZoneId(zoneInstanceId);
            return unit != null && unit.IsTenant(householdGuid);
        }

        /// <summary>
        /// Returns true if the given household owns the specified room zone but is currently leasing it to a tenant.
        /// </summary>
        public static bool IsHouseholdLandlordOfZone(LotMultiPropertyData lotData, int zoneInstanceId, ulong householdGuid)
        {
            if (householdGuid == 0)
                return false;

            var unit = lotData.FindUnitByZoneId(zoneInstanceId);
            return unit != null && unit.IsLandlord(householdGuid);
        }

        /// <summary>
        /// Returns true if the given household controls at least one private unit that has a room on the specified floor layer.
        /// Used to allow placing items (doormats, umbrella stands, cafe tables) in common spaces on the same floor.
        /// </summary>
        public static bool DoesHouseholdControlUnitOnFloor(
            ulong lotGuid,
            LotMultiPropertyData lotData,
            ulong householdGuid,
            int floorLayer)
        {
            if (lotGuid == 0 || householdGuid == 0)
                return false;

            var wallZones = Plugin.ZoneRegistry.GetLotWallZones(lotGuid);
            foreach (var zone in wallZones)
            {
                if (zone.Layer != floorLayer)
                    continue;

                if (DoesHouseholdControlZone(lotData, zone.InstanceID, householdGuid))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Returns true if the specified zone side is exterior (no zone), unassigned, or a Common area
        /// (i.e. NOT another private Residential/Commercial unit).
        /// </summary>
        private static bool IsExteriorOrCommonSide(LotMultiPropertyData lotData, int? zoneInstanceId)
        {
            if (!zoneInstanceId.HasValue)
                return true;

            var unit = lotData.FindUnitByZoneId(zoneInstanceId.Value);
            return unit == null || unit.Category == UnitCategory.Common;
        }

        /// <summary>
        /// Returns true if the active household can hang non-cutout decorations (awnings, signs, lamps, plaques)
        /// on the specified side of a boundary wall. Allowed when:
        /// - The household owns that side, OR
        /// - The household owns the opposite side AND this side faces the exterior or a Common area (not another private unit).
        /// </summary>
        private bool CanDecorateWallSide(
            SegmentObject wallSegment,
            WallVerticalSectionPartSides wallSide,
            Player? player)
        {
            ulong lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(wallSegment.LotPlacedOnGUID);
            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var lotData) || lotData == null)
                return true;

            if ((!Plugin.ZoneRegistry.TryGetWallSides(lotGuid, wallSegment.InstanceID, out var sides) || sides == null) &&
                !Plugin.ZoneRegistry.HasWallSideCache(lotGuid))
            {
                Plugin.ZoneRegistry.RefreshLot(lotGuid);
                Plugin.ZoneRegistry.TryGetWallSides(lotGuid, wallSegment.InstanceID, out sides);
            }

            if (sides == null)
                return EvaluateWallAccess(wallSegment, player) == WallBuildPermission.Full;

            bool ownsA = sides.ZoneOnSideA.HasValue &&
                DoesHouseholdControlZone(lotData, sides.ZoneOnSideA.Value, householdGuid);
            bool ownsB = sides.ZoneOnSideB.HasValue &&
                DoesHouseholdControlZone(lotData, sides.ZoneOnSideB.Value, householdGuid);

            if (ownsA && ownsB)
                return true;

            if (wallSide == WallVerticalSectionPartSides.SideA)
            {
                if (ownsA)
                    return true;
                // Side B is ours and Side A faces exterior or a Common area (e.g. facade awning / hallway plaque).
                return ownsB && IsExteriorOrCommonSide(lotData, sides.ZoneOnSideA);
            }

            if (wallSide == WallVerticalSectionPartSides.SideB)
            {
                if (ownsB)
                    return true;
                // Side A is ours and Side B faces exterior or a Common area (e.g. facade awning / hallway plaque).
                return ownsA && IsExteriorOrCommonSide(lotData, sides.ZoneOnSideB);
            }

            return false;
        }

        /// <summary>
        /// Evaluates which side(s) of a wall segment the active player is allowed to edit.
        /// </summary>
        public WallBuildPermission EvaluateWallAccess(SegmentObject? segment, Player? player)
        {
            if (segment == null)
                return WallBuildPermission.Full;

            ulong lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(segment.LotPlacedOnGUID);
            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var lotData) || lotData == null)
                return WallBuildPermission.Full;

            if ((!Plugin.ZoneRegistry.TryGetWallSides(lotGuid, segment.InstanceID, out var sides) || sides == null) &&
                !Plugin.ZoneRegistry.HasWallSideCache(lotGuid))
            {
                Plugin.ZoneRegistry.RefreshLot(lotGuid);
                Plugin.ZoneRegistry.TryGetWallSides(lotGuid, segment.InstanceID, out sides);
            }

            if (sides == null)
            {
                // Standalone wall not bounding any room (e.g. a partial partition or L-wall inside an apartment):
                // match its 2D XZ midpoint directly on the wall's floor layer so Node Y offsets or the wall's own
                // collider never cause a false denial.
                Vector3 center = segment.GetCenter();
                int wallLayer = segment.NodeA != null
                    ? segment.NodeA.Layer
                    : (segment.NodeB != null ? segment.NodeB.Layer : (player != null ? player.CurrentHoveredFloorLayer : 0));

                var zones = Plugin.ZoneRegistry.GetLotWallZones(lotGuid);
                for (int i = 0; i < zones.Count; i++)
                {
                    var z = zones[i];
                    if (z.Layer == wallLayer && ZoneRegistryService.IsPointInsideZoneXZ(z, center.x, center.z))
                    {
                        return DoesHouseholdControlZone(lotData, z.InstanceID, householdGuid)
                            ? WallBuildPermission.Full
                            : WallBuildPermission.None;
                    }
                }

                // Fallback: try world-position lookup if layer did not match.
                if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(center, out ulong posLot, out var zone, lotGuid) &&
                    posLot == lotGuid && zone != null &&
                    DoesHouseholdControlZone(lotData, zone.InstanceID, householdGuid))
                {
                    return WallBuildPermission.Full;
                }

                return WallBuildPermission.None;
            }

            bool ownsA = sides.ZoneOnSideA.HasValue &&
                DoesHouseholdControlZone(lotData, sides.ZoneOnSideA.Value, householdGuid);
            bool ownsB = sides.ZoneOnSideB.HasValue &&
                DoesHouseholdControlZone(lotData, sides.ZoneOnSideB.Value, householdGuid);

            if (ownsA && ownsB)
                return WallBuildPermission.Full;

            // A full-lot owner retains full structural/cutout access on exterior walls of their
            // own unrented units and Common/unassigned areas (rented units have ownsA == ownsB == false,
            // so their exterior walls remain blocked).
            if (lotData.OwnsAllPrivateUnits(householdGuid) &&
                ((ownsA && !sides.ZoneOnSideB.HasValue) || (ownsB && !sides.ZoneOnSideA.HasValue)))
            {
                return WallBuildPermission.Full;
            }

            // Handle island rooms (e.g. a small room/column enclosed inside a larger owned room):
            // Paralives only lists the island's walls in the inner room's Segments, leaving the opposite side null.
            // Probe 0.35m on both sides of the wall on the same floor layer; if both sides lie inside owned rooms,
            // grant Full access so island walls can be freely edited/demolished.
            if ((ownsA && !sides.ZoneOnSideB.HasValue) || (ownsB && !sides.ZoneOnSideA.HasValue))
            {
                if (AreBothWallSidesInsideOwnedRooms(lotGuid, lotData, segment, householdGuid, player))
                    return WallBuildPermission.Full;
            }

            if (ownsA)
                return WallBuildPermission.SideAOnly;
            if (ownsB)
                return WallBuildPermission.SideBOnly;

            return WallBuildPermission.None;
        }

        private static bool AreBothWallSidesInsideOwnedRooms(
            ulong lotGuid,
            LotMultiPropertyData lotData,
            SegmentObject segment,
            ulong householdGuid,
            Player? player)
        {
            if (segment.NodeA == null || segment.NodeB == null)
                return false;

            Vector3 dir = segment.NodeB.Position - segment.NodeA.Position;
            Vector3 flatPerp = new(-dir.z, 0f, dir.x);
            if (flatPerp.sqrMagnitude <= 1e-5f)
                return false;

            Vector3 offset = flatPerp.normalized * 0.35f;
            Vector3 center = segment.GetCenter();
            int wallLayer = segment.NodeA.Layer;

            var zones = Plugin.ZoneRegistry.GetLotWallZones(lotGuid);
            ZoneWallObject? side1 = null;
            ZoneWallObject? side2 = null;

            for (int i = 0; i < zones.Count; i++)
            {
                var z = zones[i];
                if (z.Layer != wallLayer)
                    continue;

                if (side1 == null && ZoneRegistryService.IsPointInsideZoneXZ(z, center.x + offset.x, center.z + offset.z))
                    side1 = z;
                if (side2 == null && ZoneRegistryService.IsPointInsideZoneXZ(z, center.x - offset.x, center.z - offset.z))
                    side2 = z;

                if (side1 != null && side2 != null)
                    break;
            }

            return side1 != null && side2 != null &&
                DoesHouseholdControlZone(lotData, side1.InstanceID, householdGuid) &&
                DoesHouseholdControlZone(lotData, side2.InstanceID, householdGuid);
        }

        /// <summary>
        /// Checks whether structural wall edits (delete, split, height, thickness, fence, separator, move) are permitted.
        /// Requires full ownership (not tenancy) of both sides of the wall.
        /// </summary>
        public bool CanModifyWallStructure(SegmentObject? segment, Player? player, out string? denialReason)
        {
            denialReason = null;
            if (segment == null)
                return true;

            var perm = EvaluateWallAccess(segment, player);
            if (perm != WallBuildPermission.Full)
            {
                denialReason = perm == WallBuildPermission.None
                    ? GetWallNotOwnedReason(segment, player)
                    : Loc.T("build.boundary_wall_paint_only");
                return false;
            }

            if (IsWallInTenantUnit(segment, player))
            {
                denialReason = Loc.T("build.tenant_no_wall_edit");
                return false;
            }

            return true;
        }

        private bool IsWallInTenantUnit(SegmentObject segment, Player? player)
        {
            ulong lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(segment.LotPlacedOnGUID);
            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var lotData) || lotData == null)
                return false;

            if (Plugin.ZoneRegistry.TryGetWallSides(lotGuid, segment.InstanceID, out var sides) && sides != null)
            {
                if ((sides.ZoneOnSideA.HasValue && IsHouseholdTenantOfZone(lotData, sides.ZoneOnSideA.Value, householdGuid)) ||
                    (sides.ZoneOnSideB.HasValue && IsHouseholdTenantOfZone(lotData, sides.ZoneOnSideB.Value, householdGuid)))
                {
                    return true;
                }
            }
            else
            {
                Vector3 center = segment.GetCenter();
                if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(center, out ulong posLot, out var zone) &&
                    posLot == lotGuid && zone != null &&
                    IsHouseholdTenantOfZone(lotData, zone.InstanceID, householdGuid))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Returns true if the wall belongs to a unit owned by the active household that is currently rented to a tenant.
        /// </summary>
        public bool IsWallInLandlordRentedUnit(SegmentObject? segment, Player? player)
        {
            if (segment == null)
                return false;

            ulong lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(segment.LotPlacedOnGUID);
            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var lotData) || lotData == null)
                return false;

            if (Plugin.ZoneRegistry.TryGetWallSides(lotGuid, segment.InstanceID, out var sides) && sides != null)
            {
                if ((sides.ZoneOnSideA.HasValue && IsHouseholdLandlordOfZone(lotData, sides.ZoneOnSideA.Value, householdGuid)) ||
                    (sides.ZoneOnSideB.HasValue && IsHouseholdLandlordOfZone(lotData, sides.ZoneOnSideB.Value, householdGuid)))
                {
                    return true;
                }
            }
            else
            {
                Vector3 center = segment.GetCenter();
                if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(center, out ulong posLot, out var zone, lotGuid) &&
                    posLot == lotGuid && zone != null &&
                    IsHouseholdLandlordOfZone(lotData, zone.InstanceID, householdGuid))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Returns the appropriate localized denial reason when EvaluateWallAccess returns None.
        /// Distinguishes a landlord's currently rented unit from a wall owned by someone else.
        /// </summary>
        public string GetWallNotOwnedReason(SegmentObject? segment, Player? player)
        {
            return Loc.T(IsWallInLandlordRentedUnit(segment, player)
                ? "build.landlord_rented_unit"
                : "build.not_own_wall");
        }

        /// <summary>
        /// Checks whether painting/wallpapering a specific side (Side A or Side B) of a wall segment is permitted.
        /// </summary>
        public bool CanPaintWallSide(SegmentObject? segment, bool sideA, Player? player, out string? denialReason)
        {
            denialReason = null;
            if (segment == null)
                return true;

            var perm = EvaluateWallAccess(segment, player);
            if (perm == WallBuildPermission.Full)
                return true;

            if (sideA && perm == WallBuildPermission.SideAOnly)
                return true;

            if (!sideA && perm == WallBuildPermission.SideBOnly)
                return true;

            denialReason = perm == WallBuildPermission.None
                ? GetWallNotOwnedReason(segment, player)
                : Loc.T("build.paint_own_side_only");
            return false;
        }

        /// <summary>
        /// Checks whether painting a room floor/ceiling swatch is permitted (allowed for owners; blocked for tenants).
        /// </summary>
        public bool CanPaintFloor(ZoneWallPlatformObject? platform, Player? player, out string? denialReason)
        {
            denialReason = null;
            if (platform?.WallZone == null)
                return true;

            ulong lotGuid = platform.WallZone.LotPlacedOnGUID;
            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var lotData) || lotData == null)
                return true;

            if (DoesHouseholdOwnZoneStructurally(lotData, platform.WallZone.InstanceID, householdGuid))
                return true;

            if (IsHouseholdTenantOfZone(lotData, platform.WallZone.InstanceID, householdGuid))
            {
                denialReason = Loc.T("build.tenant_no_floor_replace");
                return false;
            }

            if (IsHouseholdLandlordOfZone(lotData, platform.WallZone.InstanceID, householdGuid))
            {
                denialReason = Loc.T("build.landlord_rented_unit");
                return false;
            }

            denialReason = Loc.T("build.floor_other_unit");
            return false;
        }

        /// <summary>
        /// Checks whether structural floor platform edits (delete, duplicate, raise, lower, move) are permitted.
        /// Allowed for owners; blocked for tenants.
        /// </summary>
        public bool CanModifyFloorStructure(ZoneWallPlatformObject? platform, Player? player, out string? denialReason)
        {
            denialReason = null;
            if (platform?.WallZone == null)
                return true;

            ulong lotGuid = platform.WallZone.LotPlacedOnGUID;
            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var lotData) || lotData == null)
                return true;

            if (DoesHouseholdOwnZoneStructurally(lotData, platform.WallZone.InstanceID, householdGuid))
                return true;

            if (IsHouseholdTenantOfZone(lotData, platform.WallZone.InstanceID, householdGuid))
            {
                denialReason = Loc.T("build.tenant_no_floor_structure");
                return false;
            }

            if (IsHouseholdLandlordOfZone(lotData, platform.WallZone.InstanceID, householdGuid))
            {
                denialReason = Loc.T("build.landlord_rented_unit");
                return false;
            }

            denialReason = Loc.T("build.floor_other_unit");
            return false;
        }

        /// <summary>
        /// Legacy alias for painting floor swatches.
        /// </summary>
        public bool CanModifyFloor(ZoneWallPlatformObject? platform, Player? player, out string? denialReason)
        {
            return CanPaintFloor(platform, player, out denialReason);
        }

        /// <summary>
        /// Checks whether creating a new item from the catalogue is permitted on the player's current lot.
        /// Allowed as long as the player controls at least one unit on the lot (actual room/wall placement
        /// is validated by CanPlaceItem during movement and placement).
        /// </summary>
        public bool CanStartItemFromCatalogue(Player? player, out string? denialReason)
        {
            denialReason = null;
            if (player == null)
                return true;

            ulong lotGuid = player.CameraLookingAtLotGUID;
            if (lotGuid == 0)
                lotGuid = Plugin.ZoneRegistry.TryDetectActiveLotGuid();

            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var lotData) || lotData == null)
                return true;

            if (Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(lotGuid, householdGuid) ||
                lotData.OwnsAllPrivateUnits(householdGuid))
                return true;

            for (int i = 0; i < lotData.Units.Count; i++)
            {
                if (lotData.Units[i].IsLandlord(householdGuid))
                {
                    denialReason = Loc.T("build.landlord_rented_unit");
                    return false;
                }
            }

            denialReason = Loc.T("build.no_owned_unit_on_lot");
            return false;
        }

        /// <summary>
        /// Returns true if the item cuts a pass-through opening (door, window, archway) through a wall.
        /// </summary>
        public static bool IsWallCutoutItem(ItemObjectRoot? item)
        {
            return item != null && item.Hole != null && item.Hole.WallHole;
        }

        private int _canPlaceCacheFrame = -1;
        private int _canPlaceCacheItemId;
        private int _canPlaceCachePlayerIndex;
        private Vector3 _canPlaceCachePos;
        private int _canPlaceCacheWallId;
        private int _canPlaceCacheWallSide;
        private int _canPlaceCacheFloorZoneId;
        private bool _canPlaceCacheAllowed;
        private string? _canPlaceCacheReason;

        /// <summary>
        /// Checks whether an item can be placed at its current position/wall/floor by the active player.
        /// Results are cached per frame for identical item/placement coordinates to avoid redundant checks
        /// across multiple Build Mode hooks firing in the same frame.
        /// </summary>
        public bool CanPlaceItem(ItemObjectRoot? item, Player? player, out string? denialReason)
        {
            if (item == null)
            {
                denialReason = null;
                return true;
            }

            int frame = Time.frameCount;
            int itemId = item.InstanceID;
            int playerIdx = player != null ? player.PlayerIndex : -1;
            Vector3 pos = item.transform.position;
            int wallId = item.WallSectionPlacedOn?.Wall != null ? item.WallSectionPlacedOn.Wall.InstanceID : 0;
            int wallSide = (int)item.WallSideOn;
            int floorZoneId = item.FloorPlacedOn?.WallZone != null ? item.FloorPlacedOn.WallZone.InstanceID : 0;

            if (frame == _canPlaceCacheFrame &&
                itemId == _canPlaceCacheItemId &&
                playerIdx == _canPlaceCachePlayerIndex &&
                wallId == _canPlaceCacheWallId &&
                wallSide == _canPlaceCacheWallSide &&
                floorZoneId == _canPlaceCacheFloorZoneId &&
                pos == _canPlaceCachePos)
            {
                denialReason = _canPlaceCacheReason;
                return _canPlaceCacheAllowed;
            }

            bool allowed = EvaluateItemPermission(item, player, isDeletion: false, out denialReason);
            _canPlaceCacheFrame = frame;
            _canPlaceCacheItemId = itemId;
            _canPlaceCachePlayerIndex = playerIdx;
            _canPlaceCachePos = pos;
            _canPlaceCacheWallId = wallId;
            _canPlaceCacheWallSide = wallSide;
            _canPlaceCacheFloorZoneId = floorZoneId;
            _canPlaceCacheAllowed = allowed;
            _canPlaceCacheReason = denialReason;
            return allowed;
        }

        /// <summary>
        /// Checks whether an existing item can be picked up, moved, or deleted by the active player.
        /// </summary>
        public bool CanModifyOrDeleteItem(ItemObjectRoot? item, Player? player, out string? denialReason)
        {
            return EvaluateItemPermission(item, player, isDeletion: true, out denialReason);
        }

        /// <summary>
        /// Checks whether a world position is inside a zone structurally owned by the active household
        /// (used for starting new interior wall segments).
        /// </summary>
        public bool CanBuildAtWorldPosition(
            Vector3 worldPos,
            Player? player,
            out string? denialReason,
            int? explicitFloorLayer = null,
            ulong explicitLotGuid = 0)
        {
            denialReason = null;
            if (SandboxBuildAnywhere || (player != null && player.IsEditingTown))
                return true;

            ulong lotGuid = explicitLotGuid != 0
                ? Plugin.ZoneRegistry.ResolveCanonicalLotGuid(explicitLotGuid)
                : 0;
            if (lotGuid == 0 && LotManager.Instance != null)
                lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(LotManager.Instance.GetLotFromPosition(worldPos));
            if (lotGuid == 0 && player != null)
                lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(player.CameraLookingAtLotGUID);

            if (lotGuid == 0)
                return true;

            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var lotData) || lotData == null)
                return true;

            ZoneWallObject? matchedZone = null;
            if (explicitFloorLayer.HasValue)
            {
                // NodeObject.Position uses lot-relative Y (which differs from world Y on proxy/elevated lots),
                // so match 2D XZ polygons on the explicit floor layer instead of world-Y raycasting.
                int targetLayer = explicitFloorLayer.Value;
                var zones = Plugin.ZoneRegistry.GetLotWallZones(lotGuid);
                float bestArea = float.MaxValue;
                for (int i = 0; i < zones.Count; i++)
                {
                    var zObj = zones[i];
                    if (zObj == null || zObj.Layer != targetLayer)
                        continue;

                    if (!ZoneRegistryService.IsPointInsideZoneXZ(zObj, worldPos.x, worldPos.z))
                        continue;

                    float area = zObj.SurfaceArea > 0f ? zObj.SurfaceArea : float.MaxValue;
                    if (area < bestArea)
                    {
                        bestArea = area;
                        matchedZone = zObj;
                    }
                }
            }
            else if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(worldPos, out ulong foundLot, out var zone, lotGuid) &&
                     foundLot == lotGuid)
            {
                matchedZone = zone;
            }

            if (matchedZone != null)
            {
                if (DoesHouseholdOwnZoneStructurally(lotData, matchedZone.InstanceID, householdGuid))
                    return true;

                if (IsHouseholdTenantOfZone(lotData, matchedZone.InstanceID, householdGuid))
                {
                    denialReason = Loc.T("build.tenant_no_new_walls");
                    return false;
                }

                if (IsHouseholdLandlordOfZone(lotData, matchedZone.InstanceID, householdGuid))
                {
                    denialReason = Loc.T("build.landlord_rented_unit");
                    return false;
                }
            }

            denialReason = Loc.T("build.new_walls_owned_only");
            return false;
        }

        /// <summary>
        /// Checks whether a new wall segment can start from an existing corner/wall node
        /// (e.g. a boundary corner shared with a common area, exterior, or neighboring unit).
        /// Allowed if the node touches or lies inside any room structurally owned by the active household;
        /// CanCompleteWallPlacement will still verify that the resulting wall stays inside the owned unit.
        /// </summary>
        public bool CanStartWallAtNode(NodeObject? node, Player? player, out string? denialReason)
        {
            denialReason = null;
            if (node == null || SandboxBuildAnywhere || (player != null && player.IsEditingTown))
                return true;

            Vector3 pos = node.Position;
            ulong rawLot = node.LotPlacedOnGUID;
            if (rawLot == 0 && LotManager.Instance != null)
                rawLot = LotManager.Instance.GetLotFromPosition(pos);
            if (rawLot == 0 && player != null)
                rawLot = player.CameraLookingAtLotGUID;

            ulong lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(rawLot);
            if (lotGuid == 0)
                return true;

            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var lotData) || lotData == null)
                return true;

            int targetLayer = node.Layer;
            var zones = Plugin.ZoneRegistry.GetLotWallZones(lotGuid);

            bool touchedTenantZone = false;
            bool touchedLandlordZone = false;

            // 1. Check if this node is a boundary vertex of any room on the same floor layer.
            for (int i = 0; i < zones.Count; i++)
            {
                var zObj = zones[i];
                if (zObj == null || zObj.Layer != targetLayer || zObj.Segments == null)
                    continue;

                bool touchesNode = false;
                for (int s = 0; s < zObj.Segments.Count; s++)
                {
                    var zs = zObj.Segments[s];
                    if (zs == null)
                        continue;

                    if (zs.FirstNode == node ||
                        (zs.Segment != null && (zs.Segment.NodeA == node || zs.Segment.NodeB == node)))
                    {
                        touchesNode = true;
                        break;
                    }

                    if (zs.FirstNode != null)
                    {
                        float dx = zs.FirstNode.Position.x - pos.x;
                        float dz = zs.FirstNode.Position.z - pos.z;
                        if (dx * dx + dz * dz <= 0.0025f)
                        {
                            touchesNode = true;
                            break;
                        }
                    }
                }

                if (!touchesNode)
                    continue;

                if (DoesHouseholdOwnZoneStructurally(lotData, zObj.InstanceID, householdGuid))
                    return true;

                if (IsHouseholdTenantOfZone(lotData, zObj.InstanceID, householdGuid))
                    touchedTenantZone = true;
                else if (IsHouseholdLandlordOfZone(lotData, zObj.InstanceID, householdGuid))
                    touchedLandlordZone = true;
            }

            // 2. Fallback for standalone interior partition nodes or island-room corners
            //    (where the surrounding owned room does not list the island's vertices in its outer perimeter):
            //    probe the node position and 4 tiny diagonal offsets (5cm) and resolve the smallest containing zone.
            const float probeOffset = 0.05f;
            ReadOnlySpan<float> offsetsX = stackalloc float[] { 0f, probeOffset, -probeOffset, probeOffset, -probeOffset };
            ReadOnlySpan<float> offsetsZ = stackalloc float[] { 0f, probeOffset, probeOffset, -probeOffset, -probeOffset };

            for (int p = 0; p < offsetsX.Length; p++)
            {
                float px = pos.x + offsetsX[p];
                float pz = pos.z + offsetsZ[p];

                ZoneWallObject? matchedZone = null;
                float bestArea = float.MaxValue;
                for (int i = 0; i < zones.Count; i++)
                {
                    var zObj = zones[i];
                    if (zObj == null || zObj.Layer != targetLayer)
                        continue;

                    if (!ZoneRegistryService.IsPointInsideZoneXZ(zObj, px, pz))
                        continue;

                    float area = zObj.SurfaceArea > 0f ? zObj.SurfaceArea : float.MaxValue;
                    if (area < bestArea)
                    {
                        bestArea = area;
                        matchedZone = zObj;
                    }
                }

                if (matchedZone == null)
                    continue;

                if (DoesHouseholdOwnZoneStructurally(lotData, matchedZone.InstanceID, householdGuid))
                    return true;

                if (IsHouseholdTenantOfZone(lotData, matchedZone.InstanceID, householdGuid))
                    touchedTenantZone = true;
                else if (IsHouseholdLandlordOfZone(lotData, matchedZone.InstanceID, householdGuid))
                    touchedLandlordZone = true;
            }

            if (touchedTenantZone)
                denialReason = Loc.T("build.tenant_no_new_walls");
            else if (touchedLandlordZone)
                denialReason = Loc.T("build.landlord_rented_unit");
            else
                denialReason = Loc.T("build.new_walls_owned_only");

            return false;
        }

        /// <summary>
        /// Validates the second click when completing a new wall segment (EndCreateSegment.CompletePlaceSegment).
        /// Uses 2D XZ polygon matching on the active floor layer rather than world Y raycasting because
        /// SegmentInPlacement.GetCenter() uses lot-relative Node Y (which differs from world Y on proxy/elevated lots)
        /// and its own preview collider is already active in the scene.
        /// </summary>
        public bool CanCompleteWallPlacement(SegmentObject? segment, Player? player, out string? denialReason)
        {
            denialReason = null;
            if (segment == null || SandboxBuildAnywhere || (player != null && player.IsEditingTown))
                return true;

            Vector3 center = segment.GetCenter();

            ulong rawLot = segment.LotPlacedOnGUID;
            if (rawLot == 0 && segment.NodeA != null)
                rawLot = segment.NodeA.LotPlacedOnGUID;
            if (rawLot == 0 && segment.NodeB != null)
                rawLot = segment.NodeB.LotPlacedOnGUID;
            if (rawLot == 0 && LotManager.Instance != null)
                rawLot = LotManager.Instance.GetLotFromPosition(center);
            if (rawLot == 0 && player != null)
                rawLot = player.CameraLookingAtLotGUID;

            ulong lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(rawLot);
            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var lotData) || lotData == null)
                return true;

            int targetLayer = player != null
                ? player.CurrentHoveredFloorLayer
                : (segment.NodeA != null ? segment.NodeA.Layer : 0);

            var zones = Plugin.ZoneRegistry.GetLotWallZones(lotGuid);

            // Compute a small perpendicular offset (12cm) on both sides of the new wall midpoint so
            // interior partitions work reliably while tracing over a single-sided boundary wall is still caught.
            Vector3 perp = Vector3.zero;
            if (segment.NodeA != null && segment.NodeB != null)
            {
                Vector3 dir = segment.NodeB.Position - segment.NodeA.Position;
                Vector3 flatPerp = new(-dir.z, 0f, dir.x);
                if (flatPerp.sqrMagnitude > 1e-5f)
                    perp = flatPerp.normalized * 0.12f;
            }

            ZoneWallObject? FindZoneOnFloor(float x, float z)
            {
                for (int i = 0; i < zones.Count; i++)
                {
                    var zObj = zones[i];
                    if (zObj.Layer == targetLayer && ZoneRegistryService.IsPointInsideZoneXZ(zObj, x, z))
                        return zObj;
                }
                return null;
            }

            // Ensure both ends of the new wall stay inside structurally owned rooms (prevents
            // starting a wall inside your apartment and dragging it across a boundary wall into
            // a neighbor's unit or common area).
            if (segment.NodeA != null && segment.NodeB != null)
            {
                Vector3 pA = segment.NodeA.Position;
                Vector3 pB = segment.NodeB.Position;
                for (int s = 0; s < 2; s++)
                {
                    float t = s == 0 ? 0.15f : 0.85f;
                    float sx = Mathf.Lerp(pA.x, pB.x, t);
                    float sz = Mathf.Lerp(pA.z, pB.z, t);
                    var endZone = FindZoneOnFloor(sx, sz);
                    if (endZone == null || !DoesHouseholdOwnZoneStructurally(lotData, endZone.InstanceID, householdGuid))
                    {
                        if (endZone != null && IsHouseholdTenantOfZone(lotData, endZone.InstanceID, householdGuid))
                            denialReason = Loc.T("build.tenant_no_new_walls");
                        else if (endZone != null && IsHouseholdLandlordOfZone(lotData, endZone.InstanceID, householdGuid))
                            denialReason = Loc.T("build.landlord_rented_unit");
                        else
                            denialReason = Loc.T("build.new_walls_owned_only");
                        return false;
                    }
                }
            }

            if (perp != Vector3.zero)
            {
                var zSide1 = FindZoneOnFloor(center.x + perp.x, center.z + perp.z);
                var zSide2 = FindZoneOnFloor(center.x - perp.x, center.z - perp.z);

                if (zSide1 != null && zSide2 != null)
                {
                    bool own1 = DoesHouseholdOwnZoneStructurally(lotData, zSide1.InstanceID, householdGuid);
                    bool own2 = DoesHouseholdOwnZoneStructurally(lotData, zSide2.InstanceID, householdGuid);
                    if (own1 && own2)
                        return true;

                    if (IsHouseholdTenantOfZone(lotData, zSide1.InstanceID, householdGuid) ||
                        IsHouseholdTenantOfZone(lotData, zSide2.InstanceID, householdGuid))
                    {
                        denialReason = Loc.T("build.tenant_no_new_walls");
                        return false;
                    }

                    if (IsHouseholdLandlordOfZone(lotData, zSide1.InstanceID, householdGuid) ||
                        IsHouseholdLandlordOfZone(lotData, zSide2.InstanceID, householdGuid))
                    {
                        denialReason = Loc.T("build.landlord_rented_unit");
                        return false;
                    }
                }
            }

            var centerZone = FindZoneOnFloor(center.x, center.z);
            if (centerZone != null)
            {
                if (DoesHouseholdOwnZoneStructurally(lotData, centerZone.InstanceID, householdGuid))
                    return true;

                if (IsHouseholdTenantOfZone(lotData, centerZone.InstanceID, householdGuid))
                {
                    denialReason = Loc.T("build.tenant_no_new_walls");
                    return false;
                }

                if (IsHouseholdLandlordOfZone(lotData, centerZone.InstanceID, householdGuid))
                {
                    denialReason = Loc.T("build.landlord_rented_unit");
                    return false;
                }
            }

            denialReason = Loc.T("build.new_walls_owned_only");
            return false;
        }

        /// <summary>
        /// Returns true if the player is currently in a Build Mode state (not Live Mode, Photo Mode, etc.).
        /// </summary>
        public static bool IsPlayerInBuildMode(Player? player = null)
        {
            player ??= ResolvePlayer(0);
            if (player == null)
                return false;

            return player.State switch
            {
                GameStates.BuildMode => true,
                GameStates.PlaceSegment => true,
                GameStates.Terrain => true,
                GameStates.Painting => true,
                GameStates.Bulldozer => true,
                GameStates.Pipette => true,
                GameStates.Molding => true,
                GameStates.ReplaceWallWithFence => true,
                _ => false
            };
        }

        /// <summary>
        /// Shows a throttled toast notification explaining why a Build Mode action was blocked.
        /// Only displays while the player is actually in Build Mode (never during Live Mode clicks).
        /// </summary>
        public void NotifyBlocked(string? reason, Player? player = null)
        {
            if (string.IsNullOrEmpty(reason))
                return;

            player ??= ResolvePlayer(0);
            if (player != null && player.State == GameStates.Pipette)
                return;

            if (!IsPlayerInBuildMode(player))
                return;

            // Never show Build Mode denial toasts while clicking on the F8 Unit Editor or its 3D room badges.
            if (UnitEditorWindow.Instance != null && UnitEditorWindow.Instance.IsPointerOverEditorOrBadge())
                return;

            float now = Time.unscaledTime;
            if (reason == _lastToastMessage && now - _lastToastTime < 0.75f)
                return;

            _lastToastTime = now;
            _lastToastMessage = reason;
            UnitEditorWindow.Instance?.ShowAccessToast(reason);
        }

        private bool EvaluateItemPermission(ItemObjectRoot? item, Player? player, bool isDeletion, out string? denialReason)
        {
            denialReason = null;
            if (item == null)
                return true;

            // 1. Item placed on or currently snapped to a wall section (doors, windows, wall decor, awnings, lights, etc.).
            // Use explicit Unity != null checks (avoid ?. on UnityEngine.Object so destroyed objects are never dereferenced).
            SegmentObject? wallSegment = null;
            if (item.WallSectionPlacedOn != null && item.WallSectionPlacedOn.Wall != null)
                wallSegment = item.WallSectionPlacedOn.Wall;
            else if (item.SegmentSnappedTo != null)
                wallSegment = item.SegmentSnappedTo;

            WallVerticalSectionPartSides wallSide = item.WallSideOn;

            // During active placement drag, WallSectionPlacedOn/WallSideOn may not be committed yet;
            // inspect LastCollidedObject and RaycastGameObject (including parent hierarchy).
            if (player?.ItemInPlacement != null && player.ItemInPlacement.Item == item)
            {
                if (player.ItemInPlacement.LastCollidedObject != null)
                {
                    TryResolveWallFromGameObject(player.ItemInPlacement.LastCollidedObject, ref wallSegment, ref wallSide);
                }

                if (wallSegment == null && player.RaycastGameObject != null)
                {
                    TryResolveWallFromGameObject(player.RaycastGameObject, ref wallSegment, ref wallSide);
                }
            }

            if (wallSegment != null)
            {
                var perm = EvaluateWallAccess(wallSegment, player);
                if (perm == WallBuildPermission.Full)
                {
                    // Even on interior walls, tenants cannot add, move, or remove pass-through doors/windows.
                    if (IsWallCutoutItem(item) && IsWallInTenantUnit(wallSegment, player))
                    {
                        denialReason = Loc.T("build.tenant_no_doors_windows");
                        return false;
                    }

                    return true;
                }

                if (perm == WallBuildPermission.None)
                {
                    denialReason = GetWallNotOwnedReason(wallSegment, player);
                    return false;
                }

                // Single-sided boundary wall: pass-through cutouts (doors/windows) cannot be placed, moved, or deleted.
                if (IsWallCutoutItem(item))
                {
                    denialReason = Loc.T(isDeletion
                        ? "build.shared_wall_remove_door"
                        : "build.shared_wall_place_door");
                    return false;
                }

                // Non-cutout wall decoration: allowed on our own side, OR on the exterior/common side of our own unit's wall
                // (e.g. awnings, shop signs, doorbells, outdoor lamps). Blocked on sides facing another private unit.
                if (CanDecorateWallSide(wallSegment, wallSide, player))
                    return true;

                // If wallSide was still unresolved (e.g. Top/0 during drag), allow if the opposite side is exterior/common.
                if (wallSide != WallVerticalSectionPartSides.SideA &&
                    wallSide != WallVerticalSectionPartSides.SideB &&
                    CanDecorateEitherExteriorSide(wallSegment, player))
                {
                    return true;
                }

                denialReason = Loc.T("build.decorations_own_walls_only");
                return false;
            }

            // 2. Item placed on another item (e.g. lamp on a table) -> check parent item.
            if (item.ItemPlacedOn != null)
            {
                return EvaluateItemPermission(item.ItemPlacedOn, player, isDeletion, out denialReason);
            }

            // 3. Item placed on a room floor/ceiling platform (or hovering over one during active placement drag).
            ZoneWallObject? floorZone = null;
            if (item.IsCeilingItem)
            {
                Plugin.ZoneRegistry.TryResolveCeilingItemZone(item, out _, out floorZone, item.LotPlacedOnGUID);
            }
            else
            {
                floorZone = item.FloorPlacedOn != null ? item.FloorPlacedOn.WallZone : null;
                if (floorZone == null &&
                    player?.ItemInPlacement != null &&
                    player.ItemInPlacement.Item == item &&
                    player.ItemInPlacement.LastCollidedObject != null)
                {
                    var platformRenderer = player.ItemInPlacement.LastCollidedObject.GetComponentInParent<ZoneWallPlatformRenderer>();
                    if (platformRenderer?.WallZonePlatform != null)
                    {
                        floorZone = platformRenderer.WallZonePlatform.WallZone;
                    }
                }
            }

            if (floorZone != null)
            {
                ulong floorLotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(floorZone.LotPlacedOnGUID);
                if (!ShouldEnforceBuildRestrictions(floorLotGuid, player, out ulong hhGuid, out var lotData) || lotData == null)
                    return true;

                if (DoesHouseholdControlZone(lotData, floorZone.InstanceID, hhGuid))
                    return true;

                // Allow placing/moving/deleting items in Common areas on the same floor as an owned unit
                // (e.g. doormats/umbrella stands on your landing, cafe tables in a common plaza).
                var floorUnit = lotData.FindUnitByZoneId(floorZone.InstanceID);
                if (floorUnit != null && floorUnit.Category == UnitCategory.Common &&
                    DoesHouseholdControlUnitOnFloor(floorLotGuid, lotData, hhGuid, floorZone.Layer))
                {
                    return true;
                }

                if (IsHouseholdLandlordOfZone(lotData, floorZone.InstanceID, hhGuid))
                {
                    denialReason = Loc.T("build.landlord_rented_unit");
                    return false;
                }

                denialReason = Loc.T("build.items_own_unit_or_common");
                return false;
            }

            // 4. Fallback via world position / LotPlacedOnGUID (terrain, balconies, outdoor overhangs, or items being dragged).
            Vector3 pos = item.CubeTransform != null
                ? item.CubeTransform.LocalPosition
                : (item.transform != null ? item.transform.position : Vector3.zero);
            ulong lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(item.LotPlacedOnGUID);
            if (lotGuid == 0 && LotManager.Instance != null)
                lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(LotManager.Instance.GetLotFromPosition(pos));

            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var fallbackLotData) || fallbackLotData == null)
                return true;

            ZoneWallObject? zone = null;
            ulong zoneLotGuid = 0;
            bool foundSpatialZone = item.IsCeilingItem
                ? Plugin.ZoneRegistry.TryResolveCeilingItemZone(item, out zoneLotGuid, out zone, lotGuid)
                : Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(pos, out zoneLotGuid, out zone, lotGuid);

            if (foundSpatialZone && zoneLotGuid == lotGuid && zone != null)
            {
                if (DoesHouseholdControlZone(fallbackLotData, zone.InstanceID, householdGuid))
                    return true;

                var zoneUnit = fallbackLotData.FindUnitByZoneId(zone.InstanceID);
                if (zoneUnit != null && zoneUnit.Category == UnitCategory.Common &&
                    DoesHouseholdControlUnitOnFloor(lotGuid, fallbackLotData, householdGuid, zone.Layer))
                {
                    return true;
                }

                if (IsHouseholdLandlordOfZone(fallbackLotData, zone.InstanceID, householdGuid))
                {
                    denialReason = Loc.T("build.landlord_rented_unit");
                    return false;
                }
            }
            else
            {
                // Non-cutout exterior wall item (e.g. awning, outdoor lamp, sign) hanging on the outside face of an owned unit's wall:
                // probe 0.45m behind the wall surface normal to see if the room behind this facade belongs to the household.
                if (!IsWallCutoutItem(item) &&
                    player?.ItemInPlacement != null &&
                    player.ItemInPlacement.Item == item)
                {
                    Vector3 normal = player.ItemInPlacement.LastCollidedNormal;
                    if (Mathf.Abs(normal.y) < 0.35f && normal.sqrMagnitude > 0.25f)
                    {
                        Vector3 behindPos = pos - normal.normalized * 0.45f;
                        if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(behindPos, out ulong behindLot, out var behindZone) &&
                            behindLot == lotGuid && behindZone != null &&
                            DoesHouseholdControlZone(fallbackLotData, behindZone.InstanceID, householdGuid))
                        {
                            return true;
                        }
                    }
                }

                // Unenclosed outdoor lot space (ground floor yard/sidewalk): allowed for a full-lot owner
                // or if the household controls a unit on ground floor (layer 0).
                if (fallbackLotData.OwnsAllPrivateUnits(householdGuid) ||
                    DoesHouseholdControlUnitOnFloor(lotGuid, fallbackLotData, householdGuid, 0))
                    return true;
            }

            denialReason = Loc.T("build.items_own_unit_or_common");
            return false;
        }

        private static void TryResolveWallFromGameObject(
            GameObject? go,
            ref SegmentObject? wallSegment,
            ref WallVerticalSectionPartSides wallSide)
        {
            if (go == null)
                return;

            var wallRenderer = go.GetComponentInParent<SegmentWallSectionRenderer>();
            if (wallRenderer != null && wallRenderer.WallSection != null && wallRenderer.WallSection.Wall != null)
            {
                if (wallSegment == null)
                    wallSegment = wallRenderer.WallSection.Wall;
                if (wallSide != WallVerticalSectionPartSides.SideA &&
                    wallSide != WallVerticalSectionPartSides.SideB)
                {
                    wallSide = wallRenderer.WallSide;
                }
                return;
            }

            var wallSection = go.GetComponentInParent<SegmentWallSectionObject>();
            if (wallSection != null && wallSection.Wall != null)
            {
                if (wallSegment == null)
                    wallSegment = wallSection.Wall;
                return;
            }

            var segment = go.GetComponentInParent<SegmentObject>();
            if (segment != null && wallSegment == null)
            {
                wallSegment = segment;
            }
        }

        private bool CanDecorateEitherExteriorSide(SegmentObject wallSegment, Player? player)
        {
            ulong lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(wallSegment.LotPlacedOnGUID);
            if (!ShouldEnforceBuildRestrictions(lotGuid, player, out ulong householdGuid, out var lotData) || lotData == null)
                return true;

            if (!Plugin.ZoneRegistry.TryGetWallSides(lotGuid, wallSegment.InstanceID, out var sides) || sides == null)
                return false;

            bool ownsA = sides.ZoneOnSideA.HasValue &&
                DoesHouseholdControlZone(lotData, sides.ZoneOnSideA.Value, householdGuid);
            bool ownsB = sides.ZoneOnSideB.HasValue &&
                DoesHouseholdControlZone(lotData, sides.ZoneOnSideB.Value, householdGuid);

            return (ownsA && IsExteriorOrCommonSide(lotData, sides.ZoneOnSideB)) ||
                   (ownsB && IsExteriorOrCommonSide(lotData, sides.ZoneOnSideA));
        }
    }
}
