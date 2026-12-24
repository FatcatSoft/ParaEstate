using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ParaEstate.Services;
using UnityEngine;
using UnityEngine.UI;

namespace ParaEstate.Patches
{
    /// <summary>
    /// Marker component attached to cloned UIInteractionsListItem instances created for
    /// multi-property door Visit / End Visit menu options.
    /// </summary>
    internal sealed class DoorVisitListItemMarker : MonoBehaviour
    {
        public bool Active;
        public DoorVisitOption? Option;
        public UIInteractionsList? OwnerList;
        public int PlayerIndex;
        public ulong[]? SelectedCharacterGuids;
        public string LastAppliedLabel = string.Empty;
        public bool LastAppliedDisabled;
        public bool LastAppliedSeparator;
    }

    /// <summary>
    /// Attached lazily to a UIInteractionsList to manage cloned native UIInteractionsListItem
    /// buttons outside UIList.CurrentItems so UIList's per-frame pooling never flickers hover/click state.
    /// </summary>
    internal sealed class DoorVisitMenuExtension : MonoBehaviour
    {
        private readonly List<UIInteractionsListItem> _customItems = new();
        private int _lastVisibleCount;

        public int VisibleCount => _lastVisibleCount;

        public bool Sync(
            UIInteractionsList list,
            ItemObjectRoot? itemRoot,
            List<DoorVisitOption>? options,
            int vanillaItemCount,
            int playerIndex,
            ulong[]? selectedGuids)
        {
            int desiredCount = options?.Count ?? 0;
            bool layoutChanged = desiredCount != _lastVisibleCount;

            if (desiredCount == 0)
            {
                HideAll();
                return layoutChanged;
            }

            var uiList = list.UIListInteractionItems;
            if (uiList == null || uiList.ItemModel == null)
            {
                HideAll();
                return layoutChanged;
            }

            Transform container = uiList.ItemContainerParent != null
                ? uiList.ItemContainerParent
                : uiList.transform;

            // Ensure we have enough cloned native items.
            while (_customItems.Count < desiredCount)
            {
                var cloneObj = Instantiate(uiList.ItemModel.gameObject, container);
                cloneObj.name = $"ParaEstate_DoorVisitItem_{_customItems.Count}";
                var listItem = cloneObj.GetComponent<UIInteractionsListItem>();
                if (listItem == null)
                {
                    Destroy(cloneObj);
                    break;
                }

                // UIListItemBase.OnClick returns early if ParentUIList is null.
                listItem.ParentUIList = uiList;

                var marker = cloneObj.GetComponent<DoorVisitListItemMarker>() ?? cloneObj.AddComponent<DoorVisitListItemMarker>();
                marker.Active = true;
                _customItems.Add(listItem);
                layoutChanged = true;
            }

            int actualVisible = Math.Min(desiredCount, _customItems.Count);
            for (int i = 0; i < _customItems.Count; i++)
            {
                var item = _customItems[i];
                if (item == null)
                    continue;

                if (i >= actualVisible)
                {
                    if (item.gameObject.activeSelf)
                    {
                        item.gameObject.SetActive(false);
                        layoutChanged = true;
                    }
                    continue;
                }

                var opt = options![i];
                bool isFirstInMenu = vanillaItemCount == 0 && i == 0;
                bool showSeparator = !isFirstInMenu;
                string label = FormatOptionLabel(opt);

                var marker = item.GetComponent<DoorVisitListItemMarker>() ?? item.gameObject.AddComponent<DoorVisitListItemMarker>();
                marker.Active = true;
                marker.Option = opt;
                marker.OwnerList = list;
                marker.PlayerIndex = playerIndex;
                marker.SelectedCharacterGuids = selectedGuids;

                if (!item.gameObject.activeSelf)
                {
                    item.gameObject.SetActive(true);
                    layoutChanged = true;
                }

                // Keep our custom items positioned cleanly right after vanilla items.
                item.transform.SetAsLastSibling();

                // Update internal references so hover/tooltip work seamlessly.
                DoorVisitPatches.SetListItemInternalRefs(item, list, itemRoot, opt.IsDisabled);

                bool stateChanged =
                    marker.LastAppliedLabel != label ||
                    marker.LastAppliedDisabled != opt.IsDisabled ||
                    marker.LastAppliedSeparator != showSeparator;

                if (stateChanged || layoutChanged)
                {
                    marker.LastAppliedLabel = label;
                    marker.LastAppliedDisabled = opt.IsDisabled;
                    marker.LastAppliedSeparator = showSeparator;

                    item.IsOn = false;
                    item.Interactable = !opt.IsDisabled;

                    if (item.LabelInteractionUnitName != null)
                        item.LabelInteractionUnitName.ForceTextOverride(label);

                    if (item.Tooltip != null)
                    {
                        item.Tooltip.TranslationKeyOfTextToShow = string.Empty;
                        item.Tooltip.TextToShow = opt.IsDisabled
                            ? Loc.T("visit.nobody_home_tooltip", opt.HostHouseholdName)
                            : string.Empty;
                    }

                    if (item.CooldownPanel != null)
                        item.CooldownPanel.SetActive(false);
                    if (item.CostPanel != null)
                        item.CostPanel.SetActive(false);
                    if (item.ImageIcon != null)
                        item.ImageIcon.gameObject.SetActive(false);
                    if (item.ImageHasChildInteractionsIndicator != null)
                        item.ImageHasChildInteractionsIndicator.gameObject.SetActive(false);
                    if (item.ImageTopSeperatorLine != null)
                        item.ImageTopSeperatorLine.gameObject.SetActive(showSeparator);
                    if (item.ButtonPinInteraction != null)
                        item.ButtonPinInteraction.gameObject.SetActive(false);
                    if (item.ParaButtonAnimationShowPinInteractionOnHover != null)
                        item.ParaButtonAnimationShowPinInteractionOnHover.enabled = false;
                    if (item.UIInteractionSuccessRate != null)
                        item.UIInteractionSuccessRate.Hide();
                }
            }

            SetVisibleCount(actualVisible);
            return layoutChanged;
        }

