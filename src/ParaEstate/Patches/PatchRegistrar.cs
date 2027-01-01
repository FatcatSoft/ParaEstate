using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ParaEstate.Core;

namespace ParaEstate.Patches
{
    /// <summary>
    /// Centralizes safe Harmony patch registration with Core vs Optional health tracking.
    /// </summary>
    internal static class PatchRegistrar
    {
        public static PatchHealthReport ApplyAllPatchesSafely(Harmony harmony)
        {
            var report = new PatchHealthReport();

            void TryPatch(
                MethodBase? target,
                MethodInfo? prefix = null,
                MethodInfo? postfix = null,
                string label = "",
                PatchTier tier = PatchTier.Optional,
                MethodInfo? finalizer = null,
                int prefixPriority = -1,
                int postfixPriority = -1)
            {
                if (target == null)
                {
                    if (tier == PatchTier.Core)
                    {
                        Plugin.Log.LogError($"[Harmony][CORE] Target method not found: {label}");
                        report.FailedCorePatches.Add(label);
                    }
                    else
                    {
                        Plugin.Log.LogWarning($"[Harmony][Optional] Target method not found: {label}");
                        report.FailedOptionalPatches.Add(label);
                    }
                    return;
                }

                try
                {
                    var prefixHm = prefix != null
                        ? (prefixPriority >= 0 ? new HarmonyMethod(prefix, priority: prefixPriority) : new HarmonyMethod(prefix))
                        : null;
                    var postfixHm = postfix != null
                        ? (postfixPriority >= 0 ? new HarmonyMethod(postfix, priority: postfixPriority) : new HarmonyMethod(postfix))
                        : null;

                    harmony.Patch(
                        target,
                        prefixHm,
                        postfixHm,
                        finalizer: finalizer != null ? new HarmonyMethod(finalizer) : null);

                    if (tier == PatchTier.Core)
                        report.CoreApplied++;
                    else
                        report.OptionalApplied++;
                }
                catch (Exception ex)
                {
                    if (tier == PatchTier.Core)
                    {
                        Plugin.Log.LogError($"[Harmony][CORE] Failed '{label}': {ex.GetType().Name}: {ex.Message}");
                        report.FailedCorePatches.Add(label);
                    }
                    else
                    {
                        Plugin.Log.LogWarning($"[Harmony][Optional] Skipped '{label}': {ex.GetType().Name}: {ex.Message}");
                        report.FailedOptionalPatches.Add(label);
                    }
                }
            }

            // Save lifecycle (CORE)
            TryPatch(
                AccessTools.Method(typeof(SavedGameManager), nameof(SavedGameManager.LoadGame)),
                prefix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnLoadGamePrefix)),
                postfix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnLoadGame)),
                label: "SavedGameManager.LoadGame",
                tier: PatchTier.Core);

            TryPatch(
                AccessTools.Method(typeof(SavedGameManager), nameof(SavedGameManager.UnloadCurrentGame)),
                postfix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnUnloadGame)),
                label: "SavedGameManager.UnloadCurrentGame",
                tier: PatchTier.Core);

            TryPatch(
                AccessTools.Method(typeof(ItemManager), nameof(ItemManager.DestroyAllItems)),
                prefix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnDestroyAllItemsPrefix)),
                label: "ItemManager.DestroyAllItems");

            TryPatch(
                AccessTools.Method(typeof(SavedGameManager), nameof(SavedGameManager.CreateAutoSave)),
                postfix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnCreateAutoSave)),
                label: "SavedGameManager.CreateAutoSave",
                tier: PatchTier.Core);

            TryPatch(
                AccessTools.Method(typeof(AssetSavedGame), nameof(AssetSavedGame.TriggerSave)),
                postfix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnManualSave)),
                label: "AssetSavedGame.TriggerSave",
                tier: PatchTier.Core);

            // Lot & zone synchronization (CORE)
            TryPatch(
                AccessTools.Method(typeof(LotManager), nameof(LotManager.LoadLot)),
                postfix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnLoadLot)),
                label: "LotManager.LoadLot",
                tier: PatchTier.Core);

            TryPatch(
                AccessTools.Method(typeof(ZoneManager), nameof(ZoneManager.UpdateZonesForLot)),
                prefix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnUpdateZonesForLotPrefix)),
                postfix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnUpdateZonesForLot)),
                label: "ZoneManager.UpdateZonesForLot",
                tier: PatchTier.Core);

            TryPatch(
                AccessTools.Method(typeof(LotManager), nameof(LotManager.CopyProxyLot)),
                postfix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnCopyProxyLot)),
                label: "LotManager.CopyProxyLot",
                tier: PatchTier.Core);

            // Multi-household ownership (CORE)
            TryPatch(
                AccessTools.Method(typeof(HouseholdManager), nameof(HouseholdManager.OwnsLot)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnOwnsLot)),
                label: "HouseholdManager.OwnsLot",
                tier: PatchTier.Core);

            TryPatch(
                AccessTools.Method(typeof(HouseholdManager), nameof(HouseholdManager.GetHouseholdOwnerOfLot)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnGetHouseholdOwnerOfLot)),
                label: "HouseholdManager.GetHouseholdOwnerOfLot",
                tier: PatchTier.Core);

            TryPatch(
                AccessTools.Method(typeof(HouseholdManager), nameof(HouseholdManager.RefreshPlayerLots)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnRefreshPlayerLots)),
                label: "HouseholdManager.RefreshPlayerLots",
                tier: PatchTier.Core);

            TryPatch(
                AccessTools.PropertyGetter(typeof(LotPerimeterZoneObject), nameof(LotPerimeterZoneObject.HouseholdOwnerGUID)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnLotPerimeterHouseholdOwnerGuid)),
                label: "LotPerimeterZoneObject.get_HouseholdOwnerGUID",
                tier: PatchTier.Core);

            TryPatch(
                AccessTools.Method(typeof(ItemObjectRoot), nameof(ItemObjectRoot.IsItemOwnedByPlayer)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnIsItemOwnedByPlayer)),
                label: "ItemObjectRoot.IsItemOwnedByPlayer");

            TryPatch(
                AccessTools.Method(typeof(ItemManager), nameof(ItemManager.UpdateItemInvisibleBecauses)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnUpdateItemInvisibleBecausesPostfix)),
                label: "ItemManager.UpdateItemInvisibleBecauses");

            TryPatch(
                AccessTools.Method(typeof(CharacterManager), nameof(CharacterManager.UnloadCharacterVisual), new[] { typeof(AssetCharacter), typeof(bool) }),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnUnloadCharacterVisualByAssetPrefix)),
                label: "CharacterManager.UnloadCharacterVisual(AssetCharacter, bool)");

            TryPatch(
                AccessTools.Method(typeof(CharacterManager), nameof(CharacterManager.UnloadCharacterVisual), new[] { typeof(ulong) }),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnUnloadCharacterVisualByGuidPrefix)),
                label: "CharacterManager.UnloadCharacterVisual(ulong)");

            TryPatch(
                AccessTools.Method(typeof(UpdateCharacterVisualLoaded), nameof(UpdateCharacterVisualLoaded.Update)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnUpdateCharacterVisualLoadedPostfix)),
                label: "UpdateCharacterVisualLoaded.Update");

            TryPatch(
                AccessTools.Method(typeof(CharacterVisual), nameof(CharacterVisual.SetVisibility), new[] { typeof(bool) }),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnCharacterVisualSetVisibilityPrefix)),
                label: "CharacterVisual.SetVisibility(bool)");

            // Privacy, pathfinding & interaction access control
            TryPatch(
                AccessTools.Method(typeof(AutonomyManager), "GetCandidateItemsID"),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnGetCandidateItemsIDPostfix)),
                label: "AutonomyManager.GetCandidateItemsID");

            TryPatch(
                AccessTools.Method(typeof(ItemFinderRuleManager), nameof(ItemFinderRuleManager.CanPathfindTo)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnCanPathfindTo)),
                label: "ItemFinderRuleManager.CanPathfindTo");

            TryPatch(
                AccessTools.Method(typeof(ItemFinderRuleManager), nameof(ItemFinderRuleManager.FindNearestPathableAndFreeItemSlot)),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnFindNearestItemSlotPrefix)),
                finalizer: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnFindNearestItemSlotFinalizer)),
                label: "ItemFinderRuleManager.FindNearestPathableAndFreeItemSlot");

            TryPatch(
                AccessTools.Method(typeof(ItemFinderRuleManager), nameof(ItemFinderRuleManager.FindNearestPathableAndFreeItemSlotOnLot)),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnFindNearestItemSlotPrefix)),
                finalizer: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnFindNearestItemSlotFinalizer)),
                label: "ItemFinderRuleManager.FindNearestPathableAndFreeItemSlotOnLot");

            TryPatch(
                AccessTools.Method(typeof(ItemFinderRuleManager), nameof(ItemFinderRuleManager.GetItemsMatchingItemFinderRuleInLot)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnGetItemsMatchingRuleInLotPostfix)),
                label: "ItemFinderRuleManager.GetItemsMatchingItemFinderRuleInLot");

            TryPatch(
                AccessTools.Method(typeof(ItemFinderRuleManager), nameof(ItemFinderRuleManager.GetNearestUsableSittingItemSlot)),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnGetNearestUsableSittingItemSlotPrefix)),
                label: "ItemFinderRuleManager.GetNearestUsableSittingItemSlot");

            TryPatch(
                AccessTools.Method(typeof(PathfindingManager), nameof(PathfindingManager.CanCharacterFindPath)),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnCanCharacterFindPathPrefix)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnCanCharacterFindPathPostfix)),
                label: "PathfindingManager.CanCharacterFindPath");

            TryPatch(
                AccessTools.Method(typeof(PathfindingManager), nameof(PathfindingManager.GetCharacterPath)),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnGetCharacterPathPrefix)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnGetCharacterPathPostfix)),
                label: "PathfindingManager.GetCharacterPath",
                prefixPriority: Priority.High,
                postfixPriority: Priority.Last);

            TryPatch(
                AccessTools.Method(typeof(TownWaypointManager), nameof(TownWaypointManager.TryGetValidPosition)),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnTownWaypointTryGetValidPositionPrefix)),
                label: "TownWaypointManager.TryGetValidPosition");

            TryPatch(
                AccessTools.Method(typeof(OpenNPCPickerAndInjectTownAutonomyRuleTargettingOwnLotProcessor), "OnUserSelectedCharacters"),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnNpcPickerInviteCharactersPrefix)),
                label: "OpenNPCPickerAndInjectTownAutonomyRuleTargettingOwnLotProcessor.OnUserSelectedCharacters");

            TryPatch(
                typeof(PathfindingManager)
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .FirstOrDefault(m =>
                    {
                        if (m.Name != nameof(PathfindingManager.FindRandomPositionInLot))
                            return false;
                        var p = m.GetParameters();
                        return p.Length == 3 && p[0].ParameterType == typeof(AssetCharacter) && p[1].ParameterType == typeof(AssetLot);
                    }),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnFindRandomPositionInLotPrefix)),
                label: "PathfindingManager.FindRandomPositionInLot(AssetCharacter, AssetLot, ...)");

            TryPatch(
                AccessTools.Method(typeof(UILotInfo), nameof(UILotInfo.Refresh)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnUILotInfoRefresh)),
                label: "UILotInfo.Refresh");

            TryPatch(
                AccessTools.Method(typeof(UILotInfo), nameof(UILotInfo.ShowLotData)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnUILotInfoRefresh)),
                label: "UILotInfo.ShowLotData");

            TryPatch(
                AccessTools.Method(typeof(UILotInfo), "OnHidden"),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnUILotInfoHidden)),
                label: "UILotInfo.OnHidden");

            // NOTE: UIManager.IsPointerOverUIWithoutComponent<T> is an open generic method
            // (unpatchable by HarmonyX) and UIFloatingText.Show is inherited without override
            // from UIContainer (ShowAtWorldPosition / ShowAtScreenPosition are patched below).

            TryPatch(
                AccessTools.Method(typeof(UIGameBar), nameof(UIGameBar.OnButtonDefaultCursor)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnGameBarDefaultCursorClickedPrefix)),
                label: "UIGameBar.OnButtonDefaultCursor");

            TryPatch(
                AccessTools.Method(typeof(UIFloatingText), nameof(UIFloatingText.ShowAtWorldPosition)),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnUIFloatingTextShowPrefix)),
                label: "UIFloatingText.ShowAtWorldPosition");

            TryPatch(
                AccessTools.Method(typeof(UIFloatingText), nameof(UIFloatingText.ShowAtScreenPosition)),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnUIFloatingTextShowPrefix)),
                label: "UIFloatingText.ShowAtScreenPosition");

            TryPatch(
                AccessTools.Method(typeof(Setting.Notifications), nameof(Setting.Notifications.GetNotificationByGUID)),
                prefix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnGetNotificationByGuidPrefix)),
                label: "Setting.Notifications.GetNotificationByGUID");

            TryPatch(
                AccessTools.Method(typeof(UINotificationItem), nameof(UINotificationItem.Init)),
                postfix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnUINotificationItemInitPostfix)),
                label: "UINotificationItem.Init");

            TryPatch(
                AccessTools.Method(typeof(UINotificationItem), "Update"),
                postfix: AccessTools.Method(typeof(BootstrapPatches), nameof(BootstrapPatches.OnUINotificationItemUpdatePostfix)),
                label: "UINotificationItem.Update");

            TryPatch(
                typeof(UIInteractions)
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .FirstOrDefault(m => m.Name == nameof(UIInteractions.Show) && m.GetParameters().Length == 6),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnShowInteractionsMenuPrefix)),
                label: "UIInteractions.Show(6 args)");

            // Condo & apartment door Visit / End Visit menu options
            TryPatch(
                AccessTools.Method(typeof(InteractionManager), nameof(InteractionManager.ItemHasInteractions)),
                postfix: AccessTools.Method(typeof(DoorVisitPatches), nameof(DoorVisitPatches.OnItemHasInteractionsPostfix)),
                label: "InteractionManager.ItemHasInteractions");

            TryPatch(
                AccessTools.Method(typeof(InteractionManager), nameof(InteractionManager.GetItemInteractionGroup)),
                postfix: AccessTools.Method(typeof(DoorVisitPatches), nameof(DoorVisitPatches.OnGetItemInteractionGroupPostfix)),
                label: "InteractionManager.GetItemInteractionGroup");

            TryPatch(
                AccessTools.Method(typeof(UIInteractionsList), "RefreshList"),
                postfix: AccessTools.Method(typeof(DoorVisitPatches), nameof(DoorVisitPatches.OnRefreshListPostfix)),
                label: "UIInteractionsList.RefreshList");

            TryPatch(
                AccessTools.Method(typeof(UIInteractionsListItem), "Update"),
                prefix: AccessTools.Method(typeof(DoorVisitPatches), nameof(DoorVisitPatches.OnListItemUpdatePrefix)),
                label: "UIInteractionsListItem.Update");

            TryPatch(
                AccessTools.Method(typeof(UIInteractionsListItem), "OnListItemClicked"),
                prefix: AccessTools.Method(typeof(DoorVisitPatches), nameof(DoorVisitPatches.OnListItemClickedPrefix)),
                label: "UIInteractionsListItem.OnListItemClicked");

            TryPatch(
                AccessTools.Method(typeof(InteractionManager), nameof(InteractionManager.AddToInteractionQueueOfSelectedCharactersFromPlayerInput)),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnPlayerQueueInteraction)),
                label: "InteractionManager.AddToInteractionQueueOfSelectedCharactersFromPlayerInput");

            TryPatch(
                AccessTools.Method(typeof(InteractionManager), nameof(InteractionManager.AddToInteractionQueueOfCharacter)),
                prefix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnQueueInteractionForCharacter)),
                label: "InteractionManager.AddToInteractionQueueOfCharacter");

            TryPatch(
                AccessTools.Method(typeof(InjectInsideLotPositionToInteractionProcessor), nameof(InjectInsideLotPositionToInteractionProcessor.Process)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnInjectInsideLotPositionPostfix)),
                label: "InjectInsideLotPositionToInteractionProcessor.Process");

            TryPatch(
                AccessTools.Method(typeof(IsInOwnedLotEvaluator), nameof(IsInOwnedLotEvaluator.Evaluate)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnIsInOwnedLotEvaluate)),
                label: "IsInOwnedLotEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(CharacterInLotOwnedByCurrentHouseholdEvaluator), nameof(CharacterInLotOwnedByCurrentHouseholdEvaluator.Evaluate)),
                postfix: AccessTools.Method(typeof(OwnershipAndPrivacyPatches), nameof(OwnershipAndPrivacyPatches.OnCharacterInLotOwnedByCurrentHouseholdEvaluate)),
                label: "CharacterInLotOwnedByCurrentHouseholdEvaluator.Evaluate");

            // Phase 3: Build Mode constraints (structural walls, Side A/B painting, floors, items)
            TryPatch(
                AccessTools.Method(typeof(DeleteSegmentEvent), nameof(DeleteSegmentEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnDeleteSegmentPrefix)),
                label: "DeleteSegmentEvent.UpdateMessage");

            // NOTE: Do NOT patch/block DeleteSplitSegmentEvent.UpdateMessage!
            // MessageDeleteSplitSegment is only dispatched by SegmentManager.SplitSegmentInTwo/Three
            // AFTER the replacement sub-segments have already been created (e.g. when snapping an
            // interior partition wall to an owned boundary wall). Blocking it leaves overlapping
            // segments in the wall graph, breaking room polygon detection and deleting the floor.

            TryPatch(
                AccessTools.Method(typeof(ChangeSegmentHeightEvent), nameof(ChangeSegmentHeightEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnChangeSegmentHeightPrefix)),
                label: "ChangeSegmentHeightEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(ChangeSegmentThicknessEvent), nameof(ChangeSegmentThicknessEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnChangeSegmentThicknessPrefix)),
                label: "ChangeSegmentThicknessEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(ToggleWallSectionFenceEvent), nameof(ToggleWallSectionFenceEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnToggleWallSectionFencePrefix)),
                label: "ToggleWallSectionFenceEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(TurnSegmentIntoSeparatorEvent), nameof(TurnSegmentIntoSeparatorEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnTurnSegmentIntoSeparatorPrefix)),
                label: "TurnSegmentIntoSeparatorEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(StartMoveSegment), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnStartMoveSegmentPrefix)),
                label: "StartMoveSegment.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(StartRaiseSegment), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnStartRaiseSegmentPrefix)),
                label: "StartRaiseSegment.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UpdateSelect), "SelectSegment"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnSelectSegmentPrefix)),
                label: "UpdateSelect.SelectSegment");

            TryPatch(
                AccessTools.Method(typeof(UpdateSelectedSegmentUI), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateSelectedSegmentUIPrefix)),
                label: "UpdateSelectedSegmentUI.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(StartCreateSegment), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnStartCreateSegmentPrefix)),
                label: "StartCreateSegment.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(EndCreateSegment), "CompletePlaceSegment"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnCompletePlaceSegmentPrefix)),
                label: "EndCreateSegment.CompletePlaceSegment");

            TryPatch(
                AccessTools.Method(typeof(ZoneManager), nameof(ZoneManager.ClampInsideLots)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnClampInsideLotsPrefix)),
                label: "ZoneManager.ClampInsideLots");

            TryPatch(
                AccessTools.Method(typeof(ZoneManager), nameof(ZoneManager.GetNodeCursorLotPerimeterOfHousehold)),
                postfix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnGetNodeCursorLotPerimeterPostfix)),
                label: "ZoneManager.GetNodeCursorLotPerimeterOfHousehold");

            TryPatch(
                AccessTools.Method(typeof(ChangeSegmentSwatchEvent), nameof(ChangeSegmentSwatchEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnChangeSegmentSwatchPrefix)),
                label: "ChangeSegmentSwatchEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(ChangeSegmentSwatchPreviewEvent), nameof(ChangeSegmentSwatchPreviewEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnChangeSegmentSwatchPreviewPrefix)),
                label: "ChangeSegmentSwatchPreviewEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(ChangeWallSwatchEvent), nameof(ChangeWallSwatchEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnChangeWallSwatchPrefix)),
                label: "ChangeWallSwatchEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(UpdatePaintMode), "PaintWall"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnPaintWallPrefix)),
                label: "UpdatePaintMode.PaintWall");

            TryPatch(
                AccessTools.Method(typeof(ChangeFloorSwatchEvent), nameof(ChangeFloorSwatchEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnChangeFloorSwatchPrefix)),
                label: "ChangeFloorSwatchEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(DeleteFloorEvent), nameof(DeleteFloorEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnDeleteFloorPrefix)),
                label: "DeleteFloorEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(DuplicateFloorEvent), nameof(DuplicateFloorEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnDuplicateFloorPrefix)),
                label: "DuplicateFloorEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(UpdateSelectedPlatformUI), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateSelectedPlatformUIPrefix)),
                label: "UpdateSelectedPlatformUI.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UpdateSelectedPlatformUI), "OnRaisePlatform"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnSelectedPlatformActionPrefix)),
                label: "UpdateSelectedPlatformUI.OnRaisePlatform");

            TryPatch(
                AccessTools.Method(typeof(UpdateSelectedPlatformUI), "OnLowerPlatform"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnSelectedPlatformActionPrefix)),
                label: "UpdateSelectedPlatformUI.OnLowerPlatform");

            TryPatch(
                AccessTools.Method(typeof(UpdateSelectedPlatformUI), "OnDuplicatePlatform"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnSelectedPlatformActionPrefix)),
                label: "UpdateSelectedPlatformUI.OnDuplicatePlatform");

            TryPatch(
                AccessTools.Method(typeof(UpdateSelectedPlatformUI), "OnDeleteClicked"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnSelectedPlatformActionPrefix)),
                label: "UpdateSelectedPlatformUI.OnDeleteClicked");

            TryPatch(
                AccessTools.Method(typeof(StartMovePlatform), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnMoveOrNewPlatformPrefix)),
                label: "StartMovePlatform.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(StartNewPlatform), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnMoveOrNewPlatformPrefix)),
                label: "StartNewPlatform.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UpdateMovePlatformWidget), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnMoveOrNewPlatformPrefix)),
                label: "UpdateMovePlatformWidget.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UpdatePaintMode), "PaintFloor"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnPaintFloorOrCeilingPrefix)),
                label: "UpdatePaintMode.PaintFloor");

            TryPatch(
                AccessTools.Method(typeof(UpdatePaintMode), "PaintCeilings"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnPaintFloorOrCeilingPrefix)),
                label: "UpdatePaintMode.PaintCeilings");

            TryPatch(
                AccessTools.Method(typeof(UpdateDirtyPlatformMeshes), nameof(UpdateDirtyPlatformMeshes.Update)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateDirtyPlatformMeshesPrefix)),
                postfix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateDirtyPlatformMeshesPostfix)),
                label: "UpdateDirtyPlatformMeshes.Update");

            TryPatch(
                AccessTools.Method(typeof(CreateItemForPlacementEvent), nameof(CreateItemForPlacementEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnCreateItemForPlacementPrefix)),
                label: "CreateItemForPlacementEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(DeleteItemEvent), nameof(DeleteItemEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnDeleteItemPrefix)),
                label: "DeleteItemEvent.UpdateMessage");

            TryPatch(
                AccessTools.Method(typeof(StartMoveItem), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnStartMoveItemPrefix)),
                label: "StartMoveItem.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UpdateMoveItem), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateMoveItemPrefix)),
                postfix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateMoveItemPostfix)),
                label: "UpdateMoveItem.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UpdateHover), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateHoverPrefix)),
                label: "UpdateHover.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UpdateSelect), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateSelectPrefix)),
                label: "UpdateSelect.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UpdateDrawSelectionBox), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateDrawSelectionBoxPrefix)),
                label: "UpdateDrawSelectionBox.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(EndMoveItem), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnEndMoveItemPrefix)),
                label: "EndMoveItem.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UpdateCheckIfItemsAreInLots), nameof(UpdateCheckIfItemsAreInLots.UpdateForPlayer)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateCheckIfItemsAreInLotsPrefix)),
                postfix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateCheckIfItemsAreInLotsPostfix)),
                label: "UpdateCheckIfItemsAreInLots.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(ItemManager), nameof(ItemManager.CheckIfItemIsInLot)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnCheckIfItemIsInLotPrefix)),
                postfix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnCheckIfItemIsInLotPostfix)),
                label: "ItemManager.CheckIfItemIsInLot");

            TryPatch(
                AccessTools.Method(typeof(UpdateSelectedItemUI), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateSelectedItemUIPrefix)),
                label: "UpdateSelectedItemUI.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UpdateSelectedItemUI), "OnMoveClicked"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnSelectedItemActionPrefix)),
                label: "UpdateSelectedItemUI.OnMoveClicked");

            TryPatch(
                AccessTools.Method(typeof(UpdateSelectedItemUI), "OnDeleteClicked"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnSelectedItemActionPrefix)),
                label: "UpdateSelectedItemUI.OnDeleteClicked");

            TryPatch(
                AccessTools.Method(typeof(CreateItemMoveWidget), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnTransformSelectedItemPrefix)),
                label: "CreateItemMoveWidget.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(StartResizeItem), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnTransformSelectedItemPrefix)),
                label: "StartResizeItem.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(StartRotateItem), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnTransformSelectedItemPrefix)),
                label: "StartRotateItem.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(StartScaleItem), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnTransformSelectedItemPrefix)),
                label: "StartScaleItem.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UpdateBulldozerMode), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnUpdateBulldozerModePrefix)),
                label: "UpdateBulldozerMode.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(BulldozeLotEvent), nameof(BulldozeLotEvent.UpdateMessage)),
                prefix: AccessTools.Method(typeof(BuildModePatches), nameof(BuildModePatches.OnBulldozeLotPrefix)),
                label: "BulldozeLotEvent.UpdateMessage");

            // Phase 4: Mixed-use lots (commercial + residential) & periodic rent collection
            TryPatch(
                AccessTools.Method(typeof(IsLotOpenEvaluator), nameof(IsLotOpenEvaluator.Evaluate)),
                postfix: AccessTools.Method(typeof(MixedUseAndLeasePatches), nameof(MixedUseAndLeasePatches.OnIsLotOpenEvaluate)),
                label: "IsLotOpenEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(IsCurrentLotOpenEvaluator), nameof(IsCurrentLotOpenEvaluator.Evaluate)),
                postfix: AccessTools.Method(typeof(MixedUseAndLeasePatches), nameof(MixedUseAndLeasePatches.OnIsCurrentLotOpenEvaluate)),
                label: "IsCurrentLotOpenEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(CanLotBeVisitedEvaluator), nameof(CanLotBeVisitedEvaluator.Evaluate)),
                postfix: AccessTools.Method(typeof(MixedUseAndLeasePatches), nameof(MixedUseAndLeasePatches.OnCanLotBeVisitedEvaluate)),
                label: "CanLotBeVisitedEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(ItemIsOnLotTypeEvaluator), nameof(ItemIsOnLotTypeEvaluator.Evaluate)),
                postfix: AccessTools.Method(typeof(MixedUseAndLeasePatches), nameof(MixedUseAndLeasePatches.OnItemIsOnLotTypeEvaluate)),
                label: "ItemIsOnLotTypeEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(IsFrontDoorOfLotEvaluator), nameof(IsFrontDoorOfLotEvaluator.Evaluate)),
                postfix: AccessTools.Method(typeof(MixedUseAndLeasePatches), nameof(MixedUseAndLeasePatches.OnIsFrontDoorOfLotEvaluate)),
                label: "IsFrontDoorOfLotEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(ItemIsOnLotOfHouseholdEvaluator), nameof(ItemIsOnLotOfHouseholdEvaluator.Evaluate)),
                postfix: AccessTools.Method(typeof(MixedUseAndLeasePatches), nameof(MixedUseAndLeasePatches.OnItemIsOnLotOfHouseholdEvaluate)),
                label: "ItemIsOnLotOfHouseholdEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(IsFrontDoorOfCurrentHouseholdLotEvaluator), nameof(IsFrontDoorOfCurrentHouseholdLotEvaluator.Evaluate)),
                postfix: AccessTools.Method(typeof(MixedUseAndLeasePatches), nameof(MixedUseAndLeasePatches.OnIsFrontDoorOfCurrentHouseholdLotEvaluate)),
                label: "IsFrontDoorOfCurrentHouseholdLotEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(IsAtLotTypeEvaluator), nameof(IsAtLotTypeEvaluator.Evaluate)),
                postfix: AccessTools.Method(typeof(MixedUseAndLeasePatches), nameof(MixedUseAndLeasePatches.OnIsAtLotTypeEvaluate)),
                label: "IsAtLotTypeEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(AdvanceTime), nameof(AdvanceTime.Update)),
                postfix: AccessTools.Method(typeof(MixedUseAndLeasePatches), nameof(MixedUseAndLeasePatches.OnAdvanceTimeUpdate)),
                label: "AdvanceTime.Update");

            // Phase 6: Lot, Company & Rabbit-Hole Occupation Integrity
            TryPatch(
                AccessTools.Method(typeof(LotManager), nameof(LotManager.GetLotFromCompany)),
                prefix: AccessTools.Method(typeof(LotIntegrityPatches), nameof(LotIntegrityPatches.OnGetLotFromCompanyPrefix)),
                label: "LotManager.GetLotFromCompany");

            TryPatch(
                AccessTools.Method(typeof(LotManager), nameof(LotManager.GetFirstLotFromLotType)),
                prefix: AccessTools.Method(typeof(LotIntegrityPatches), nameof(LotIntegrityPatches.OnGetFirstLotFromLotTypePrefix)),
                label: "LotManager.GetFirstLotFromLotType");

            TryPatch(
                AccessTools.Method(typeof(LotPerimeterZoneObject), nameof(LotPerimeterZoneObject.GetLotTypeGUID)),
                postfix: AccessTools.Method(typeof(LotIntegrityPatches), nameof(LotIntegrityPatches.OnLotPerimeterGetLotTypeGuidPostfix)),
                label: "LotPerimeterZoneObject.GetLotTypeGUID");

            // Phase 7: Steam Workshop / Library Portable Blueprints & New Game Presets
            TryPatch(
                AccessTools.Method(typeof(LotManager), nameof(LotManager.SaveLotAsPremade)),
                prefix: AccessTools.Method(typeof(WorkshopBlueprintPatches), nameof(WorkshopBlueprintPatches.OnSaveLotAsPremadePrefix)),
                label: "LotManager.SaveLotAsPremade");

            TryPatch(
                AccessTools.Method(typeof(LotManager), nameof(LotManager.OverridePremadeLot)),
                prefix: AccessTools.Method(typeof(WorkshopBlueprintPatches), nameof(WorkshopBlueprintPatches.OnOverridePremadeLotPrefix)),
                label: "LotManager.OverridePremadeLot");

            TryPatch(
                AccessTools.Method(typeof(AssetLot), nameof(AssetLot.WriteMetaFileData)),
                postfix: AccessTools.Method(typeof(WorkshopBlueprintPatches), nameof(WorkshopBlueprintPatches.OnAssetLotWriteMetaFileDataPostfix)),
                label: "AssetLot.WriteMetaFileData");

            TryPatch(
                AccessTools.Method(typeof(AssetLot), nameof(AssetLot.ReadMetaFileLine)),
                postfix: AccessTools.Method(typeof(WorkshopBlueprintPatches), nameof(WorkshopBlueprintPatches.OnAssetLotReadMetaFileLinePostfix)),
                label: "AssetLot.ReadMetaFileLine");

            TryPatch(
                AccessTools.Method(typeof(LotManager), nameof(LotManager.LoadPremadeLot)),
                postfix: AccessTools.Method(typeof(WorkshopBlueprintPatches), nameof(WorkshopBlueprintPatches.OnLoadPremadeLotPostfix)),
                label: "LotManager.LoadPremadeLot");

            TryPatch(
                AccessTools.Method(typeof(EndMoveLot), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(WorkshopBlueprintPatches), nameof(WorkshopBlueprintPatches.OnEndMoveLotPrefix)),
                postfix: AccessTools.Method(typeof(WorkshopBlueprintPatches), nameof(WorkshopBlueprintPatches.OnEndMoveLotPostfix)),
                label: "EndMoveLot.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(CancelMoveLot), "UpdateForPlayer"),
                prefix: AccessTools.Method(typeof(WorkshopBlueprintPatches), nameof(WorkshopBlueprintPatches.OnCancelMoveLotPrefix)),
                postfix: AccessTools.Method(typeof(WorkshopBlueprintPatches), nameof(WorkshopBlueprintPatches.OnCancelMoveLotPostfix)),
                label: "CancelMoveLot.UpdateForPlayer");

            TryPatch(
                AccessTools.Method(typeof(UIPremadeLotSelection), nameof(UIPremadeLotSelection.OnItemSelected)),
                postfix: AccessTools.Method(typeof(WorkshopBlueprintPatches), nameof(WorkshopBlueprintPatches.OnPremadeLotSelectionItemSelectedPostfix)),
                label: "UIPremadeLotSelection.OnItemSelected");

            TryPatch(
                AccessTools.Method(typeof(UIPremadeLotSelection), "ResetUIElements"),
                postfix: AccessTools.Method(typeof(WorkshopBlueprintPatches), nameof(WorkshopBlueprintPatches.OnPremadeLotSelectionResetUIElementsPostfix)),
                label: "UIPremadeLotSelection.ResetUIElements");

            // Phase 8: Unit-Scoped Valuation, Bills & Life Goals / Lot Item Evaluators
            TryPatch(
                AccessTools.Method(typeof(CharacterOwnsLotOfValueEvaluator), nameof(CharacterOwnsLotOfValueEvaluator.EvaluateSince)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnCharacterOwnsLotOfValueEvaluateSince)),
                label: "CharacterOwnsLotOfValueEvaluator.EvaluateSince");

            TryPatch(
                AccessTools.Method(typeof(LotValueScoreMultiplierEvaluator), nameof(LotValueScoreMultiplierEvaluator.EvaluateFloat)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnLotValueScoreMultiplierEvaluateFloat)),
                label: "LotValueScoreMultiplierEvaluator.EvaluateFloat");

            TryPatch(
                AccessTools.Method(typeof(TotalValueOfItemsWithTagEvaluator), nameof(TotalValueOfItemsWithTagEvaluator.Evaluate)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnTotalValueOfItemsWithTagEvaluate)),
                label: "TotalValueOfItemsWithTagEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(HasANumberOfItemsInLotWithValueEvaluator), nameof(HasANumberOfItemsInLotWithValueEvaluator.Evaluate)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnHasANumberOfItemsInLotWithValueEvaluate)),
                label: "HasANumberOfItemsInLotWithValueEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(HasANumberOfItemsInLotWithValueEvaluator), nameof(HasANumberOfItemsInLotWithValueEvaluator.EvaluateSince)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnHasANumberOfItemsInLotWithValueEvaluateSince)),
                label: "HasANumberOfItemsInLotWithValueEvaluator.EvaluateSince");

            TryPatch(
                AccessTools.Method(typeof(HasANumberOfItemsInLotEvaluator), nameof(HasANumberOfItemsInLotEvaluator.EvaluateSince)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnHasANumberOfItemsInLotEvaluateSince)),
                label: "HasANumberOfItemsInLotEvaluator.EvaluateSince");

            TryPatch(
                AccessTools.Method(typeof(HasItemInLotsEvaluator), nameof(HasItemInLotsEvaluator.Evaluate)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnHasItemInLotsEvaluate)),
                label: "HasItemInLotsEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(HasItemWithTagInLotsEvaluator), nameof(HasItemWithTagInLotsEvaluator.Evaluate)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnHasItemWithTagInLotsEvaluate)),
                label: "HasItemWithTagInLotsEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(HasItemsInLotsMadeBySelfEvaluator), nameof(HasItemsInLotsMadeBySelfEvaluator.Evaluate)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnHasItemsInLotsMadeBySelfEvaluate)),
                label: "HasItemsInLotsMadeBySelfEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(HasItemsInLotsMadeBySelfEvaluator), nameof(HasItemsInLotsMadeBySelfEvaluator.EvaluateSince)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnHasItemsInLotsMadeBySelfEvaluateSince)),
                label: "HasItemsInLotsMadeBySelfEvaluator.EvaluateSince");

            TryPatch(
                AccessTools.Method(typeof(LotHasBrokenItemOfTagEvaluator), nameof(LotHasBrokenItemOfTagEvaluator.Evaluate)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnLotHasBrokenItemOfTagEvaluate)),
                label: "LotHasBrokenItemOfTagEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(LotHasItemWithStateEvaluator), nameof(LotHasItemWithStateEvaluator.Evaluate)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnLotHasItemWithStateEvaluate)),
                label: "LotHasItemWithStateEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(LotHasItemOfTagWithStateEvaluator), nameof(LotHasItemOfTagWithStateEvaluator.Evaluate)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnLotHasItemOfTagWithStateEvaluate)),
                label: "LotHasItemOfTagWithStateEvaluator.Evaluate");

            TryPatch(
                AccessTools.Method(typeof(LotHasAtLeastOneItemOnFireEvaluator), nameof(LotHasAtLeastOneItemOnFireEvaluator.Evaluate)),
                prefix: AccessTools.Method(typeof(UnitValuationAndGoalsPatches), nameof(UnitValuationAndGoalsPatches.OnLotHasAtLeastOneItemOnFireEvaluate)),
                label: "LotHasAtLeastOneItemOnFireEvaluator.Evaluate");

            Plugin.Log.LogInfo(
                $"[Harmony] Patch summary: {report.TotalApplied} applied " +
                $"(Core: {report.CoreApplied}, Optional: {report.OptionalApplied}), " +
                $"{report.TotalFailed} failed " +
                $"(Core: {report.FailedCorePatches.Count}, Optional: {report.FailedOptionalPatches.Count}).");
            return report;
        }
    }
}
