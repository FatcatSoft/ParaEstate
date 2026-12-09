using System.Collections.Generic;
using System.Linq;
using ParaEstate.Models;
using ParaEstate.Services;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ParaEstate.UI
{
    /// <summary>
    /// Replaces the old floating side-panel with an integrated native uGUI view directly inside UILotInfo:
    /// - On vanilla lots: leaves UILotInfo untouched, adding only a "Split into Property Units" button when owned by the player.
    /// - On multi-property lots: replaces single-owner sections inside UILotInfo with a scrollable list of all units,
    ///   complete with m², room/bedroom/bathroom counts, ownership/lease/business status, Town-Op protection,
    ///   and contextual Buy / Rent / Move Out / Manage actions.
    /// </summary>
    public static partial class LotInfoNativePanel
    {
        private const string IntegratedContainerName = "ParaEstate_IntegratedLotBody";
        private const string VanillaSplitBtnName = "ParaEstate_SplitLotBtn";
        private const string VanillaCompaniesBannerName = "ParaEstate_VanillaCompaniesBanner";
        private const float MultiPropertyCardWidth = 490f;

        private static readonly Dictionary<int, float> OriginalRectWidths = new();
        private static readonly Dictionary<int, float> OriginalLayoutPrefWidths = new();
        private static readonly Dictionary<int, bool> OriginalHouseholdLabelActive = new();
        private static readonly Dictionary<int, float> OriginalNotifContainerPosX = new();

        public static void RefreshNativeUI(UILotInfo? lotInfo)
        {
            if (lotInfo == null)
                return;

            NativeUIStyles.HarvestFromLotInfo(lotInfo);
            Plugin.LotIntegrity.EnableCommercialLotPurchasing();

            ulong rawLotGuid = lotInfo.GetLotGUID();
            ulong lotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(rawLotGuid);
            if (lotGuid == 0)
                return;

            Plugin.SaveService.EnsureLoadedFromCurrentGame();
            Plugin.ZoneRegistry.RefreshLot(lotGuid);

            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;

            bool isMultiProperty = Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out var lotData)
                && lotData != null
                && lotData.IsMultiPropertyEnabled;

            CleanupLegacySidePanel(lotInfo);

            if (!isMultiProperty || lotData == null)
            {
                RestoreVanillaCardSizingAndHeader(lotInfo);
                HideIntegratedMultiPropertyBody(lotInfo);
                RefreshVanillaOwnerSplitButton(lotInfo, lotGuid, currentHh);
                SyncNotificationsPosition(lotInfo, isVisible: true);
                return;
            }

            HideVanillaSplitButton(lotInfo);
            ApplyMultiPropertyCardWidth(lotInfo);
            ConfigureVanillaElementsForMultiProperty(lotInfo, lotData, lotGuid, currentHh);

            var bodyRoot = GetOrCreateIntegratedBody(lotInfo, out bool usesParentLayout);
            if (bodyRoot == null)
                return;

            bodyRoot.gameObject.SetActive(true);
            NativeUIStyles.ClearChildren(bodyRoot);

            BuildIntegratedMultiPropertyContent(bodyRoot, lotInfo, lotData, currentHh);

            Canvas.ForceUpdateCanvases();
            if (bodyRoot is RectTransform bodyRt)
                LayoutRebuilder.ForceRebuildLayoutImmediate(bodyRt);
            if (usesParentLayout && bodyRoot.parent is RectTransform parentRt)
                LayoutRebuilder.ForceRebuildLayoutImmediate(parentRt);
            if (lotInfo.Content != null && lotInfo.Content.transform is RectTransform contentRt)
                LayoutRebuilder.ForceRebuildLayoutImmediate(contentRt);

            SyncNotificationsPosition(lotInfo, isVisible: true);
        }

        public static void OnLotInfoHidden(UILotInfo? lotInfo)
        {
            if (lotInfo == null)
                return;

            RestoreVanillaCardSizingAndHeader(lotInfo);
            HideIntegratedMultiPropertyBody(lotInfo);
            HideVanillaSplitButton(lotInfo);
            SyncNotificationsPosition(lotInfo, isVisible: false);
        }

        /// <summary>
        /// Shifts Paralives' top-right side notifications to the left of UILotInfo while UILotInfo is visible
        /// so toast notifications are never hidden behind the LotInfo card.
        /// </summary>
        public static void SyncNotificationsPosition(UILotInfo? lotInfo = null, bool? isVisible = null)
        {
            try
            {
                if (global::UI.Instance == null)
                    return;

                var uiNotif = global::UI.GetOrNull<UINotifications>(0, false);
                if (uiNotif == null)
                    return;

                lotInfo ??= global::UI.GetOrNull<UILotInfo>(0, false);
                bool lotInfoOpen = isVisible ?? (lotInfo != null && lotInfo.IsVisible);

                RectTransform? sideContainer = uiNotif.NotificationItemModel != null
                    ? uiNotif.NotificationItemModel.transform.parent as RectTransform
                    : null;

                if (sideContainer == null)
                    return;

                int id = sideContainer.GetInstanceID();
                if (!OriginalNotifContainerPosX.TryGetValue(id, out float origX))
                {
                    origX = sideContainer.anchoredPosition.x;
                    OriginalNotifContainerPosX[id] = origX;
                }

                if (lotInfoOpen && lotInfo != null)
                {
                    float cardW = MeasureCardOuterWidth(lotInfo);
                    float shiftLeft = Mathf.Max(380f, cardW) + 20f;
                    sideContainer.anchoredPosition = new Vector2(origX - shiftLeft, sideContainer.anchoredPosition.y);
                    uiNotif.transform.SetAsLastSibling();
                }
                else
                {
                    sideContainer.anchoredPosition = new Vector2(origX, sideContainer.anchoredPosition.y);
                }
            }
            catch (System.Exception ex)
            {
                // Ignore if UI hierarchy is not ready.
                Plugin.LogVerbose("LotInfoNativePanel", ex);
            }
        }

        private static float MeasureCardOuterWidth(UILotInfo lotInfo)
        {
            float best = 0f;
            void TryRect(Transform? t)
            {
                if (t is RectTransform rt)
                {
                    float w = rt.rect.width > 0f ? rt.rect.width : rt.sizeDelta.x;
                    if (w > 220f && w < 680f && w > best)
                        best = w;
                }
            }

            Transform? parent = ResolveCardLayoutParent(lotInfo, out _);
            TryRect(parent);
            TryRect(lotInfo.Content?.transform);
            TryRect(lotInfo.LotThumbnail?.transform);
            return best > 0f ? best : 380f;
        }

        private static void ApplyMultiPropertyCardWidth(UILotInfo lotInfo)
        {
            Transform? parent = ResolveCardLayoutParent(lotInfo, out _);
            WidenTransformIfNarrow(parent, MultiPropertyCardWidth);

            if (lotInfo.Content != null && lotInfo.Content.transform != parent)
            {
                WidenTransformIfNarrow(lotInfo.Content.transform, MultiPropertyCardWidth);
            }

            // Also widen parent's parent if it's a tight wrapper card inside lotInfo.
            if (parent != null && parent.parent != null && parent.parent != lotInfo.transform)
            {
                WidenTransformIfNarrow(parent.parent, MultiPropertyCardWidth);
            }
        }

        private static void WidenTransformIfNarrow(Transform? t, float targetWidth)
        {
            if (t is not RectTransform rt)
                return;

            // Only widen fixed-width card containers (avoid stretching full-screen root canvases).
            float curW = rt.rect.width > 0f ? rt.rect.width : rt.sizeDelta.x;
            if (curW < 220f || curW > 640f)
                return;

            int id = rt.GetInstanceID();
            if (!OriginalRectWidths.ContainsKey(id))
                OriginalRectWidths[id] = rt.sizeDelta.x;

            if (Mathf.Approximately(rt.anchorMin.x, rt.anchorMax.x))
            {
                rt.sizeDelta = new Vector2(Mathf.Max(targetWidth, OriginalRectWidths[id]), rt.sizeDelta.y);
            }

            var le = rt.GetComponent<LayoutElement>();
            if (le != null && le.preferredWidth > 0f)
            {
                if (!OriginalLayoutPrefWidths.ContainsKey(id))
                    OriginalLayoutPrefWidths[id] = le.preferredWidth;
                le.preferredWidth = Mathf.Max(targetWidth, OriginalLayoutPrefWidths[id]);
            }
        }

        private static void RestoreVanillaCardSizingAndHeader(UILotInfo lotInfo)
        {
            Transform? parent = ResolveCardLayoutParent(lotInfo, out _);
            RestoreTransformWidth(parent);
            if (lotInfo.Content != null && lotInfo.Content.transform != parent)
                RestoreTransformWidth(lotInfo.Content.transform);
            if (parent != null && parent.parent != null && parent.parent != lotInfo.transform)
                RestoreTransformWidth(parent.parent);

            if (lotInfo.LotHouseholdNameLabel != null)
            {
                int id = lotInfo.LotHouseholdNameLabel.GetInstanceID();
                if (OriginalHouseholdLabelActive.TryGetValue(id, out bool wasActive))
                {
                    lotInfo.LotHouseholdNameLabel.gameObject.SetActive(wasActive);
                }
            }
        }

        private static void RestoreTransformWidth(Transform? t)
        {
            if (t is not RectTransform rt)
                return;

            int id = rt.GetInstanceID();
            if (OriginalRectWidths.TryGetValue(id, out float origW) &&
                Mathf.Approximately(rt.anchorMin.x, rt.anchorMax.x))
            {
                rt.sizeDelta = new Vector2(origW, rt.sizeDelta.y);
            }

            var le = rt.GetComponent<LayoutElement>();
            if (le != null && OriginalLayoutPrefWidths.TryGetValue(id, out float origPref))
            {
                le.preferredWidth = origPref;
            }
        }

        private static void CleanupLegacySidePanel(UILotInfo lotInfo)
        {
            var legacy = lotInfo.transform.Find("ParaEstate_LotUnitsPanel");
            if (legacy != null)
            {
                legacy.gameObject.SetActive(false);
                Object.Destroy(legacy.gameObject);
            }
        }

        private static void RefreshVanillaOwnerSplitButton(UILotInfo lotInfo, ulong lotGuid, ulong currentHh)
        {
            bool ownsVanillaLot = currentHh != 0 && Plugin.Ownership.DoesHouseholdOwnVanillaLot(lotGuid, currentHh);
            var companies = Plugin.LotIntegrity.GetLotCompanySummary(lotGuid);

            Transform? hostParent = ResolveCardLayoutParent(lotInfo, out bool hasVerticalLayout);
            if (hostParent == null)
                return;

            float targetWidth = MeasureCardInnerWidth(lotInfo, hostParent);

            // 1. Standalone company banner on ANY vanilla lot with companies (owned or unowned),
            //    placed right above BuyButton when unowned so the player immediately sees which company is hosted there.
            Transform? existingBanner = hostParent.Find(VanillaCompaniesBannerName);
            if (companies.Count > 0)
            {
                if (existingBanner != null)
                {
                    existingBanner.gameObject.SetActive(true);
                    NativeUIStyles.ClearChildren(existingBanner);
                    ApplyFixedCardWidth(existingBanner.gameObject, targetWidth);
                }
                else
                {
                    var bannerGo = new GameObject(VanillaCompaniesBannerName, typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter), typeof(LayoutElement));
                    bannerGo.transform.SetParent(hostParent, false);
                    var bvl = bannerGo.GetComponent<VerticalLayoutGroup>();
                    bvl.padding = new RectOffset(8, 8, 2, 2);
                    bvl.childControlWidth = true;
                    bvl.childControlHeight = true;
                    bvl.childForceExpandWidth = true;
                    bvl.childForceExpandHeight = false;

                    var bfitter = bannerGo.GetComponent<ContentSizeFitter>();
                    bfitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                    bfitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

                    ApplyFixedCardWidth(bannerGo, targetWidth);
                    existingBanner = bannerGo.transform;
                }

                if (hasVerticalLayout)
                {
                    if (!ownsVanillaLot && lotInfo.AvailableToBuyContainer != null && lotInfo.AvailableToBuyContainer.transform.parent == hostParent)
                    {
                        existingBanner.SetSiblingIndex(lotInfo.AvailableToBuyContainer.transform.GetSiblingIndex());
                    }
                    else if (lotInfo.PanelSmallButtons != null && lotInfo.PanelSmallButtons.transform.parent == hostParent)
                    {
                        existingBanner.SetSiblingIndex(lotInfo.PanelSmallButtons.transform.GetSiblingIndex());
                    }
                }

                string companyList = string.Join(", ", companies.Select(c =>
                    Loc.T("integrity.company_user_tag", c.DisplayName, c.EmployeeCount)));
                var compBox = NativeUIStyles.CreateBox(existingBanner, "VanillaCompaniesBadge", NativeUIStyles.HeaderBgColor, 0f);
                var cvl = compBox.AddComponent<VerticalLayoutGroup>();
                cvl.padding = new RectOffset(8, 8, 6, 6);
                cvl.childControlWidth = true;
                cvl.childControlHeight = true;
                cvl.childForceExpandHeight = false;
                NativeUIStyles.CreateText(
                    compBox.transform,
                    "LblCompanies",
                    Loc.T("integrity.lot_companies_user_line", companyList),
                    11.5f,
                    FontStyles.Normal,
                    new Color(0.84f, 0.90f, 0.98f, 1f),
                    TextAlignmentOptions.Center);
            }
            else if (existingBanner != null)
            {
                existingBanner.gameObject.SetActive(false);
            }

            if (!ownsVanillaLot)
            {
                var splitExisting = hostParent.Find(VanillaSplitBtnName);
                if (splitExisting != null)
                    splitExisting.gameObject.SetActive(false);

                if (hostParent is RectTransform hostRtOnly)
                    LayoutRebuilder.ForceRebuildLayoutImmediate(hostRtOnly);
                return;
            }

            Transform? existing = hostParent.Find(VanillaSplitBtnName);
            if (existing != null)
            {
                existing.gameObject.SetActive(true);
                NativeUIStyles.ClearChildren(existing);
                ApplyFixedCardWidth(existing.gameObject, targetWidth);
            }
            else
            {
                var wrapper = new GameObject(VanillaSplitBtnName, typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter), typeof(LayoutElement));
                wrapper.transform.SetParent(hostParent, false);
                var vl = wrapper.GetComponent<VerticalLayoutGroup>();
                vl.padding = new RectOffset(8, 8, 4, 4);
                vl.spacing = 4f;
                vl.childControlWidth = true;
                vl.childControlHeight = true;
                vl.childForceExpandWidth = true;
                vl.childForceExpandHeight = false;

                var fitter = wrapper.GetComponent<ContentSizeFitter>();
                fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

                ApplyFixedCardWidth(wrapper, targetWidth);

                if (!hasVerticalLayout)
                {
                    PositionBelowReferenceCard(wrapper.GetComponent<RectTransform>(), lotInfo);
                }
                else if (lotInfo.PanelSmallButtons != null && lotInfo.PanelSmallButtons.transform.parent == hostParent)
                {
                    wrapper.transform.SetSiblingIndex(lotInfo.PanelSmallButtons.transform.GetSiblingIndex());
                }

                existing = wrapper.transform;
            }

            bool isPrimaryVanilla = Plugin.Ownership.IsPrimaryHome(currentHh, lotGuid, null);
            int totalOwnedLots = HouseholdManager.Instance?.CurrentHousehold?.Data?.OwnedLots?.Count ?? 0;

            if (!isPrimaryVanilla)
            {
                NativeUIStyles.CreateButton(
                    existing,
                    "BtnSetPrimaryHomeVanilla",
                    Loc.T("lot_info.btn_set_primary_home"),
                    NativeUIStyles.BuyTealColor,
                    30f,
                    () =>
                    {
                        if (Plugin.Ownership.TrySetPrimaryHome(currentHh, lotGuid, null, out string msg))
                        {
                            UnitEditorWindow.Instance?.ShowAccessToast(msg);
                            lotInfo.Refresh();
                        }
                        else
                        {
                            UnitEditorWindow.Instance?.ShowAccessToast(msg);
                        }
                    },
                    fontSize: 12f);
            }
            else if (totalOwnedLots > 1)
            {
                var badgeBox = NativeUIStyles.CreateBox(existing, "PrimaryHomeBadge", NativeUIStyles.HeaderBgColor, 24f);
                var bhl = badgeBox.AddComponent<HorizontalLayoutGroup>();
                bhl.padding = new RectOffset(8, 8, 2, 2);
                bhl.childControlWidth = true;
                bhl.childControlHeight = true;
                NativeUIStyles.CreateText(badgeBox.transform, "Lbl", Loc.T("lot_info.badge_primary_home"), 11.5f, FontStyles.Bold, NativeUIStyles.GoldAccentColor, TextAlignmentOptions.Center);
            }

            NativeUIStyles.CreateButton(
                existing,
                "BtnEnableMultiProperty",
                Loc.T("lot_info.btn_enable_split"),
                NativeUIStyles.PrimaryBlueColor,
                34f,
                () =>
                {
                    NativeUIStyles.ShowConfirmation(
                        Loc.T("lot_info.confirm_split_title"),
                        Loc.T("lot_info.confirm_split_body"),
                        Loc.T("lot_info.btn_confirm_split"),
                        NativeUIStyles.PrimaryBlueColor,
                        () =>
                        {
                            if (Plugin.Ownership.TryEnableMultiPropertyForOwner(
                                lotGuid,
                                currentHh,
                                out ulong resolvedLotGuid,
                                out _,
                                out string msg))
                            {
                                UnitEditorWindow.Instance?.ShowAccessToast(msg);
                                NativeUIStyles.EnterBuildModeAndOpenDivider(resolvedLotGuid);
                            }
                            else
                            {
                                UnitEditorWindow.Instance?.ShowAccessToast(msg);
                            }
                        });
                });

            if (hostParent is RectTransform hostRt)
                LayoutRebuilder.ForceRebuildLayoutImmediate(hostRt);
        }

        private static void HideVanillaSplitButton(UILotInfo lotInfo)
        {
            Transform? hostParent = ResolveCardLayoutParent(lotInfo, out _);
            var existing = hostParent != null ? hostParent.Find(VanillaSplitBtnName) : null;
            if (existing != null)
                existing.gameObject.SetActive(false);

            var existingBanner = hostParent != null ? hostParent.Find(VanillaCompaniesBannerName) : null;
            if (existingBanner != null)
                existingBanner.gameObject.SetActive(false);
        }

        private static void HideIntegratedMultiPropertyBody(UILotInfo lotInfo)
        {
            Transform? hostParent = ResolveCardLayoutParent(lotInfo, out _);
            var body = hostParent != null ? hostParent.Find(IntegratedContainerName) : null;
            if (body != null)
                body.gameObject.SetActive(false);

            var rootFallback = lotInfo.transform.Find(IntegratedContainerName);
            if (rootFallback != null)
                rootFallback.gameObject.SetActive(false);
        }

        private static void ConfigureVanillaElementsForMultiProperty(
            UILotInfo lotInfo,
            LotMultiPropertyData lotData,
            ulong lotGuid,
            ulong currentHh)
        {
            var privateUnits = lotData.Units.Where(u => u.Category != UnitCategory.Common).ToList();
            bool hasRes = privateUnits.Any(u => u.Category == UnitCategory.Residential);
            bool hasCom = privateUnits.Any(u => u.Category == UnitCategory.Commercial);

            if (lotInfo.LotTypeLabel != null)
            {
                string key = hasRes && hasCom
                    ? "lot_info.type_mixed"
                    : hasCom ? "lot_info.type_commercial" : "lot_info.type_apartments";
                lotInfo.LotTypeLabel.text = Loc.T(key, privateUnits.Count);
                lotInfo.LotTypeLabel.textWrappingMode = TextWrappingModes.NoWrap;
                lotInfo.LotTypeLabel.overflowMode = TextOverflowModes.Ellipsis;
            }

            // Hide single-household title over the lot photo ("Nucleo ...") on multi-property buildings,
            // since multiple households can own/rent units inside the same building.
            if (lotInfo.LotHouseholdNameLabel != null)
            {
                int lblId = lotInfo.LotHouseholdNameLabel.GetInstanceID();
                if (!OriginalHouseholdLabelActive.ContainsKey(lblId))
                    OriginalHouseholdLabelActive[lblId] = lotInfo.LotHouseholdNameLabel.gameObject.activeSelf;
                lotInfo.LotHouseholdNameLabel.gameObject.SetActive(false);
            }

            // Update aggregate bedrooms/bathrooms across private units on the header if labels exist.
            int totalBeds = 0;
            int totalBaths = 0;
            foreach (var u in privateUnits)
            {
                var counts = Plugin.ZoneRegistry.GetUnitRoomCounts(lotGuid, u);
                totalBeds += counts.Bedrooms;
                totalBaths += counts.Bathrooms;
            }

            if (lotInfo.BedroomsLabel != null && totalBeds > 0)
                lotInfo.BedroomsLabel.text = totalBeds.ToString();
            if (lotInfo.BathroomsLabel != null && totalBaths > 0)
                lotInfo.BathroomsLabel.text = totalBaths.ToString();

            // Replace single-household / single-lot buy-sell blocks with the integrated multi-unit list.
            if (lotInfo.AvailableToBuyContainer != null)
                lotInfo.AvailableToBuyContainer.SetActive(false);
            if (lotInfo.ForSale != null)
                lotInfo.ForSale.SetActive(false);
            if (lotInfo.LotHouseholdContainer != null)
                lotInfo.LotHouseholdContainer.SetActive(false);
            if (lotInfo.NotCurrentHouseholdContainer != null)
                lotInfo.NotCurrentHouseholdContainer.SetActive(false);

            // Prevent accidentally selling/bulldozing/moving an entire multi-property building from the vanilla button.
            if (lotInfo.SellLotButton != null)
                lotInfo.SellLotButton.SetActive(false);

            if (!Plugin.Ownership.CanHouseholdManageFullLot(lotGuid, currentHh))
            {
                if (lotInfo.BulldozeLot != null)
                    lotInfo.BulldozeLot.SetActive(false);
                if (lotInfo.MoveLotButton != null)
                    lotInfo.MoveLotButton.SetActive(false);
            }
        }

        private static Transform? ResolveCardLayoutParent(UILotInfo lotInfo, out bool hasVerticalLayout)
        {
            hasVerticalLayout = false;

            GameObject? anchorRef = lotInfo.LotHouseholdContainer
                ?? lotInfo.AvailableToBuyContainer
                ?? lotInfo.PanelSmallButtons;

            if (anchorRef != null && anchorRef.transform.parent != null)
            {
                Transform parent = anchorRef.transform.parent;
                hasVerticalLayout = parent.GetComponent<VerticalLayoutGroup>() != null;
                return parent;
            }

            if (lotInfo.Content != null)
            {
                hasVerticalLayout = lotInfo.Content.GetComponent<VerticalLayoutGroup>() != null;
                return lotInfo.Content.transform;
            }

            return lotInfo.transform;
        }

        private static Transform? GetOrCreateIntegratedBody(UILotInfo lotInfo, out bool usesParentLayout)
        {
            Transform? parent = ResolveCardLayoutParent(lotInfo, out usesParentLayout);
            if (parent == null)
                return null;

            float cardWidth = MeasureCardInnerWidth(lotInfo, parent);

            Transform? existing = parent.Find(IntegratedContainerName);
            if (existing != null)
            {
                ApplyFixedCardWidth(existing.gameObject, cardWidth);
                if (usesParentLayout && lotInfo.PanelSmallButtons != null && lotInfo.PanelSmallButtons.transform.parent == parent)
                {
                    existing.SetSiblingIndex(lotInfo.PanelSmallButtons.transform.GetSiblingIndex());
                }
                return existing;
            }

            var go = new GameObject(
                IntegratedContainerName,
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(Image),
                typeof(VerticalLayoutGroup),
                typeof(ContentSizeFitter),
                typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            // When nested directly inside UILotInfo's already-blue vertical card, keep container background transparent
            // so unit cards sit naturally inside Paralives' native card without a double box.
            var bgImg = go.GetComponent<Image>();
            if (usesParentLayout)
            {
                bgImg.color = Color.clear;
                bgImg.raycastTarget = false;
            }
            else
            {
                NativeUIStyles.ApplyRoundedBackground(bgImg, NativeUIStyles.PanelBgColor, largeRadius: true);
            }

            var vl = go.GetComponent<VerticalLayoutGroup>();
            vl.padding = usesParentLayout ? new RectOffset(10, 10, 8, 8) : new RectOffset(14, 14, 12, 12);
            vl.spacing = 10f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;
            vl.childForceExpandWidth = true;
            vl.childForceExpandHeight = false;

            var fitter = go.GetComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            ApplyFixedCardWidth(go, cardWidth);

            var rt = go.GetComponent<RectTransform>();
            if (usesParentLayout)
            {
                if (lotInfo.PanelSmallButtons != null && lotInfo.PanelSmallButtons.transform.parent == parent)
                    go.transform.SetSiblingIndex(lotInfo.PanelSmallButtons.transform.GetSiblingIndex());
            }
            else
            {
                PositionInPlaceOfHouseholdCard(rt, lotInfo);
            }

            return go.transform;
        }

        private static float MeasureCardInnerWidth(UILotInfo lotInfo, Transform? parent)
        {
            float best = 0f;

            void TryRect(Transform? t)
            {
                if (t is RectTransform rt && rt.rect.width > 180f && rt.rect.width < 680f)
                {
                    if (rt.rect.width > best)
                        best = rt.rect.width;
                }
            }

            TryRect(lotInfo.LotThumbnail?.transform);
            TryRect(lotInfo.LotHouseholdContainer?.transform);
            TryRect(lotInfo.AvailableToBuyContainer?.transform);
            TryRect(parent);

            if (best <= 0f)
                return MultiPropertyCardWidth - 16f;

            return Mathf.Clamp(best - 16f, 340f, 520f);
        }

        private static void ApplyFixedCardWidth(GameObject go, float width)
        {
            var le = go.GetComponent<LayoutElement>();
            if (le != null)
            {
                le.minWidth = width;
                le.preferredWidth = width;
                le.flexibleWidth = 1f;
            }

            if (go.transform is RectTransform rt)
            {
                rt.sizeDelta = new Vector2(width, rt.sizeDelta.y);
            }
        }

        private static void PositionInPlaceOfHouseholdCard(RectTransform targetRt, UILotInfo lotInfo)
        {
            var refGo = lotInfo.LotHouseholdContainer ?? lotInfo.AvailableToBuyContainer;
            if (refGo != null && refGo.transform is RectTransform refRt)
            {
                targetRt.anchorMin = refRt.anchorMin;
                targetRt.anchorMax = refRt.anchorMax;
                targetRt.pivot = new Vector2(refRt.pivot.x, 1f);
                targetRt.anchoredPosition = refRt.anchoredPosition;
                float width = refRt.rect.width > 240f ? refRt.rect.width : 370f;
                targetRt.sizeDelta = new Vector2(width, 0f);
                return;
            }

            targetRt.anchorMin = new Vector2(1f, 1f);
            targetRt.anchorMax = new Vector2(1f, 1f);
            targetRt.pivot = new Vector2(1f, 1f);
            targetRt.anchoredPosition = new Vector2(-24f, -220f);
            targetRt.sizeDelta = new Vector2(380f, 0f);
        }

        private static void PositionBelowReferenceCard(RectTransform targetRt, UILotInfo lotInfo)
        {
            var refGo = lotInfo.LotHouseholdContainer ?? lotInfo.PanelSmallButtons;
            if (refGo != null && refGo.transform is RectTransform refRt)
            {
                targetRt.anchorMin = refRt.anchorMin;
                targetRt.anchorMax = refRt.anchorMax;
                targetRt.pivot = new Vector2(refRt.pivot.x, 1f);
                targetRt.anchoredPosition = new Vector2(refRt.anchoredPosition.x, refRt.anchoredPosition.y - refRt.rect.height - 8f);
                float width = refRt.rect.width > 200f ? refRt.rect.width : 350f;
                targetRt.sizeDelta = new Vector2(width, 42f);
            }
        }
    }
}