        public void HideAll()
        {
            for (int i = 0; i < _customItems.Count; i++)
            {
                if (_customItems[i] != null && _customItems[i].gameObject.activeSelf)
                    _customItems[i].gameObject.SetActive(false);
            }

            SetVisibleCount(0);
        }

        private void OnDisable()
        {
            SetVisibleCount(0);
        }

        private void OnDestroy()
        {
            SetVisibleCount(0);
        }

        private void SetVisibleCount(int newCount)
        {
            if (newCount == _lastVisibleCount)
                return;

            DoorVisitPatches.AdjustActiveCustomItemCount(newCount - _lastVisibleCount);
            _lastVisibleCount = newCount;
        }

        private static string FormatOptionLabel(DoorVisitOption opt)
        {
            if (opt.ActionKind == DoorVisitActionKind.EndVisit)
            {
                return opt.IsCondoEntrance
                    ? Loc.T("visit.menu_end_condo", opt.HostHouseholdName, opt.UnitDisplayName)
                    : Loc.T("visit.menu_end", opt.HostHouseholdName);
            }

            if (opt.IsDisabled)
            {
                return opt.IsCondoEntrance
                    ? Loc.T("visit.menu_visit_nobody_home_condo", opt.HostHouseholdName, opt.UnitDisplayName)
                    : Loc.T("visit.menu_visit_nobody_home", opt.HostHouseholdName);
            }

            return opt.IsCondoEntrance
                ? Loc.T("visit.menu_visit_condo", opt.HostHouseholdName, opt.UnitDisplayName)
                : Loc.T("visit.menu_visit", opt.HostHouseholdName);
        }
    }

    /// <summary>
    /// Harmony patches that expose "Visit [Household]" and "End Visit" options in the native
    /// UIInteractions pie/list menu when clicking condo entrance doors or residential apartment doors.
    /// </summary>
    internal static class DoorVisitPatches
    {
        private static readonly AccessTools.FieldRef<UIInteractionsListItem, UIInteractionsList?>? ListItemOwnerRef =
            CreateFieldRef<UIInteractionsList?>("_uiInteractionsList");
        private static readonly AccessTools.FieldRef<UIInteractionsListItem, ItemObjectRoot?>? ListItemRootRef =
            CreateFieldRef<ItemObjectRoot?>("_rootObject");
        private static readonly AccessTools.FieldRef<UIInteractionsListItem, bool>? ListItemGreyedOutRef =
            CreateFieldRef<bool>("_isGreyedOut");

        private static int _activeCustomDoorItemCount;

