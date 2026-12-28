using System.Reflection;
using HarmonyLib;
using ParaEstate.Services;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace ParaEstate.Patches
{
    /// <summary>
    /// Harmony patch handlers enforcing Phase 3 Build Mode constraints on multi-property lots:
    /// - Structural wall edits (delete, split, height, thickness, fence, separator, move) require owning both sides.
    /// - Wall painting/swatches are allowed on the owned side (Side A vs Side B) of boundary walls.
    /// - Pass-through wall cutouts (doors/windows) are blocked on single-sided boundary walls;
    ///   wall decorations are allowed on the owned side only.
    /// - Floor edits and furniture placement/deletion are confined to rooms controlled by the active household.
    /// - Deleting a dividing wall between two units owned by the same household queues an automatic merge.
    /// </summary>
    internal static class BuildModePatches
    {
        private static readonly System.Action<UpdateHover, GameObject?, Player>? UnHoverEverythingElseDelegate =
            CreateOpenDelegate<System.Action<UpdateHover, GameObject?, Player>>(
                typeof(UpdateHover), "UnHoverEverythingElse", new[] { typeof(GameObject), typeof(Player) });

        private static readonly System.Action<UpdateSelect, GameObject?, Player>? UnselectEverythingElseDelegate =
            CreateOpenDelegate<System.Action<UpdateSelect, GameObject?, Player>>(
                typeof(UpdateSelect), "UnselectEverythingElse", new[] { typeof(GameObject), typeof(Player) });

        private static TDelegate? CreateOpenDelegate<TDelegate>(System.Type targetType, string methodName, System.Type[] parameterTypes)
            where TDelegate : System.Delegate
        {
            try
            {
                var method = AccessTools.Method(targetType, methodName, parameterTypes);
                if (method != null)
                    return (TDelegate)System.Delegate.CreateDelegate(typeof(TDelegate), method);
            }
            catch (System.Exception ex)
            {
                Plugin.LogVerbose($"BuildModePatches.CreateOpenDelegate({targetType.Name}.{methodName})", ex);
            }
            return null;
        }

        private static bool _wasRoomSelectToolActiveHover;
        private static bool _wasRoomSelectToolActiveSelect;
        private static int _lastPlacementItemInstanceId;
        private static int _lastPlacementStartFrame = -1;
        private static int _lastPipetteFrame = -10;

        private static bool IsPipetteActive(Player? player)
        {
            if (player != null && player.State == GameStates.Pipette)
            {
                _lastPipetteFrame = Time.frameCount;
                return true;
            }

            // Grace window for the exact frame(s) where UpdatePipetteMode samples an object/surface
            // and immediately transitions player.State to BuildMode/Painting on the same click.
            return Time.frameCount <= _lastPipetteFrame + 2;
        }

        private static bool IsRoomSelectToolActive()
        {
            return UI.BuildPropertyDividerUI.Instance != null &&
                   UI.BuildPropertyDividerUI.Instance.IsRoomSelectToolActive;
        }

        private static bool IsPointerOverAnyUI()
        {
            if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
                return true;

            if (UI.UnitEditorWindow.Instance != null && UI.UnitEditorWindow.Instance.IsPointerOverEditorOrBadge())
                return true;

            return false;
        }

        private static bool WasLeftClickPressedThisFrame()
        {
            return Mouse.current != null &&
                   Mouse.current.leftButton.wasPressedThisFrame &&
                   !IsPointerOverAnyUI();
        }

        // -------------------------------------------------------------------------
        // Structural Wall Messages
        // -------------------------------------------------------------------------

        internal static bool OnDeleteSegmentPrefix(MessageDeleteSegment message)
        {
            if (message == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            var targetSegment = message.SegmentToDelete;
            if (targetSegment == null && player != null)
            {
                if (player.SegmentSelected != null)
                    targetSegment = player.SegmentSelected;
                else if (player.SegmentBulldozed != null)
                    targetSegment = player.SegmentBulldozed;
                else if (player.SegmentHovered != null)
                    targetSegment = player.SegmentHovered;
            }

            if (targetSegment == null)
                return true;

            if (!Plugin.BuildPermissions.CanModifyWallStructure(targetSegment, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                Plugin.Log.LogInfo($"[BuildMode] Blocked MessageDeleteSegment on segment #{targetSegment.InstanceID}");
                return false;
            }

            Plugin.ZoneRegistry.NotifyWallAboutToBeDeleted(targetSegment);
            return true;
        }

        internal static bool OnChangeSegmentHeightPrefix(MessageChangeSegmentHeight message)
        {
            if (message?.SegmentToChange == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            ulong lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(message.SegmentToChange.LotPlacedOnGUID);

            // ChangeSegmentHeightEvent invokes WallHeightManager.SetWallHeight for the entire
            // (lot, cluster, layer) storey, altering exterior walls and neighboring units.
            if (Plugin.BuildPermissions.ShouldEnforceBuildRestrictions(lotGuid, player, out _, out _))
            {
                Plugin.BuildPermissions.NotifyBlocked(Loc.T("build.floor_wall_height_locked"));
                Plugin.Log.LogInfo($"[BuildMode] Blocked floor-wide MessageChangeSegmentHeight on lot {lotGuid}, segment #{message.SegmentToChange.InstanceID}");
                return false;
            }

            if (!Plugin.BuildPermissions.CanModifyWallStructure(message.SegmentToChange, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                Plugin.Log.LogInfo($"[BuildMode] Blocked MessageChangeSegmentHeight on segment #{message.SegmentToChange.InstanceID}");
                return false;
            }

            return true;
        }

        internal static bool OnChangeSegmentThicknessPrefix(MessageChangeSegmentThickness message)
        {
            if (message?.SegmentToChange == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            if (!Plugin.BuildPermissions.CanModifyWallStructure(message.SegmentToChange, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                Plugin.Log.LogInfo($"[BuildMode] Blocked MessageChangeSegmentThickness on segment #{message.SegmentToChange.InstanceID}");
                return false;
            }

            return true;
        }

        internal static bool OnToggleWallSectionFencePrefix(MessageToggleWallSectionFence message)
        {
            if (message?.WallToToggle == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            if (!Plugin.BuildPermissions.CanModifyWallStructure(message.WallToToggle, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                Plugin.Log.LogInfo($"[BuildMode] Blocked MessageToggleWallSectionFence on segment #{message.WallToToggle.InstanceID}");
                return false;
            }

            return true;
        }

        internal static bool OnTurnSegmentIntoSeparatorPrefix(MessageTurnSegmentIntoSeparator message)
        {
            if (message?.Segment == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            if (!Plugin.BuildPermissions.CanModifyWallStructure(message.Segment, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                Plugin.Log.LogInfo($"[BuildMode] Blocked MessageTurnSegmentIntoSeparator on segment #{message.Segment.InstanceID}");
                return false;
            }

            return true;
        }

        internal static bool OnStartMoveSegmentPrefix(Player player)
        {
            if (IsRoomSelectToolActive())
                return false;

            if (player == null || IsPipetteActive(player))
                return true;

            var segment = player.SegmentHovered != null ? player.SegmentHovered : player.SegmentSelected;
            if (segment == null)
                return true;

            if (!Plugin.BuildPermissions.CanModifyWallStructure(segment, player, out string? reason))
            {
                // Do not pop a move-blocked toast when the player is simply painting or clicking
                // their own boundary wall to select/swatch it; still return false so the wall cannot be dragged.
                if (WasLeftClickPressedThisFrame() &&
                    Plugin.BuildPermissions.EvaluateWallAccess(segment, player) == WallBuildPermission.None)
                {
                    Plugin.BuildPermissions.NotifyBlocked(reason);
                }

                return false;
            }

            return true;
        }

        internal static bool OnStartRaiseSegmentPrefix(Player player)
        {
            if (player == null || IsPipetteActive(player) || player.SegmentSelected == null)
                return true;

            if (!Plugin.BuildPermissions.CanModifyWallStructure(player.SegmentSelected, player, out _))
                return false;

            return true;
        }

        internal static bool OnSelectSegmentPrefix(Player player, SegmentWallSectionObject selectedWallSection, ref bool __result)
        {
            if (UI.BuildPropertyDividerUI.Instance != null && UI.BuildPropertyDividerUI.Instance.IsRoomSelectToolActive)
            {
                __result = false;
                return false;
            }

            var wall = selectedWallSection != null ? selectedWallSection.Wall : null;
            if (wall == null || IsPipetteActive(player))
                return true;

            if (Plugin.BuildPermissions.EvaluateWallAccess(wall, player) == WallBuildPermission.None)
            {
                Plugin.BuildPermissions.NotifyBlocked(Plugin.BuildPermissions.GetWallNotOwnedReason(wall, player));
                Plugin.Log.LogInfo($"[BuildMode] Blocked selecting unowned wall segment #{wall.InstanceID}");
                __result = false;
                return false;
            }

            return true;
        }

        internal static bool OnUpdateSelectedSegmentUIPrefix(Player player)
        {
            if (player == null || IsPipetteActive(player) || player.SegmentSelected == null)
                return true;

            if (UI.UnitEditorWindow.Instance != null && UI.UnitEditorWindow.Instance.IsPointerOverEditorOrBadge())
            {
                player.SegmentSelected = null;
                return false;
            }

            if (Plugin.BuildPermissions.EvaluateWallAccess(player.SegmentSelected, player) == WallBuildPermission.None)
            {
                Plugin.BuildPermissions.NotifyBlocked(Plugin.BuildPermissions.GetWallNotOwnedReason(player.SegmentSelected, player));
                Plugin.Log.LogInfo($"[BuildMode] Deselected unowned wall segment #{player.SegmentSelected.InstanceID}");
                player.SegmentSelected = null;
                return false;
            }

            return true;
        }

        internal static bool OnStartCreateSegmentPrefix(Player player)
        {
            if (player == null || player.State != GameStates.PlaceSegment)
                return true;

            // If snapping to an existing wall segment (e.g. starting an interior partition from your own boundary wall),
            // allow only if the player owns at least one side of that wall; EndCreateSegment will still verify the wall midpoint.
            var stickSeg = player.NodeCursor?.StickToSegment;
            if (stickSeg != null)
            {
                var perm = Plugin.BuildPermissions.EvaluateWallAccess(stickSeg, player);
                if (perm == WallBuildPermission.None)
                {
                    if (player.NodeCursor != null)
                        player.NodeCursor.PositionIllegal = true;

                    if (WasLeftClickPressedThisFrame())
                        Plugin.BuildPermissions.NotifyBlocked(Loc.T("build.new_walls_own_unit"));

                    return false;
                }

                return true;
            }

            // If snapping to an existing corner/wall node, allow if that node touches or lies inside
            // any room structurally owned by the active household; EndCreateSegment will still verify
            // that the resulting wall stays inside the owned unit.
            var stickNode = player.NodeCursor?.StickToNode;
            if (stickNode != null)
            {
                if (!Plugin.BuildPermissions.CanStartWallAtNode(stickNode, player, out string? nodeReason))
                {
                    if (player.NodeCursor != null)
                        player.NodeCursor.PositionIllegal = true;

                    if (WasLeftClickPressedThisFrame())
                        Plugin.BuildPermissions.NotifyBlocked(nodeReason);

                    return false;
                }

                return true;
            }

            // Otherwise check the 3D position under the node cursor.
            var cursorPos = player.CurrentObjectRaycastWorldPosition;
            if (cursorPos != UnityEngine.Vector3.zero &&
                !Plugin.BuildPermissions.CanBuildAtWorldPosition(cursorPos, player, out string? reason))
            {
                if (player.NodeCursor != null)
                    player.NodeCursor.PositionIllegal = true;

                if (WasLeftClickPressedThisFrame())
                    Plugin.BuildPermissions.NotifyBlocked(reason);

                return false;
            }

            return true;
        }

        internal static void OnGetNodeCursorLotPerimeterPostfix(
            ref System.ValueTuple<bool, ulong> __result)
        {
            if (!__result.Item1 || __result.Item2 == 0)
                return;

            // For town premade lots (IsUsingProxyPremadeLot), GetNodeCursorLotPerimeterOfHousehold returns
            // LotPerimeterZoneObject.LotGUID, while Player.LotLayers and WallHeightManager are keyed by
            // RealLotGUID (ProxyPremadeLotGUID). Resolve to the live AssetLot GUID so the preview wall renders
            // at the exact active floor height instead of floating one floor up.
            ulong liveAssetGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(__result.Item2);
            if (liveAssetGuid != 0 && liveAssetGuid != __result.Item2)
            {
                __result = (true, liveAssetGuid);
            }
        }

        internal static bool OnClampInsideLotsPrefix(
            UnityEngine.Vector3 cursorPosition,
            ref System.ValueTuple<bool, UnityEngine.Vector3> __result)
        {
            if (Plugin.BuildPermissions.SandboxBuildAnywhere)
            {
                __result = (false, cursorPosition);
                return false;
            }

            var hh = HouseholdManager.Instance;
            if (hh == null)
                return true;

            var perimeters = Plugin.ZoneRegistry.GetCachedLotPerimeters();
            for (int i = 0; i < perimeters.Count; i++)
            {
                var lp = perimeters[i];
                if (lp == null)
                    continue;

                bool owns = (lp.LotGUID != 0 && hh.OwnsLot(lp.LotGUID)) ||
                            (lp.RealLotGUID != 0 && hh.OwnsLot(lp.RealLotGUID));
                if (!owns)
                    continue;

                if (Services.ZoneRegistryService.IsPointInsideZoneObjectXZ(lp, cursorPosition.x, cursorPosition.z))
                {
                    __result = (false, cursorPosition);
                    return false;
                }
            }

            return true;
        }

        internal static bool OnCompletePlaceSegmentPrefix(Player player)
        {
            if (player?.SegmentInPlacement == null)
                return true;

            if (!Plugin.BuildPermissions.CanCompleteWallPlacement(player.SegmentInPlacement, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                Plugin.Log.LogInfo($"[BuildMode] Blocked wall creation at {player.SegmentInPlacement.GetCenter()}");
                return false;
            }

            return true;
        }

        // -------------------------------------------------------------------------
        // Wall & Floor Painting / Swatch Messages
        // -------------------------------------------------------------------------

        internal static bool OnChangeSegmentSwatchPrefix(MessageChangeSegmentSwatch message)
        {
            if (message == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            var segment = player?.SegmentSelected ?? player?.SegmentHovered;
            if (segment == null)
                return true;

            if (!Plugin.BuildPermissions.CanPaintWallSide(segment, message.SideA, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                Plugin.Log.LogInfo($"[BuildMode] Blocked MessageChangeSegmentSwatch (SideA={message.SideA}) on segment #{segment.InstanceID}");
                return false;
            }

            return true;
        }

        internal static bool OnChangeSegmentSwatchPreviewPrefix(MessageChangeSegmentSwatchPreview message)
        {
            if (message == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            var segment = player?.SegmentSelected ?? player?.SegmentHovered;
            if (segment == null)
                return true;

            return Plugin.BuildPermissions.CanPaintWallSide(segment, message.SideA, player, out _);
        }

        internal static bool OnChangeWallSwatchPrefix(MessageChangeWallSwatch message)
        {
            if (message?.SegmentSection?.Wall == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            var wall = message.SegmentSection.Wall;
            var hoveredSide = player?.SegmentSideHovered;

            if (hoveredSide != null && hoveredSide.WallSection == message.SegmentSection)
            {
                if (hoveredSide.WallSide == WallVerticalSectionPartSides.SideA)
                {
                    if (!Plugin.BuildPermissions.CanPaintWallSide(wall, true, player, out string? reasonA))
                    {
                        Plugin.BuildPermissions.NotifyBlocked(reasonA);
                        return false;
                    }

                    return true;
                }

                if (hoveredSide.WallSide == WallVerticalSectionPartSides.SideB)
                {
                    if (!Plugin.BuildPermissions.CanPaintWallSide(wall, false, player, out string? reasonB))
                    {
                        Plugin.BuildPermissions.NotifyBlocked(reasonB);
                        return false;
                    }

                    return true;
                }
            }

            // Room-paint or wall-top cap: allow whenever the household owns at least one side of this wall,
            // and only block when the household owns neither side.
            var perm = Plugin.BuildPermissions.EvaluateWallAccess(wall, player);
            if (perm == WallBuildPermission.None)
            {
                Plugin.BuildPermissions.NotifyBlocked(Plugin.BuildPermissions.GetWallNotOwnedReason(wall, player));
                return false;
            }

            return true;
        }

        internal static bool OnPaintWallPrefix(Player player)
        {
            if (IsPipetteActive(player))
                return true;

            var hovered = player?.SegmentSideHovered;
            var wall = hovered?.WallSection?.Wall;
            if (hovered == null || wall == null)
                return true;

            bool allowed;
            string? reason = null;

            if (hovered.WallSide == WallVerticalSectionPartSides.SideA)
            {
                allowed = Plugin.BuildPermissions.CanPaintWallSide(wall, true, player, out reason);
            }
            else if (hovered.WallSide == WallVerticalSectionPartSides.SideB)
            {
                allowed = Plugin.BuildPermissions.CanPaintWallSide(wall, false, player, out reason);
            }
            else
            {
                // Wall top edge / trim: allow if the player owns at least one side of the wall.
                allowed = Plugin.BuildPermissions.EvaluateWallAccess(wall, player) != WallBuildPermission.None;
                if (!allowed)
                    reason = Plugin.BuildPermissions.GetWallNotOwnedReason(wall, player);
            }

            if (!allowed)
            {
                if (WasLeftClickPressedThisFrame())
                {
                    Plugin.BuildPermissions.NotifyBlocked(reason);
                }

                return false;
            }

            return true;
        }

        internal static bool OnChangeFloorSwatchPrefix(MessageChangeFloorSwatch message)
        {
            if (message?.Platform == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            if (!Plugin.BuildPermissions.CanPaintFloor(message.Platform, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                return false;
            }

            return true;
        }

        internal static bool OnDeleteFloorPrefix(MessageDeleteFloor message)
        {
            if (message == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            var platform = message.Platform != null ? message.Platform : player?.PlatformSelected;
            if (platform == null)
                return true;

            if (!Plugin.BuildPermissions.CanModifyFloorStructure(platform, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                return false;
            }

            return true;
        }

        internal static bool OnDuplicateFloorPrefix(MessageDuplicateFloor message)
        {
            if (message == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            var platform = player?.PlatformSelected ?? player?.PlatformHovered;
            if (platform == null)
                return true;

            if (!Plugin.BuildPermissions.CanModifyFloorStructure(platform, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                return false;
            }

            return true;
        }

        internal static bool OnUpdateSelectedPlatformUIPrefix(Player player)
        {
            if (player == null || IsPipetteActive(player))
                return true;

            var platform = player.PlatformSelected != null ? player.PlatformSelected : player.PlatformToBeSelected;
            if (platform == null)
                return true;

            if (UI.UnitEditorWindow.Instance != null && UI.UnitEditorWindow.Instance.IsPointerOverEditorOrBadge())
            {
                player.PlatformSelected = null;
                player.PlatformToBeSelected = null;
                ResetAndRefreshPlatformMaterial(platform);
                return false;
            }

            if (!Plugin.BuildPermissions.CanModifyFloorStructure(platform, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                Plugin.Log.LogInfo($"[BuildMode] Deselected protected floor platform in zone #{platform.WallZone?.InstanceID}");
                player.PlatformSelected = null;
                player.PlatformToBeSelected = null;
                ResetAndRefreshPlatformMaterial(platform);
                return false;
            }

            return true;
        }

        internal static bool OnSelectedPlatformActionPrefix(int playerIndex)
        {
            var player = BuildPermissionService.ResolvePlayer(playerIndex);
            if (player == null || IsPipetteActive(player))
                return true;

            var platform = player.PlatformSelected != null ? player.PlatformSelected : player.PlatformHovered;
            if (platform == null)
                return true;

            if (!Plugin.BuildPermissions.CanModifyFloorStructure(platform, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                player.PlatformSelected = null;
                return false;
            }

            return true;
        }

        internal static bool OnMoveOrNewPlatformPrefix(Player player)
        {
            if (IsRoomSelectToolActive())
                return false;

            if (player == null || IsPipetteActive(player))
                return true;

            var platform = player.PlatformSelected != null ? player.PlatformSelected : player.PlatformHovered;
            if (platform == null)
                return true;

            if (!Plugin.BuildPermissions.CanModifyFloorStructure(platform, player, out string? reason))
            {
                if (WasLeftClickPressedThisFrame())
                {
                    Plugin.BuildPermissions.NotifyBlocked(reason);
                }

                return false;
            }

            return true;
        }

        internal static bool OnPaintFloorOrCeilingPrefix(Player player)
        {
            if (IsPipetteActive(player) || player?.PlatformHovered == null)
                return true;

            if (!Plugin.BuildPermissions.CanPaintFloor(player.PlatformHovered, player, out string? reason))
            {
                ResetAndRefreshPlatformMaterial(player.PlatformHovered);
                if (WasLeftClickPressedThisFrame())
                {
                    Plugin.BuildPermissions.NotifyBlocked(reason);
                }

                return false;
            }

            return true;
        }

        private static readonly System.Collections.Generic.List<ZoneWallPlatformObject> _pendingDirtyPlatforms = new();

        internal static void OnUpdateDirtyPlatformMeshesPrefix()
        {
            OwnershipAndPrivacyPatches.EnsureCurrentHouseholdOwnedLotsSynced();
            _pendingDirtyPlatforms.Clear();

            var dirtyMeshes = ZoneManager.Instance?.DirtyPlatformMeshes;
            if (dirtyMeshes == null || dirtyMeshes.Count == 0)
                return;

            for (int i = 0; i < dirtyMeshes.Count; i++)
            {
                var plat = dirtyMeshes[i];
                if (plat != null)
                    _pendingDirtyPlatforms.Add(plat);
            }
        }

        internal static void OnUpdateDirtyPlatformMeshesPostfix()
        {
            if (_pendingDirtyPlatforms.Count == 0)
                return;

            var dirtyMaterials = ZoneManager.Instance?.DirtyPlatformMaterials;
            if (dirtyMaterials != null)
            {
                for (int i = 0; i < _pendingDirtyPlatforms.Count; i++)
                {
                    var plat = _pendingDirtyPlatforms[i];
                    if (plat != null && !dirtyMaterials.Contains(plat))
                    {
                        dirtyMaterials.Add(plat);
                    }
                }
            }

            _pendingDirtyPlatforms.Clear();
        }

        private static void ResetAndRefreshPlatformMaterial(ZoneWallPlatformObject? platform)
        {
            if (platform == null)
                return;

            platform.PreviewSurfaceGUID = 0;
            platform.PreviewColors = null;

            var dirtyMaterials = ZoneManager.Instance?.DirtyPlatformMaterials;
            if (dirtyMaterials != null && !dirtyMaterials.Contains(platform))
            {
                dirtyMaterials.Add(platform);
            }
        }

        // -------------------------------------------------------------------------
        // Item Placement, Movement & Deletion
        // -------------------------------------------------------------------------

        internal static bool OnCreateItemForPlacementPrefix(MessageCreateItemForPlacement message)
        {
            if (message == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            if (IsPipetteActive(player))
                return true;

            if (!Plugin.BuildPermissions.CanStartItemFromCatalogue(player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                Plugin.Log.LogInfo($"[BuildMode] Blocked MessageCreateItemForPlacement (catalogue {message.CatalogueItemGUID})");
                return false;
            }

            return true;
        }

        internal static bool OnDeleteItemPrefix(MessageDeleteItem message)
        {
            if (message == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            var targetItem = message.ItemToDelete;
            if (targetItem == null && player != null)
            {
                if (player.ItemSelected != null)
                    targetItem = player.ItemSelected;
                else if (player.ItemHovered != null)
                    targetItem = player.ItemHovered;
                else if (player.ItemBulldozed != null)
                    targetItem = player.ItemBulldozed;
            }

            if (targetItem == null)
                return true;

            if (!Plugin.BuildPermissions.CanModifyOrDeleteItem(targetItem, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                Plugin.Log.LogInfo($"[BuildMode] Blocked MessageDeleteItem on item #{targetItem.InstanceID}");
                return false;
            }

            return true;
        }

        internal static bool OnStartMoveItemPrefix(Player player)
        {
            if (UI.BuildPropertyDividerUI.Instance != null && UI.BuildPropertyDividerUI.Instance.IsRoomSelectToolActive)
                return false;

            if (player == null || IsPipetteActive(player))
                return true;

            var target = player.ItemHovered != null ? player.ItemHovered : player.ItemSelected;
            if (target == null)
                return true;

            if (!Plugin.BuildPermissions.CanModifyOrDeleteItem(target, player, out string? reason))
            {
                if (WasLeftClickPressedThisFrame())
                {
                    Plugin.BuildPermissions.NotifyBlocked(reason);
                }

                return false;
            }

            return true;
        }

        internal static bool OnUpdateSelectedItemUIPrefix(Player player)
        {
            if (UI.BuildPropertyDividerUI.Instance != null && UI.BuildPropertyDividerUI.Instance.IsRoomSelectToolActive)
            {
                if (player != null)
                    player.ItemSelected = null;
                return false;
            }

            if (player == null || IsPipetteActive(player) || player.ItemSelected == null || player.IsMovingLot || player.ItemSelected.IsLotMovementItem)
                return true;

            if (!Plugin.BuildPermissions.CanModifyOrDeleteItem(player.ItemSelected, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                Plugin.Log.LogInfo($"[BuildMode] Deselected protected item #{player.ItemSelected.InstanceID}");
                player.ItemSelected = null;
                return false;
            }

            return true;
        }

        internal static bool OnSelectedItemActionPrefix(int playerIndex)
        {
            var player = BuildPermissionService.ResolvePlayer(playerIndex);
            if (player == null || IsPipetteActive(player) || player.ItemSelected == null || player.IsMovingLot || player.ItemSelected.IsLotMovementItem)
                return true;

            if (!Plugin.BuildPermissions.CanModifyOrDeleteItem(player.ItemSelected, player, out string? reason))
            {
                Plugin.BuildPermissions.NotifyBlocked(reason);
                player.ItemSelected = null;
                return false;
            }

            return true;
        }

        internal static bool OnTransformSelectedItemPrefix(Player player)
        {
            if (IsRoomSelectToolActive())
                return false;

            if (player == null || IsPipetteActive(player) || player.IsMovingLot)
                return true;

            var target = player.ItemSelected != null ? player.ItemSelected : player.ItemHovered;
            if (target == null || target.IsLotMovementItem)
                return true;

            if (!Plugin.BuildPermissions.CanModifyOrDeleteItem(target, player, out string? reason))
            {
                if (WasLeftClickPressedThisFrame())
                {
                    Plugin.BuildPermissions.NotifyBlocked(reason);
                }

                return false;
            }

            return true;
        }

        internal static bool OnUpdateBulldozerModePrefix(Player player)
        {
            if (player == null || player.State != GameStates.Bulldozer)
                return true;

            if (player.ItemBulldozed != null &&
                !Plugin.BuildPermissions.CanModifyOrDeleteItem(player.ItemBulldozed, player, out string? itemReason))
            {
                if (WasLeftClickPressedThisFrame())
                    Plugin.BuildPermissions.NotifyBlocked(itemReason);
                return false;
            }

            if (player.SegmentBulldozed != null &&
                !Plugin.BuildPermissions.CanModifyWallStructure(player.SegmentBulldozed, player, out string? wallReason))
            {
                if (WasLeftClickPressedThisFrame())
                    Plugin.BuildPermissions.NotifyBlocked(wallReason);
                return false;
            }

            return true;
        }

        internal static bool OnBulldozeLotPrefix(MessageBulldozeLot message)
        {
            if (message == null)
                return true;

            var player = BuildPermissionService.ResolvePlayer(message.PlayerIndex);
            ulong lotGuid = player != null && player.CameraLookingAtLotGUID != 0
                ? player.CameraLookingAtLotGUID
                : Plugin.ZoneRegistry.TryDetectActiveLotGuid();

            if (Plugin.BuildPermissions.ShouldEnforceBuildRestrictions(lotGuid, player, out _, out _))
            {
                Plugin.BuildPermissions.NotifyBlocked(Loc.T("build.no_bulldoze_partial_lot"));
                Plugin.Log.LogInfo($"[BuildMode] Blocked MessageBulldozeLot on partially owned lot {lotGuid}");
                return false;
            }

            if (Plugin.LotIntegrity.ShouldBlockBulldozeForActiveWorkplaces(lotGuid, out string? workplaceReason))
            {
                Plugin.BuildPermissions.NotifyBlocked(workplaceReason);
                Plugin.Log.LogInfo($"[LotIntegrity] Blocked MessageBulldozeLot on active workplace/rabbit-hole lot {lotGuid}");
                return false;
            }

            return true;
        }

        internal static void OnUpdateCheckIfItemsAreInLotsPrefix()
        {
            OwnershipAndPrivacyPatches.EnsureCurrentHouseholdOwnedLotsSynced();
        }

        internal static void OnUpdateCheckIfItemsAreInLotsPostfix(Player? player)
        {
            var item = player?.ItemInPlacement?.Item;
            if (item == null)
                return;

            // Enforce multi-property room/wall constraints AFTER vanilla lot-bounds check
            // (because vanilla CheckIfItemIsInLot resets IsPositionIllegal=false across the whole lot).
            if (!Plugin.BuildPermissions.CanPlaceItem(item, player, out _))
            {
                SetItemIllegalWithMaterialRefresh(item, true);
            }
        }

        internal static void OnCheckIfItemIsInLotPrefix(System.Collections.Generic.List<ulong>? ownedLots)
        {
            if (ownedLots == null || HouseholdManager.Instance == null)
                return;

            ulong currentHouseholdGuid = HouseholdManager.Instance.CurrentHouseholdGUID;
            if (currentHouseholdGuid == 0)
                return;

            var lots = Plugin.SaveService.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return;

            foreach (var kvp in lots)
            {
                ulong lotGuid = kvp.Key;
                var lotData = kvp.Value;
                if (lotData == null || !lotData.IsMultiPropertyEnabled)
                    continue;

                if (!Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(lotGuid, currentHouseholdGuid))
                    continue;

                if (!ownedLots.Contains(lotGuid))
                    ownedLots.Add(lotGuid);

                if (LotManager.Instance != null)
                {
                    ulong proxy = LotManager.Instance.GetProxyLot(lotGuid);
                    if (proxy != 0 && !ownedLots.Contains(proxy))
                        ownedLots.Add(proxy);
                }

                ulong liveAsset = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(lotGuid);
                if (liveAsset != 0 && !ownedLots.Contains(liveAsset))
                    ownedLots.Add(liveAsset);
            }
        }

        internal static void OnCheckIfItemIsInLotPostfix(ItemObjectRoot? item, Player? player)
        {
            if (item == null || HouseholdManager.Instance == null)
                return;

            // Enforce unit/floor restrictions even when vanilla CheckIfItemIsInLot marked the item valid.
            if (!Plugin.BuildPermissions.CanPlaceItem(item, player, out _))
            {
                SetItemIllegalWithMaterialRefresh(item, true);
                return;
            }

            if (!item.IsPositionIllegal)
                return;

            ulong currentHouseholdGuid = HouseholdManager.Instance.CurrentHouseholdGUID;
            if (currentHouseholdGuid == 0)
                return;

            ulong foundLotGuid;
            ZoneWallObject? zone;
            if (item.IsCeilingItem)
            {
                if (!Plugin.ZoneRegistry.TryResolveCeilingItemZone(item, out foundLotGuid, out zone, item.LotPlacedOnGUID) ||
                    foundLotGuid == 0 || zone == null)
                {
                    return;
                }
            }
            else
            {
                UnityEngine.Vector3 pos = item.CubeTransform != null
                    ? item.CubeTransform.LocalPosition
                    : (item.transform != null ? item.transform.position : UnityEngine.Vector3.zero);
                if (!Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(pos, out foundLotGuid, out zone) ||
                    foundLotGuid == 0 || zone == null)
                {
                    return;
                }
            }

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(foundLotGuid, out var lotData) ||
                !lotData.IsMultiPropertyEnabled)
            {
                return;
            }

            if (!Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(foundLotGuid, currentHouseholdGuid))
                return;

            item.LotPlacedOnGUID = foundLotGuid;
            SetItemIllegalWithMaterialRefresh(item, false);
        }

        private static void SetItemIllegalWithMaterialRefresh(ItemObjectRoot item, bool illegal)
        {
            if (item.IsPositionIllegal == illegal)
                return;

            item.IsPositionIllegal = illegal;
            if (ItemManager.Instance?.DirtyMaterials == null)
                return;

            try
            {
                var meshes = item.GetChildren<ItemMeshReference>();
                if (meshes == null)
                    return;

                for (int i = 0; i < meshes.Count; i++)
                {
                    if (meshes[i] is ItemMeshReference meshRef &&
                        !ItemManager.Instance.DirtyMaterials.Contains(meshRef))
                    {
                        ItemManager.Instance.DirtyMaterials.Add(meshRef);
                    }
                }
            }
            catch (System.Exception ex)
            {
                // Ignore if item mesh hierarchy is mid-destruction.
                Plugin.LogVerbose("BuildModePatches", ex);
            }
        }

        internal static bool OnUpdateHoverPrefix(UpdateHover __instance, Player player)
        {
            if (player != null && player.State == GameStates.Pipette)
                _lastPipetteFrame = Time.frameCount;

            OwnershipAndPrivacyPatches.EnsureCurrentHouseholdOwnedLotsSynced();

            if (!IsRoomSelectToolActive())
            {
                _wasRoomSelectToolActiveHover = false;
                return true;
            }

            if (player != null)
            {
                bool hasAnyHover =
                    !_wasRoomSelectToolActiveHover ||
                    player.ItemHovered != null ||
                    player.SegmentHovered != null ||
                    player.PlatformHovered != null ||
                    player.MoldingHovered != null ||
                    player.WidgetHovered != null ||
                    player.SegmentSideHovered != null;

                if (hasAnyHover && UnHoverEverythingElseDelegate != null && __instance != null)
                {
                    UnHoverEverythingElseDelegate(__instance, null, player);
                }
            }

            _wasRoomSelectToolActiveHover = true;
            return false;
        }

        internal static bool OnUpdateSelectPrefix(UpdateSelect __instance, Player player)
        {
            if (!IsRoomSelectToolActive())
            {
                _wasRoomSelectToolActiveSelect = false;
                return true;
            }

            if (player != null)
            {
                bool hasAnySelection =
                    !_wasRoomSelectToolActiveSelect ||
                    player.ItemSelected != null ||
                    player.SegmentSelected != null ||
                    player.PlatformSelected != null ||
                    player.PlatformToBeSelected != null;

                if (hasAnySelection)
                {
                    if (UnselectEverythingElseDelegate != null && __instance != null)
                    {
                        UnselectEverythingElseDelegate(__instance, null, player);
                    }

                    player.PlatformToBeSelected = null;

                    if (global::UI.Instance != null)
                    {
                        var uiSelected = global::UI.GetOrNull<UISelected>(player.PlayerIndex, false);
                        if (uiSelected != null && uiSelected.IsVisible)
                        {
                            uiSelected.IsVisible = false;
                        }
                    }
                }
            }

            _wasRoomSelectToolActiveSelect = true;
            return false;
        }

        internal static bool OnUpdateDrawSelectionBoxPrefix(Player player)
        {
            if (!IsRoomSelectToolActive())
                return true;

            if (player != null)
            {
                player.IsDrawingSelectionBox = false;
                player.IsStartingToDrawSelectionBox = false;
            }

            return false;
        }

        internal static void OnUpdateMoveItemPrefix()
        {
            OwnershipAndPrivacyPatches.EnsureCurrentHouseholdOwnedLotsSynced();
        }

        internal static void OnUpdateMoveItemPostfix(Player player)
        {
            var item = player?.ItemInPlacement?.Item;
            if (item == null || item.IsPositionIllegal)
                return;

            if (!Plugin.BuildPermissions.CanPlaceItem(item, player, out _))
            {
                item.IsPositionIllegal = true;
            }
        }

        internal static bool OnEndMoveItemPrefix(Player player)
        {
            var root = player?.ItemInPlacement?.Item;
            if (root == null)
            {
                _lastPlacementItemInstanceId = 0;
                return true;
            }

            if (IsPipetteActive(player) || IsPointerOverAnyUI())
                return true;

            if (_lastPlacementItemInstanceId != root.InstanceID)
            {
                _lastPlacementItemInstanceId = root.InstanceID;
                _lastPlacementStartFrame = Time.frameCount;
            }

            if (!Plugin.BuildPermissions.CanPlaceItem(root, player, out string? reason))
            {
                root.IsPositionIllegal = true;
                // Do not show the placement error on the exact frame the item was spawned (e.g. via Pipette/eyedropper).
                if (WasLeftClickPressedThisFrame() && Time.frameCount > _lastPlacementStartFrame)
                {
                    Plugin.BuildPermissions.NotifyBlocked(reason);
                    Plugin.Log.LogInfo($"[BuildMode] Blocked EndMoveItem.UpdateForPlayer on item #{root.InstanceID} (reason='{reason}')");
                }
                return false;
            }

            return true;
        }
        internal static void OnGameBarDefaultCursorClickedPrefix()
        {
            UI.BuildPropertyDividerUI.Instance?.OnExternalDefaultCursorClicked();
        }
    }
}
