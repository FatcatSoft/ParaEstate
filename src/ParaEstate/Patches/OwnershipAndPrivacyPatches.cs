using System.Collections.Generic;
using System.Linq;
using ParaEstate.UI;
using UnityEngine;
using UnityEngine.AI;

namespace ParaEstate.Patches
{
    /// <summary>
    /// Patch handlers for multi-household co-ownership and Live Mode privacy / access control.
    /// Registered individually from Plugin.ApplyAllPatchesSafely.
    /// </summary>
    internal static class OwnershipAndPrivacyPatches
    {
        private static readonly NavMeshPath SharedCheckPath = new();
        [System.ThreadStatic]
        private static AssetCharacter? _activeItemFinderCharacter;
        [System.ThreadStatic]
        private static ulong _forcedLotPerimeterOwnerGuid;
        private static int _ownershipSyncVersion = 1;
        private static int _lastSyncedOwnershipVersion = -1;
        private static ulong _lastSyncedHouseholdGuid;

        internal static void SetForcedLotPerimeterOwnerGuid(ulong householdGuid)
        {
            _forcedLotPerimeterOwnerGuid = householdGuid;
        }

        internal static void InvalidateOwnedLotsSync()
        {
            _ownershipSyncVersion++;
        }

        internal static void OnOwnsLot(HouseholdManager __instance, ulong lotGUID, ref bool __result)
        {
            if (__result || __instance == null || lotGUID == 0)
                return;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return;

            ulong currentHouseholdGuid = __instance.CurrentHouseholdGUID;
            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGUID);
            if (currentHouseholdGuid != 0 &&
                Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(canonical, currentHouseholdGuid))
            {
                __result = true;
            }
        }

        internal static void OnGetHouseholdOwnerOfLot(HouseholdManager __instance, ulong lotGUID, ref AssetHousehold? __result)
        {
            if (__instance == null || lotGUID == 0)
                return;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGUID);
            if (!lots.TryGetValue(canonical, out var lotData) ||
                !lotData.IsMultiPropertyEnabled)
            {
                return;
            }