        private static AccessTools.FieldRef<UIInteractionsListItem, T>? CreateFieldRef<T>(string fieldName)
        {
            try
            {
                return AccessTools.FieldRefAccess<UIInteractionsListItem, T>(fieldName);
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose($"DoorVisitPatches.CreateFieldRef({fieldName})", ex);
                return null;
            }
        }

        internal static void AdjustActiveCustomItemCount(int delta)
        {
            int prev = _activeCustomDoorItemCount;
            _activeCustomDoorItemCount += delta;
            if (_activeCustomDoorItemCount < 0)
                _activeCustomDoorItemCount = 0;

            if ((prev == 0) != (_activeCustomDoorItemCount == 0))
                Plugin.LogVerboseInfo($"[DoorVisit] Active custom door menu items: {prev} -> {_activeCustomDoorItemCount}");
        }

        private static Setting.InteractionGroup? _emptyFallbackGroup;

        private static Setting.InteractionGroup GetEmptyFallbackGroup()
        {
            if (_emptyFallbackGroup == null)
            {
                _emptyFallbackGroup = new Setting.InteractionGroup
                {
                    GUID = 0,
                    DisplayName = string.Empty,
                    ChildrenInteractionAndGroups = Array.Empty<Setting.InteractionGroupItem>()
                };
            }

            return _emptyFallbackGroup;
        }

        internal static void SetListItemInternalRefs(
            UIInteractionsListItem item,
            UIInteractionsList list,
            ItemObjectRoot? root,
            bool isGreyedOut)
        {
            if (ListItemOwnerRef != null) ListItemOwnerRef(item) = list;
            if (ListItemRootRef != null) ListItemRootRef(item) = root;
            if (ListItemGreyedOutRef != null) ListItemGreyedOutRef(item) = isGreyedOut;
        }

        internal static List<AssetCharacter> GetSelectedCharactersForPlayer(int playerIndex)
        {
            var result = new List<AssetCharacter>();
            var charMgr = CharacterManager.Instance;
            if (charMgr == null)
                return result;

            var players = PlayerManager.Instance?.Players;
            if (players != null && playerIndex >= 0 && playerIndex < players.Count)
            {
                var guids = players[playerIndex]?.SelectedCharactersGUID;
                if (guids != null && guids.Count > 0)
                {
                    for (int i = 0; i < guids.Count; i++)
                    {
                        var ch = charMgr.GetCharacterByGUID(guids[i]);
                        if (ch != null)
                            result.Add(ch);
                    }

                    if (result.Count > 0)
                        return result;
                }
            }

            // Fallback: check current household characters marked as selected.
            var hhChars = HouseholdManager.Instance?.GetCharacterAssetsInCurrentHousehold();
            if (hhChars != null)
            {
                for (int i = 0; i < hhChars.Count; i++)
                {
                    var ch = hhChars[i];
                    if (ch != null && ch.GetSelectingPlayer() >= 0)
                        result.Add(ch);
                }
            }

            return result;
        }

        internal static List<AssetCharacter> ResolveCharactersFromGuids(ulong[]? guids, int fallbackPlayerIndex)
        {
            var result = new List<AssetCharacter>();
            var charMgr = CharacterManager.Instance;
            if (charMgr != null && guids != null && guids.Length > 0)
            {
                for (int i = 0; i < guids.Length; i++)
                {
                    var ch = charMgr.GetCharacterByGUID(guids[i]);
                    if (ch != null)
                        result.Add(ch);
                }
            }

            if (result.Count == 0)
                return GetSelectedCharactersForPlayer(fallbackPlayerIndex);

            return result;
        }

        /// <summary>
        /// Postfix on InteractionManager.ItemHasInteractions:
        /// Allows condo entrance doors and apartment doors to open UIInteractions even when
        /// vanilla has no interactions on that door.
        /// </summary>
        internal static void OnItemHasInteractionsPostfix(ItemObjectRoot item, int playerIndex, ref bool __result)
        {
            if (__result || item == null || !Plugin.AccessControl.CouldBeVisitDoor(item))
                return;

            var selected = GetSelectedCharactersForPlayer(playerIndex);
            if (selected.Count == 0)
                return;

            if (Plugin.AccessControl.TryGetDoorVisitOptions(item, selected, out _))
            {
                __result = true;
            }
        }

        /// <summary>
        /// Postfix on InteractionManager.GetItemInteractionGroup:
        /// Provides a safe empty InteractionGroup when a door has no vanilla interaction group
        /// but does have Visit / End Visit options.
        /// </summary>
        internal static void OnGetItemInteractionGroupPostfix(ItemObjectRoot item, ref Setting.InteractionGroup? __result)
        {
            if (__result != null || item == null || !Plugin.AccessControl.CouldBeVisitDoor(item))
                return;

            var selected = GetSelectedCharactersForPlayer(0);
            if (selected.Count == 0)
                return;

            if (Plugin.AccessControl.TryGetDoorVisitOptions(item, selected, out _))
            {
                __result = GetEmptyFallbackGroup();
            }
        }

        /// <summary>
        /// Postfix on UIInteractionsList.RefreshList:
        /// Appends native-styled "Visit [Household]" / "End Visit" buttons for condo and apartment doors.
        /// </summary>
        internal static void OnRefreshListPostfix(
            UIInteractionsList __instance,
            bool ____isRoot,
            ItemObjectRoot? ____itemRoot,
            ulong[]? ____selectedCharactersGUID,
            int ____playerIndex,
            int ____currentNumberOfItems)
        {
            if (__instance == null)
                return;

            var ext = __instance.GetComponent<DoorVisitMenuExtension>();

            if (!____isRoot || ____itemRoot == null)
            {
                ext?.HideAll();
                return;
            }

            var selected = ResolveCharactersFromGuids(____selectedCharactersGUID, ____playerIndex);
            if (!Plugin.AccessControl.TryGetDoorVisitOptions(____itemRoot, selected, out var options) || options.Count == 0)
            {
                ext?.HideAll();
                return;
            }

            // Respect the interaction menu's search filter if the user typed in it.
            string? searchTerms = __instance.UIInteractions?.HasSearchTerms == true
                ? __instance.UIInteractions.CurrentSearchTerms?.Trim()
                : null;

            if (!string.IsNullOrEmpty(searchTerms))
            {
                options.RemoveAll(opt =>
                    opt.HostHouseholdName.IndexOf(searchTerms, StringComparison.OrdinalIgnoreCase) < 0 &&
                    opt.UnitDisplayName.IndexOf(searchTerms, StringComparison.OrdinalIgnoreCase) < 0);
            }

            ext ??= __instance.gameObject.AddComponent<DoorVisitMenuExtension>();
            bool layoutChanged = ext.Sync(__instance, ____itemRoot, options, ____currentNumberOfItems, ____playerIndex, ____selectedCharactersGUID);

            if (ext.VisibleCount > 0 && __instance.LabelNoSearchResultsFound != null && __instance.LabelNoSearchResultsFound.activeSelf)
            {
                __instance.LabelNoSearchResultsFound.SetActive(false);
                layoutChanged = true;
            }

            if (layoutChanged && __instance.RectTransformOfLayoutToRebuildForContentSizeFitter != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(__instance.RectTransformOfLayoutToRebuildForContentSizeFitter);
            }
        }

        /// <summary>
        /// Prefix on UIInteractionsListItem.Update:
        /// Prevents vanilla Update() from reading a null InteractionGroupItem on our custom door items.
        /// </summary>
        internal static bool OnListItemUpdatePrefix(UIInteractionsListItem __instance)
        {
            if (_activeCustomDoorItemCount <= 0 || __instance == null)
                return true;

            if (__instance.TryGetComponent<DoorVisitListItemMarker>(out var marker) && marker.Active)
            {
                if (__instance.ButtonPinInteraction != null && __instance.ButtonPinInteraction.gameObject.activeSelf)
                    __instance.ButtonPinInteraction.gameObject.SetActive(false);
                return false;
            }

            return true;
        }

        /// <summary>
        /// Prefix on UIInteractionsListItem.OnListItemClicked:
        /// Executes the Visit / End Visit action and closes UIInteractions.
        /// </summary>
        internal static bool OnListItemClickedPrefix(UIInteractionsListItem __instance)
        {
            if (_activeCustomDoorItemCount <= 0 || __instance == null)
                return true;

            if (!__instance.TryGetComponent<DoorVisitListItemMarker>(out var marker) || !marker.Active)
                return true;

            if (marker.Option != null && !marker.Option.IsDisabled)
            {
                var selected = ResolveCharactersFromGuids(marker.SelectedCharacterGuids, marker.PlayerIndex);
                Plugin.AccessControl.ExecuteDoorVisitOption(marker.Option, selected, marker.PlayerIndex);
                marker.OwnerList?.UIInteractions?.Hide();
            }

            return false;
        }
    }
}