            var currentHousehold = __instance.CurrentHousehold;
            if (currentHousehold != null &&
                Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(canonical, currentHousehold.GUID))
            {
                __result = currentHousehold;
            }
        }

        internal static void OnRefreshPlayerLots(HouseholdManager __instance)
        {
            if (__instance == null)
                return;

            ulong currentHouseholdGuid = __instance.CurrentHouseholdGUID;
            if (currentHouseholdGuid == 0)
                return;

            var lots = Plugin.SaveService.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return;

            __instance.CurrentPlayerHouseholdLotGUIDs ??= new System.Collections.Generic.List<ulong>();
            __instance.CurrentPlayerHouseholdLots ??= new System.Collections.Generic.List<AssetLot>();

            var hhData = __instance.CurrentHousehold?.Data;
            if (hhData?.OwnedLots != null)
            {
                Services.ZoneRegistryService.SanitizeHouseholdOwnedLots(hhData.OwnedLots);
            }
            Services.ZoneRegistryService.SanitizeHouseholdOwnedLots(__instance.CurrentPlayerHouseholdLotGUIDs);
            Plugin.Ownership.SyncPrimaryHomeToOwnedLotsOrder(currentHouseholdGuid);

            foreach (var kvp in lots)
            {
                ulong canonicalGuid = kvp.Key;
                var lotData = kvp.Value;
                if (lotData == null || !lotData.IsMultiPropertyEnabled)
                    continue;

                if (!Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(canonicalGuid, currentHouseholdGuid))
                    continue;

                ulong liveAssetGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalGuid);
                ulong validGuid = Services.ZoneRegistryService.IsValidAssetLotGuid(liveAssetGuid)
                    ? liveAssetGuid
                    : (Services.ZoneRegistryService.IsValidAssetLotGuid(canonicalGuid) ? canonicalGuid : 0);

                if (validGuid == 0)
                    continue;

                if (!__instance.CurrentPlayerHouseholdLotGUIDs.Contains(validGuid))
                    __instance.CurrentPlayerHouseholdLotGUIDs.Add(validGuid);

                if (hhData != null)
                {
                    hhData.OwnedLots ??= new System.Collections.Generic.List<ulong>();
                    if (!hhData.OwnedLots.Contains(validGuid))
                        hhData.OwnedLots.Add(validGuid);
                }

                var lotAsset = LotManager.Instance?.GetLotByGUID(validGuid);
                if (lotAsset != null && !__instance.CurrentPlayerHouseholdLots.Contains(lotAsset))
                {
                    __instance.CurrentPlayerHouseholdLots.Add(lotAsset);
                }
            }
        }

        internal static void OnLotPerimeterHouseholdOwnerGuid(LotPerimeterZoneObject __instance, ref ulong __result)
        {
            if (_forcedLotPerimeterOwnerGuid != 0)
            {
                __result = _forcedLotPerimeterOwnerGuid;
                return;
            }

            if (__instance == null || __result != 0 || HouseholdManager.Instance == null)
                return;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return;

            ulong currentHouseholdGuid = HouseholdManager.Instance.CurrentHouseholdGUID;
            if (currentHouseholdGuid == 0)
                return;

            ulong lotGuid = __instance.RealLotGUID != 0 ? __instance.RealLotGUID : __instance.LotGUID;
            if (lotGuid != 0 && Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(lotGuid, currentHouseholdGuid))
            {
                __result = currentHouseholdGuid;
            }
        }

        internal static void OnIsItemOwnedByPlayer(ItemObjectRoot __instance, ref bool __result)
        {
            if (__result || __instance == null || HouseholdManager.Instance == null)
                return;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return;

            ulong currentHouseholdGuid = HouseholdManager.Instance.CurrentHouseholdGUID;
            if (currentHouseholdGuid == 0)
                return;

            ulong lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(__instance.LotPlacedOnGUID);
            if (lotGuid == 0 && __instance.FloorPlacedOn?.WallZone != null)
                lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(__instance.FloorPlacedOn.WallZone.LotPlacedOnGUID);
            if (lotGuid == 0 && __instance.WallSectionPlacedOn?.Wall != null)
                lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(__instance.WallSectionPlacedOn.Wall.LotPlacedOnGUID);

            if (lotGuid != 0 && Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(lotGuid, currentHouseholdGuid))
            {
                __result = true;
            }
        }

        /// <summary>
        /// Ensures CurrentHousehold.Data.OwnedLots always includes every multi-property lot
        /// where the active household owns or rents at least one unit (so vanilla Build Mode
        /// recognizes doors, walls, hover/selection, and item placement on secondary/mixed-use lots).
        /// Version-gated to O(1) when neither the active household nor ownership state has changed.
        /// </summary>
        internal static void EnsureCurrentHouseholdOwnedLotsSynced()
        {
            var hhMgr = HouseholdManager.Instance;
            if (hhMgr == null || !hhMgr.HasCurrentHousehold)
                return;

            ulong currentHouseholdGuid = hhMgr.CurrentHouseholdGUID;
            if (currentHouseholdGuid == 0)
                return;

            if (currentHouseholdGuid == _lastSyncedHouseholdGuid &&
                _lastSyncedOwnershipVersion == _ownershipSyncVersion)
            {
                return;
            }

            var hhData = hhMgr.CurrentHousehold?.Data;
            if (hhData == null)
                return;

            var lots = Plugin.SaveService.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
            {
                _lastSyncedHouseholdGuid = currentHouseholdGuid;
                _lastSyncedOwnershipVersion = _ownershipSyncVersion;
                return;
            }

            hhData.OwnedLots ??= new System.Collections.Generic.List<ulong>();
            Services.ZoneRegistryService.SanitizeHouseholdOwnedLots(hhData.OwnedLots);
            bool addedAny = false;

            foreach (var kvp in lots)
            {
                ulong canonicalGuid = kvp.Key;
                var lotData = kvp.Value;
                if (lotData == null || !lotData.IsMultiPropertyEnabled)
                    continue;

                if (!Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(canonicalGuid, currentHouseholdGuid))
                    continue;

                ulong liveAssetGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalGuid);
                ulong validGuid = Services.ZoneRegistryService.IsValidAssetLotGuid(liveAssetGuid)
                    ? liveAssetGuid
                    : (Services.ZoneRegistryService.IsValidAssetLotGuid(canonicalGuid) ? canonicalGuid : 0);

                if (validGuid != 0 && !hhData.OwnedLots.Contains(validGuid))
                {
                    hhData.OwnedLots.Add(validGuid);
                    addedAny = true;
                }
            }

            _lastSyncedHouseholdGuid = currentHouseholdGuid;
            _lastSyncedOwnershipVersion = _ownershipSyncVersion;

            if (addedAny)
            {
                hhMgr.RefreshPlayerLots();
                // Also ensure wall colliders are toggled appropriately if the player is already holding a wall item.
                var players = PlayerManager.Instance?.Players;
                if (players != null && players.Count > 0 && players[0]?.ItemInPlacement?.Item != null &&
                    players[0].ItemInPlacement.Item.IsWallItem && SegmentManager.Instance != null)
                {
                    SegmentManager.Instance.ToggleWallColliders(true, 0);
                }
            }
        }

        internal static void OnGetCandidateItemsIDPostfix(AssetCharacter character, AssetLot? __1, ref int[]? __result)
        {
            if (character == null || __result == null || __result.Length == 0 || ItemManager.Instance == null)
                return;

            var itemMgr = ItemManager.Instance;
            List<int>? filtered = null;

            if (__1 != null)
            {
                if (!Plugin.AccessControl.TryCreateAutonomyBatchContext(character, __1.GUID, out var batchCtx))
                    return;

                for (int i = 0; i < __result.Length; i++)
                {
                    int itemId = __result[i];
                    var item = itemMgr.GetItemByInstanceID(itemId);
                    if (item != null && !Plugin.AccessControl.CanCharacterAutonomouslyUseItemInBatch(character, item, in batchCtx))
                    {
                        if (filtered == null)
                        {
                            filtered = new List<int>(__result.Length);
                            for (int j = 0; j < i; j++)
                                filtered.Add(__result[j]);
                        }
                        continue;
                    }

                    filtered?.Add(itemId);
                }
            }
            else
            {
                for (int i = 0; i < __result.Length; i++)
                {
                    int itemId = __result[i];
                    var item = itemMgr.GetItemByInstanceID(itemId);
                    if (item != null && !Plugin.AccessControl.CanCharacterAutonomouslyUseItem(character, item))
                    {
                        if (filtered == null)
                        {
                            filtered = new List<int>(__result.Length);
                            for (int j = 0; j < i; j++)
                                filtered.Add(__result[j]);
                        }
                        continue;
                    }

                    filtered?.Add(itemId);
                }
            }

            if (filtered != null)
            {
                if (__1 != null)
                {
                    Plugin.LogVerboseInfo(
                        $"[AutonomyBatch] Filtered {__result.Length} -> {filtered.Count} candidate item(s) for char {character.GUID} on lot {__1.GUID}");
                }
                __result = filtered.ToArray();
            }
        }

        internal static void OnFindNearestItemSlotPrefix(
            ItemFinderRuleManager.ItemFinderParams itemFinderParams,
            out AssetCharacter? __state)
        {
            __state = _activeItemFinderCharacter;
            if (itemFinderParams.AssetCharacter != null)
                _activeItemFinderCharacter = itemFinderParams.AssetCharacter;
        }

        internal static void OnFindNearestItemSlotFinalizer(AssetCharacter? __state)
        {
            _activeItemFinderCharacter = __state;
        }

        internal static void OnGetItemsMatchingRuleInLotPostfix(AssetLot? lot, List<int>? itemsFound)
        {
            var character = _activeItemFinderCharacter;
            if (character == null || lot == null || itemsFound == null || itemsFound.Count == 0 || ItemManager.Instance == null)
                return;

            if (!Plugin.AccessControl.TryCreateAutonomyBatchContext(character, lot.GUID, out var batchCtx))
                return;

            var itemMgr = ItemManager.Instance;
            for (int i = itemsFound.Count - 1; i >= 0; i--)
            {
                var item = itemMgr.GetItemByInstanceID(itemsFound[i]);
                if (item != null && !Plugin.AccessControl.CanCharacterAutonomouslyUseItemInBatch(character, item, in batchCtx))
                {
                    itemsFound.RemoveAt(i);
                }
            }
        }

        internal static void OnCanPathfindTo(AssetCharacter characterAsset, int itemInstanceId, ref bool __result)
        {
            if (!__result || characterAsset == null || ItemManager.Instance == null)
                return;

            var item = ItemManager.Instance.GetItemByInstanceID(itemInstanceId);
            if (item == null)
                return;

            if (!Plugin.AccessControl.CanCharacterAutonomouslyUseItem(characterAsset, item))
            {
                __result = false;
            }
        }

        internal static void OnGetNearestUsableSittingItemSlotPrefix(
            ref IEnumerable<int>? items,
            ItemFinderRuleManager.FindSittingItemFinderParams parameters)
        {
            if (items == null || parameters.AssetCharacter == null || ItemManager.Instance == null)
                return;

            var ch = parameters.AssetCharacter;
            var itemMgr = ItemManager.Instance;
            var filtered = new List<int>();
            foreach (int itemId in items)
            {
                var item = itemMgr.GetItemByInstanceID(itemId);
                if (item == null || Plugin.AccessControl.CanCharacterAutonomouslyUseItem(ch, item))
                {
                    filtered.Add(itemId);
                }
            }

            items = filtered;
        }

        internal static bool OnCanCharacterFindPathPrefix(AssetCharacter assetCharacter, Vector3 targetPosition, ref bool __result)
        {
            if (assetCharacter == null || !Plugin.ZoneRegistry.IsPointNearAnyMultiPropertyLotXZ(targetPosition))
                return true;

            if (!Plugin.AccessControl.CanCharacterAccessPosition(assetCharacter, targetPosition) &&
                !(assetCharacter.Data != null &&
                  Plugin.AccessControl.IsCharacterExitingRestrictedZoneVia(assetCharacter, assetCharacter.Data.Position, targetPosition)))
            {
                Plugin.LogVerboseInfo($"[AccessControl] Blocked CanCharacterFindPath for {assetCharacter.GUID} -> {targetPosition}");
                __result = false;
                return false;
            }

            return true;
        }

        internal static void OnCanCharacterFindPathPostfix(
            AssetCharacter assetCharacter,
            Vector3 fromPosition,
            Vector3 targetPosition,
            ref bool __result)
        {
            if (!__result || assetCharacter == null)
                return;

            // Fast spatial gate: skip duplicate NavMesh.CalculatePath when segment doesn't overlap any multi-property lot.
            if (!Plugin.ZoneRegistry.DoesSegmentOverlapAnyMultiPropertyLotXZ(fromPosition, targetPosition))
                return;

            SharedCheckPath.ClearCorners();
            int areaMask = PathfindingManager.GetCharacterNavmeshAreaMaskUsable(assetCharacter);
            if (!NavMesh.CalculatePath(fromPosition, targetPosition, areaMask, SharedCheckPath) ||
                SharedCheckPath.status != NavMeshPathStatus.PathComplete)
            {
                return;
            }

            if (Plugin.AccessControl.DoesPathCrossRestrictedZone(assetCharacter, SharedCheckPath, out var crossedLots))
            {
                if (!Plugin.AccessControl.TryRecalculatePathAvoidingRestrictedDoors(
                        assetCharacter, fromPosition, targetPosition, crossedLots, out _))
                {
                    __result = false;
                }
            }
        }

        /// <summary>
        /// Prefix on TownWaypointManager.TryGetValidPosition(int navmeshMask, Vector3 startPosition, ref Vector3 result):
        /// Vanilla calls RaycastSystem.Cast(..., distance: 10f, includeInvisibleFloors: false), which punches straight
        /// through hidden upper floors when the camera is far away or on a lower floor, dropping an upper-floor GoHome
        /// target down onto a neighbor's apartment below (where GetCharacterPath then blocks & cancels it).
        /// For points on/near multi-property lots, resolve on the target's actual floor elevation first (using dynamic
        /// zone floor/room heights and includeInvisibleFloors: true) before falling back to vanilla.
        /// </summary>
        internal static bool OnTownWaypointTryGetValidPositionPrefix(
            int navmeshMask,
            Vector3 startPosition,
            ref Vector3 result,
            ref bool __result)
        {
            if (!Plugin.ZoneRegistry.IsPointNearAnyMultiPropertyLotXZ(startPosition))
                return true;

            float refFloorY = startPosition.y;
            float maxAboveFloor = 0.65f;
            float maxBelowFloor = 0.45f;

            if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(startPosition, out _, out var targetZone) && targetZone != null)
            {
                refFloorY = Services.ZoneRegistryService.GetZoneFloorWorldY(targetZone);
                float roomHeight = Services.ZoneRegistryService.GetZoneRoomHeight(targetZone, refFloorY);
                maxAboveFloor = Mathf.Min(0.65f, Mathf.Max(0.25f, roomHeight - 0.1f));
            }

            // 1. Direct same-floor NavMesh sample (startPosition is usually already a validated NavMesh point).
            if (NavMesh.SamplePosition(startPosition, out var directHit, 1.0f, navmeshMask) &&
                directHit.position.y >= refFloorY - maxBelowFloor &&
                directHit.position.y <= refFloorY + maxAboveFloor)
            {
                result = directHit.position;
                __result = true;
                return false;
            }

            // 2. Short downward raycast INCLUDING invisible upper floors so hidden floors are never punched through.
            float castDistance = Mathf.Clamp((startPosition.y + 1.0f) - (refFloorY - maxBelowFloor), 1.5f, 3.0f);
            var (rayHit, _, _) = RaycastSystem.Cast(
                startPosition + Vector3.up,
                Vector3.down,
                castDistance,
                includeTerrain: true,
                includeFloor: true,
                includeWalls: true,
                includeObjects: true,
                includeWidgets: false,
                includeInvisibleObjects: false,
                includeInvisibleWalls: false,
                includeInvisibleFloors: true);

            if (rayHit.collider != null &&
                NavMesh.SamplePosition(rayHit.point, out var rayNavHit, 1.0f, navmeshMask) &&
                rayNavHit.position.y >= refFloorY - maxBelowFloor &&
                rayNavHit.position.y <= refFloorY + maxAboveFloor)
            {
                result = rayNavHit.position;
                __result = true;
                return false;
            }

            return true;
        }

        internal static bool OnGetCharacterPathPrefix(AssetCharacter assetCharacter, Vector3 targetPosition, ref NavMeshPath __result)
        {
            if (assetCharacter != null &&
                Plugin.ZoneRegistry.IsPointNearAnyMultiPropertyLotXZ(targetPosition) &&
                !Plugin.AccessControl.CanCharacterAccessPosition(assetCharacter, targetPosition) &&
                !(assetCharacter.Data != null &&
                  Plugin.AccessControl.IsCharacterExitingRestrictedZoneVia(assetCharacter, assetCharacter.Data.Position, targetPosition)))
            {
                if (Plugin.Settings?.VerboseLogging?.Value == true)
                {
                    string reason = Plugin.AccessControl.GetAccessDenialReason(assetCharacter, targetPosition, null) ?? "n/a";
                    Plugin.LogVerboseInfo($"[AccessControl] Blocked GetCharacterPath for {assetCharacter.GUID} -> {targetPosition} (reason='{reason}')");
                }

                // Cancel the blocked head interaction and clear pathfinding for both NPCs and player characters
                // so nobody ever enters an infinite "Unreachable location!" retry loop (e.g. if a guest pass expired mid-walk).
                try
                {
                    PathfindingManager.Instance?.SetCharacterPathfindingDataToNull(assetCharacter);
                    var queue = assetCharacter.Data?.CurrentInteractionsInQueue;
                    if (queue != null && queue.Count > 0 && InteractionManager.Instance != null)
                    {
                        InteractionManager.Instance.CancelInteraction(queue[0]);
                    }
                }
                catch (System.Exception ex)
                {
                    // Ignore if interaction queue is mid-transition.
                    Plugin.LogVerbose("OwnershipAndPrivacyPatches", ex);
                }

                __result = new NavMeshPath();
                return false;
            }

            return true;
        }

        internal static void OnGetCharacterPathPostfix(
            AssetCharacter assetCharacter,
            Vector3 fromPosition,
            Vector3 targetPosition,
            ref NavMeshPath __result)
        {
            if (assetCharacter == null || __result == null || __result.status == NavMeshPathStatus.PathInvalid)
                return;

            if (!Plugin.AccessControl.DoesPathCrossRestrictedZone(assetCharacter, __result, out var crossedLots, out string? blockDetail))
                return;

            if (Plugin.AccessControl.TryRecalculatePathAvoidingRestrictedDoors(
                    assetCharacter, fromPosition, targetPosition, crossedLots, out var safePath))
            {
                Plugin.LogVerboseInfo($"[AccessControl] Rerouted path for {assetCharacter.GUID} -> {targetPosition} to avoid restricted zone(s).");
                __result = safePath;
                return;
            }

            // No legal path exists without crossing a restricted zone.
            Plugin.LogVerboseInfo($"[AccessControl] Blocked GetCharacterPath for {assetCharacter.GUID} from {fromPosition} -> {targetPosition} (only route crosses restricted zone: {blockDetail ?? "n/a"}).");
            try
            {
                PathfindingManager.Instance?.SetCharacterPathfindingDataToNull(assetCharacter);
                var queue = assetCharacter.Data?.CurrentInteractionsInQueue;
                if (queue != null && queue.Count > 0 && InteractionManager.Instance != null)
                {
                    InteractionManager.Instance.CancelInteraction(queue[0]);
                }
            }
            catch (System.Exception ex)
            {
                Plugin.LogVerbose("OwnershipAndPrivacyPatches", ex);
            }

            __result = new NavMeshPath();
        }

        internal static bool OnQueueInteractionForCharacter(
            AssetCharacter character,
            ref InteractionManager.NewInteractionValues newInteractionValues,
            ref AssetCharacterDataInteraction? __result)
        {
            if (character == null)
                return true;

            // Redirect "Go Home" interactions to the character's actual home unit (or vanilla house)
            // so returning home on a multi-property lot never targets a neighbor's / rented-out unit and gets blocked.
            ulong goHomeGuid = 0;
            try
            {
                goHomeGuid = global::Settings.Get<Setting.Interactions>()?.GoHomeInteraction ?? 0;
            }
            catch (System.Exception ex)
            {
                // Ignore if settings not ready.
                Plugin.LogVerbose("OwnershipAndPrivacyPatches", ex);
            }

            if (goHomeGuid != 0 && newInteractionValues.InteractionSettingGUID == goHomeGuid)
            {
                if (Plugin.AccessControl.TryResolveCharacterHomePosition(character, newInteractionValues.LotGUID, out ulong homeLotGuid, out Vector3 homePos))
                {
                    var redirectedTarget = newInteractionValues.Target;
                    redirectedTarget.WorldPosition = homePos;
                    newInteractionValues.Target = redirectedTarget;
                    if (homeLotGuid != 0)
                        newInteractionValues.LotGUID = homeLotGuid;

                    Plugin.LogVerboseInfo($"[AccessControl] Redirected GoHome for {character.GUID} -> lot {homeLotGuid} pos {homePos}");
                }
            }

            var target = newInteractionValues.Target;

            ItemObjectRoot? targetItem = target.ItemInstanceID != 0 && ItemManager.Instance != null
                ? ItemManager.Instance.GetItemByInstanceID(target.ItemInstanceID)
                : null;

            if (targetItem != null)
            {
                if (!Plugin.AccessControl.CanCharacterUseItem(character, targetItem))
                {
                    if (Plugin.Settings?.VerboseLogging?.Value == true)
                    {
                        string reason = Plugin.AccessControl.GetAccessDenialReason(character, targetItem.transform.position, targetItem, newInteractionValues.LotGUID) ?? "n/a";
                        Plugin.LogVerboseInfo($"[AccessControl] Blocked AddToInteractionQueueOfCharacter item #{target.ItemInstanceID} '{targetItem.name}' interaction={newInteractionValues.InteractionSettingGUID} for {character.GUID} (reason='{reason}')");
                    }
                    __result = null;
                    return false;
                }

                // Ceiling items sit up against the upper floor's slab, so their click raycast hit point
                // (Target.WorldPosition -> ClickedWorldPosition) can have the Y elevation of the upstairs unit.
                // Project WorldPosition down onto the ceiling item's resolved room floor so any fallback
                // locomotion or social-cluster placement stays inside the room below.
                if (targetItem.IsCeilingItem &&
                    target.WorldPosition != Vector3.zero &&
                    Plugin.AccessControl.TryGetResolvedItemFloorY(targetItem, out float itemFloorY) &&
                    target.WorldPosition.y > itemFloorY + 0.5f)
                {
                    var adjustedTarget = target;
                    adjustedTarget.WorldPosition = new Vector3(target.WorldPosition.x, itemFloorY, target.WorldPosition.z);
                    newInteractionValues.Target = adjustedTarget;
                }

                return true;
            }

            if (target.WorldPosition != Vector3.zero &&
                !Plugin.AccessControl.CanCharacterAccessPosition(character, target.WorldPosition, newInteractionValues.LotGUID) &&
                !(character.Data != null &&
                  Plugin.AccessControl.IsCharacterExitingRestrictedZoneVia(character, character.Data.Position, target.WorldPosition)))
            {
                // If a position-only interaction (e.g. GoToWork, rabbit hole entry, or TownAutonomy)
                // picked a random coordinate inside a locked unit, redirect employees to the lot's
                // workplace/entrance and residents to their own apartment so they never get stuck or penalized.
                if (target.ItemInstanceID == 0)
                {
                    ulong targetLotGuid = newInteractionValues.LotGUID;
                    if (targetLotGuid == 0)
                    {
                        Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(target.WorldPosition, out targetLotGuid, out _);
                    }

                    if (targetLotGuid != 0 &&
                        (Plugin.LotIntegrity.IsCharacterHeadingToWorkAtLot(character, targetLotGuid) ||
                         Services.AccessControlService.IsCharacterEmployeeOnLot(targetLotGuid, character)) &&
                        Plugin.LotIntegrity.TryGetWorkplaceOrEntrancePointOnLot(character, targetLotGuid, out Vector3 workPos))
                    {
                        var redirectedWork = newInteractionValues.Target;
                        redirectedWork.WorldPosition = workPos;
                        newInteractionValues.Target = redirectedWork;
                        Plugin.LogVerboseInfo($"[LotIntegrity] Redirected blocked work interaction for {character.GUID} on lot {targetLotGuid} -> {workPos}");
                        return true;
                    }

                    bool isNpcOrAutonomous =
                        newInteractionValues.IsIdleAutonomous ||
                        newInteractionValues.IsForcedAutonomous ||
                        HouseholdManager.Instance == null ||
                        character.Household == null ||
                        character.Household.GUID != HouseholdManager.Instance.CurrentHouseholdGUID;

                    if (isNpcOrAutonomous &&
                        targetLotGuid != 0 &&
                        Plugin.AccessControl.TryGetCharacterResidentialHomePointOnLot(character, targetLotGuid, out Vector3 ownUnitPos))
                    {
                        var redirectedTarget = newInteractionValues.Target;
                        redirectedTarget.WorldPosition = ownUnitPos;
                        newInteractionValues.Target = redirectedTarget;
                        return true;
                    }
                }

                Plugin.LogVerboseInfo($"[AccessControl] Blocked AddToInteractionQueueOfCharacter pos {target.WorldPosition} for {character.GUID}");
                __result = null;
                return false;
            }

            return true;
        }

        internal static void OnUILotInfoRefresh(UILotInfo __instance)
        {
            LotInfoNativePanel.RefreshNativeUI(__instance);
        }

        internal static void OnUILotInfoHidden(UILotInfo __instance)
        {
            LotInfoNativePanel.OnLotInfoHidden(__instance);
        }

        /// <summary>
        /// Prevents vanilla Paralives from spawning a duplicate generic "items must stay inside the lot"
        /// ProfileError alert right after our mod has already shown a specific multi-property error alert.
        /// </summary>
        internal static bool OnUIFloatingTextShowPrefix(ulong profileID)
        {
            if (UnitEditorWindow.IsShowingModFloatingAlert)
                return true;

            if (Time.unscaledTime <= UnitEditorWindow.SuppressVanillaErrorUntil)
            {
                try
                {
                    ulong errorProfile = global::Settings.Get<Setting.FloatingText>()?.ProfileError ?? 0;
                    if (errorProfile != 0 && profileID == errorProfile)
                        return false;
                }
                catch (System.Exception ex)
                {
                    // Ignore if settings unavailable.
                    Plugin.LogVerbose("OwnershipAndPrivacyPatches", ex);
                }
            }

            return true;
        }

        /// <summary>
        /// Prefix on PathfindingManager.FindRandomPositionInLot(AssetCharacter, AssetLot, FindRandomPositionValidPositions):
        /// Used directly by GoHomeInteraction (and autonomous return-home). On a multi-property lot, vanilla picks a
        /// random spot on the whole lot (e.g. a downstairs open commercial shop or a locked neighbor's apartment).
        /// Here we return a guaranteed walkable, same-floor point strictly inside the character's Residential unit.
        /// </summary>
        internal static void OnNpcPickerInviteCharactersPrefix(
            List<AssetCharacter>? selection,
            ulong lotGUID)
        {
            if (selection == null || selection.Count == 0 || lotGUID == 0)
                return;

            ulong activeHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            if (activeHh == 0)
                return;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGUID);
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || !lots.TryGetValue(canonical, out var lotData) || lotData == null || !lotData.IsMultiPropertyEnabled)
                return;

            // Prefer the active household's Primary Home residential unit on this lot.
            Models.PropertyUnit? hostUnit = null;
            var primaryHomes = Plugin.SaveService?.CurrentState?.PrimaryHomes;
            if (primaryHomes != null &&
                primaryHomes.TryGetValue(activeHh, out var pref) &&
                pref != null &&
                !string.IsNullOrEmpty(pref.UnitId) &&
                Plugin.ZoneRegistry.ResolveCanonicalLotGuid(pref.LotGuid) == canonical)
            {
                hostUnit = lotData.Units.Find(u =>
                    u.UnitId == pref.UnitId &&
                    u.Category == Models.UnitCategory.Residential &&
                    u.GetEffectiveControllerHouseholdGuid() == activeHh);
            }

            hostUnit ??= lotData.Units.Find(u =>
                u.Category == Models.UnitCategory.Residential &&
                u.GetEffectiveControllerHouseholdGuid() == activeHh);

            if (hostUnit == null)
                return;

            for (int i = 0; i < selection.Count; i++)
            {
                var guest = selection[i];
                if (guest == null || Services.AccessControlService.GetCharacterHouseholdGuid(guest) == activeHh)
                    continue;

                Plugin.AccessControl.GrantGuestPass(canonical, hostUnit.UnitId, guest.GUID);
                Plugin.LogVerboseInfo($"[AccessControl] Granted phone-invite guest pass for {guest.GUID} -> unit '{hostUnit.DisplayName}' on lot {canonical}");
            }
        }

        internal static bool OnFindRandomPositionInLotPrefix(
            AssetCharacter character,
            AssetLot lot,
            ref (PathfindingManager.FindRandomPositionInLotResult, Vector3) __result)
        {
            if (character == null || lot == null)
                return true;

            ulong rawLotGuid = lot.IsProxyLot && lot.RealLotGUID != 0 ? lot.RealLotGUID : lot.GUID;
            if (rawLotGuid == 0)
                return true;

            // 1. If the character is heading to work/school (including rabbit-hole shifts) on this lot,
            //    always route them to a Commercial workplace, Common lobby, or front entrance — NEVER
            //    to a locked Residential apartment (and even if they live upstairs, route them to work!).
            if (Plugin.LotIntegrity.IsCharacterHeadingToWorkAtLot(character, rawLotGuid))
            {
                ulong canonicalWork = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(rawLotGuid);
                if (Plugin.SaveService.CurrentState.Lots.TryGetValue(canonicalWork, out var workLotData) &&
                    workLotData != null && workLotData.IsMultiPropertyEnabled &&
                    Plugin.LotIntegrity.TryGetWorkplaceOrEntrancePointOnLot(character, rawLotGuid, out Vector3 workPos))
                {
                    __result = (PathfindingManager.FindRandomPositionInLotResult.Success, workPos);
                    Plugin.LogVerboseInfo($"[LotIntegrity] FindRandomPositionInLot -> Workplace/entrance for worker {character.GUID} on lot {rawLotGuid} at {workPos}");
                    return false;
                }
            }

            // 2. Residents returning home: pick a walkable point inside their Residential unit.
            if (Plugin.AccessControl.TryGetCharacterResidentialHomePointOnLot(character, rawLotGuid, out Vector3 unitPos))
            {
                __result = (PathfindingManager.FindRandomPositionInLotResult.Success, unitPos);
                Plugin.LogVerboseInfo($"[AccessControl] FindRandomPositionInLot -> Residential unit for {character.GUID} on lot {rawLotGuid} at {unitPos}");
                return false;
            }

            // 2b. Invited guests with an active guest pass: route straight to the host unit's entry room
            //     (never landing in a downstairs Commercial venue on a mixed-use lot).
            if (Plugin.AccessControl.TryGetGuestInvitedUnitPointOnLot(character, rawLotGuid, out Vector3 guestUnitPos))
            {
                __result = (PathfindingManager.FindRandomPositionInLotResult.Success, guestUnitPos);
                Plugin.LogVerboseInfo($"[AccessControl] FindRandomPositionInLot -> Guest invited unit for {character.GUID} on lot {rawLotGuid} at {guestUnitPos}");
                return false;
            }

            // 3. Non-resident employees on a multi-property lot: avoid landing in locked apartments.
            if (Services.AccessControlService.IsCharacterEmployeeOnLot(rawLotGuid, character))
            {
                ulong canonicalEmp = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(rawLotGuid);
                if (Plugin.SaveService.CurrentState.Lots.TryGetValue(canonicalEmp, out var empLotData) &&
                    empLotData != null && empLotData.IsMultiPropertyEnabled &&
                    Plugin.LotIntegrity.TryGetWorkplaceOrEntrancePointOnLot(character, rawLotGuid, out Vector3 empPos))
                {
                    __result = (PathfindingManager.FindRandomPositionInLotResult.Success, empPos);
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Postfix on InjectInsideLotPositionToInteractionProcessor.Process:
        /// Vanilla Paralives injects a random position on the whole lot (FindRandomPositionInLot) when GoHome executes,
        /// which can land inside another unit on a multi-property building and get blocked.
        /// Override ClickedWorldPosition with a guaranteed walkable point inside the character's actual home unit.
        /// </summary>
        internal static void OnInjectInsideLotPositionPostfix(OutcomeData data)
        {
            if (data.Interaction == null || data.CharacterGUID == 0 || CharacterManager.Instance == null)
                return;

            var character = CharacterManager.Instance.GetCharacterByGUID(data.CharacterGUID);
            if (character == null)
                return;

            ulong lotGuid = data.Interaction.LotGUID;
            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            bool isMultiLot = canonical != 0 &&
                              Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var ld) &&
                              ld != null &&
                              ld.IsMultiPropertyEnabled;

            if (!isMultiLot && Plugin.AccessControl.CanCharacterAccessPosition(character, data.Interaction.ClickedWorldPosition, lotGuid))
                return;

            if (Plugin.AccessControl.TryResolveCharacterHomePosition(character, lotGuid, out ulong homeLotGuid, out Vector3 homePos))
            {
                data.Interaction.ClickedWorldPosition = homePos;
                if (homeLotGuid != 0)
                    data.Interaction.LotGUID = homeLotGuid;

                Plugin.LogVerboseInfo($"[AccessControl] Adjusted InjectInsideLotPosition for {character.GUID} -> lot {homeLotGuid} pos {homePos}");
            }
            else if (isMultiLot && Plugin.AccessControl.TryGetGuestInvitedUnitPointOnLot(character, lotGuid, out Vector3 guestPos))
            {
                data.Interaction.ClickedWorldPosition = guestPos;
                Plugin.LogVerboseInfo($"[AccessControl] Adjusted InjectInsideLotPosition for invited guest {character.GUID} -> lot {lotGuid} pos {guestPos}");
            }
        }

        /// <summary>
        /// Postfix on CharacterInLotOwnedByCurrentHouseholdEvaluator.Evaluate:
        /// Used by interactions such as "Ask to leave". On a multi-property lot, a neighbor standing
        /// inside their OWN apartment, another unit, or a shared Common hallway must NOT be treated
        /// as standing inside the current household's home — only characters physically inside a
        /// private/commercial unit controlled by the current household qualify.
        /// </summary>
        internal static void OnCharacterInLotOwnedByCurrentHouseholdEvaluate(ContextData data, ref bool __result)
        {
            if (!__result || data.CharacterGUID == 0 || CharacterManager.Instance == null || HouseholdManager.Instance == null)
                return;

            ulong currentHh = HouseholdManager.Instance.CurrentHouseholdGUID;
            if (currentHh == 0)
                return;

            var character = CharacterManager.Instance.GetCharacterByGUID(data.CharacterGUID);
            if (character?.Data == null)
                return;

            ulong currentLotGuid = CharacterManager.Instance.GetLotForCharacter(character);
            if (currentLotGuid == 0)
                return;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(currentLotGuid);
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || !lots.TryGetValue(canonical, out var lotData) ||
                lotData == null || !lotData.IsMultiPropertyEnabled)
            {
                return;
            }

            if (!Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(character.Data.Position, out _, out var zone, canonical) ||
                zone == null)
            {
                __result = false;
                return;
            }

            var unit = lotData.FindUnitByZoneId(zone.InstanceID);
            if (unit == null ||
                unit.Category == Models.UnitCategory.Common ||
                unit.GetEffectiveControllerHouseholdGuid() != currentHh)
            {
                __result = false;
            }
        }

        /// <summary>
        /// Postfix on IsInOwnedLotEvaluator.Evaluate:
        /// - On multi-property lots, standing in the street, common hallway, downstairs commercial shop,
        ///   or a rented-out unit should NOT count as "already home" so GoHome walks the Parafolk into their apartment.
        /// - On vanilla secondary owned lots (e.g. an owned office/workplace or investment building that is NOT
        ///   the household's primary residence), do NOT count as "already home" so finishing work or clicking GoHome
        ///   brings the Parafolk back to their Primary Home.
        /// </summary>
        internal static void OnIsInOwnedLotEvaluate(ContextData data, ref bool __result)
        {
            if (!__result || data.CharacterGUID == 0 || CharacterManager.Instance == null)
                return;

            var character = CharacterManager.Instance.GetCharacterByGUID(data.CharacterGUID);
            if (character == null)
                return;

            ulong currentLotGuid = CharacterManager.Instance.GetLotForCharacter(character);
            if (currentLotGuid == 0)
                return;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(currentLotGuid);
            bool isMultiProperty = Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) &&
                                   lotData != null &&
                                   lotData.IsMultiPropertyEnabled;

            if (isMultiProperty)
            {
                if (!Plugin.AccessControl.IsCharacterInsideOwnResidentialUnitOnLot(character, canonical))
                {
                    __result = false;
                }
                return;
            }

            if (Plugin.AccessControl.TryResolveCharacterHomePosition(character, 0, out ulong primaryHomeLotGuid, out _) &&
                primaryHomeLotGuid != 0)
            {
                ulong canonicalHome = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(primaryHomeLotGuid);
                if (canonicalHome != 0 && canonicalHome != canonical)
                {
                    __result = false;
                }
            }
        }

        internal static bool OnShowInteractionsMenuPrefix(
            Vector3 clickedWorldPosition,
            int clickedItemInstanceID,
            ulong clickedCharacterGUID,
            ItemObjectRoot? itemRoot,
            ulong lotGUID)
        {
            // Allow clicking directly on characters (e.g. talking to neighbors).
            if (clickedCharacterGUID != 0)
                return true;

            var hh = HouseholdManager.Instance;
            if (hh == null)
                return true;

            var characters = hh.GetCharacterAssetsInCurrentHousehold();
            if (characters == null || characters.Count == 0)
                return true;

            ItemObjectRoot? resolvedItem = itemRoot;
            if (resolvedItem == null && clickedItemInstanceID != 0 && ItemManager.Instance != null)
            {
                resolvedItem = ItemManager.Instance.GetItemByInstanceID(clickedItemInstanceID);
            }

            var selectedCharacters = new List<AssetCharacter>();
            foreach (var ch in characters)
            {
                if (ch != null && ch.GetSelectingPlayer() >= 0)
                    selectedCharacters.Add(ch);
            }

            // Fallback: if no character is currently selected (e.g. player clicks an item/light directly
            // without an active selection), still enforce access control using the household's first character.
            if (selectedCharacters.Count == 0 && characters[0] != null)
                selectedCharacters.Add(characters[0]);

            // Allow opening the interaction menu on condo entrance doors and residential apartment doors
            // so the player can choose "Visit [Household]" or "End Visit".
            if (resolvedItem != null &&
                selectedCharacters.Count > 0 &&
                Plugin.AccessControl.TryGetDoorVisitOptions(resolvedItem, selectedCharacters, out _))
            {
                return true;
            }

            foreach (var ch in selectedCharacters)
            {
                string? reason = Plugin.AccessControl.GetAccessDenialReason(ch, clickedWorldPosition, resolvedItem, lotGUID);
                if (!string.IsNullOrEmpty(reason))
                {
                    UnitEditorWindow.Instance?.ShowAccessToast(reason);
                    return false;
                }
            }

            return true;
        }

        internal static bool OnPlayerQueueInteraction(InteractionTarget target, ulong lotGUID, ref ulong __result)
        {
            var hh = HouseholdManager.Instance;
            if (hh == null)
                return true;

            var characters = hh.GetCharacterAssetsInCurrentHousehold();
            if (characters == null || characters.Count == 0)
                return true;

            ItemObjectRoot? targetItem = target.ItemInstanceID != 0 && ItemManager.Instance != null
                ? ItemManager.Instance.GetItemByInstanceID(target.ItemInstanceID)
                : null;

            bool hasWorldPos = target.WorldPosition != Vector3.zero;

            foreach (var ch in characters)
            {
                if (ch == null || ch.GetSelectingPlayer() < 0)
                    continue;

                if (targetItem != null)
                {
                    if (!Plugin.AccessControl.CanCharacterUseItem(ch, targetItem))
                    {
                        string? reason = Plugin.AccessControl.GetAccessDenialReason(ch, target.WorldPosition, targetItem, lotGUID);
                        if (!string.IsNullOrEmpty(reason))
                            UnitEditorWindow.Instance?.ShowAccessToast(reason);

                        Plugin.Log.LogInfo($"[AccessControl] Blocked player item interaction for {ch.GUID} on item #{target.ItemInstanceID}");
                        __result = 0;
                        return false;
                    }

                    // Do not evaluate raw target.WorldPosition when an item is targeted: UIInteractions always
                    // populates target.WorldPosition with the 3D raycast hit on the item's collider (which on
                    // ceiling lamps sits right at the upper floor's elevation). Note that "Walk here" on a rug
                    // explicitly clears target.ItemInstanceID = 0 in UIInteractionsListItem.ClickedInteraction.
                    continue;
                }

                if (hasWorldPos && !Plugin.AccessControl.CanCharacterAccessPosition(ch, target.WorldPosition, lotGUID))
                {
                    string? reason = Plugin.AccessControl.GetAccessDenialReason(ch, target.WorldPosition, null, lotGUID);
                    if (!string.IsNullOrEmpty(reason))
                        UnitEditorWindow.Instance?.ShowAccessToast(reason);

                    Plugin.Log.LogInfo($"[AccessControl] Blocked player walk/interaction for {ch.GUID} at {target.WorldPosition}");
                    __result = 0;
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Keeps apartment entry doors and condo entrance doors visible even when walls are lowered/cutaway,
        /// while still respecting floor-layer visibility (InvisibleBecauseOfLayers).
        /// </summary>
        internal static void OnUpdateItemInvisibleBecausesPostfix(ItemObjectRoot? item)
        {
            if (item == null || !Services.RoomVisibilityService.IsTrackedEntryDoor(item.InstanceID))
                return;

            item.InvisibleBecauseOfWallMode = false;
            item.InvisibleBecauseOfCamera = false;
        }

        /// <summary>
        /// Prevents Paralives from unloading a host NPC's 3D visual while the active player household
        /// is visiting their apartment via an active Guest Pass.
        /// </summary>
        internal static bool OnUnloadCharacterVisualByAssetPrefix(AssetCharacter? character)
        {
            if (character != null && Plugin.AccessControl.IsCharacterProtectedHostOfActiveVisit(character))
                return false;

            return true;
        }

        internal static bool OnUnloadCharacterVisualByGuidPrefix(ulong characterGUID)
        {
            if (characterGUID != 0 && CharacterManager.Instance != null)
            {
                var ch = CharacterManager.Instance.GetCharacterByGUID(characterGUID);
                if (ch != null && Plugin.AccessControl.IsCharacterProtectedHostOfActiveVisit(ch))
                    return false;
            }

            return true;
        }

        internal static void OnUpdateCharacterVisualLoadedPostfix()
        {
            Plugin.AccessControl.MaintainActiveVisitHostVisuals();
        }

        internal static void OnCharacterVisualSetVisibilityPrefix(CharacterVisual __instance, ref bool __0)
        {
            if (__0 && __instance != null && Services.RoomVisibilityService.IsCharacterHidden(__instance.CharacterGUID))
            {
                __0 = false;
            }
        }
    }
}
