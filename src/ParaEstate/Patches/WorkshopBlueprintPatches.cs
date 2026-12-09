using System.Collections.Generic;
using System.IO;
using System.Linq;
using ParaEstate.Models;
using ParaEstate.Services;
using ParaEstate.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ParaEstate.Patches
{
    /// <summary>
    /// Harmony patches integrating ParaEstate portable blueprints with Paralives'
    /// Premade Lot Library and Steam Workshop upload/download pipeline.
    /// Blueprints are embedded as a single compressed key in .lot.meta, which vanilla
    /// Paralives safely ignores when ParaEstate is not installed.
    /// </summary>
    internal static class WorkshopBlueprintPatches
    {
        private const string BlueprintBannerName = "ParaEstateBlueprintBanner";

        internal static void OnSaveLotAsPremadePrefix(ulong lotGUID, string premadeLotName)
        {
            Plugin.Blueprints.NotifyPremadeSaveStarted(lotGUID, premadeLotName, overridePremadeGuid: 0);
        }

        internal static void OnOverridePremadeLotPrefix(ulong premadeLotGUID, ulong lotGUID)
        {
            Plugin.Blueprints.NotifyPremadeSaveStarted(lotGUID, premadeLotName: null, overridePremadeGuid: premadeLotGUID);
        }

        internal static void OnAssetLotWriteMetaFileDataPostfix(AssetLot __instance, TextWriter textWriter)
        {
            if (__instance == null || textWriter == null || !__instance.IsPremadeLot)
                return;

            Plugin.Blueprints.ResolveAndCacheForMetaWrite(__instance);

            if (Plugin.Blueprints.TryGetEncodedBlueprint(__instance.GUID, out string encoded) &&
                !string.IsNullOrEmpty(encoded))
            {
                textWriter.WriteLine($"{LotBlueprintService.MetaKey}:{encoded}");
            }
        }

        internal static void OnAssetLotReadMetaFileLinePostfix(AssetLot __instance, string key, string value)
        {
            if (__instance == null || string.IsNullOrEmpty(key) || string.IsNullOrEmpty(value))
                return;

            if (key == LotBlueprintService.MetaKey)
            {
                Plugin.Blueprints.RegisterFromMeta(__instance.GUID, value);
            }
        }

        internal static void OnLoadPremadeLotPostfix(AssetLot premadeLotAsset, ulong lotGUID)
        {
            if (premadeLotAsset == null || lotGUID == 0)
                return;

            Plugin.Blueprints.OnPremadeLotLoadedForPlacement(premadeLotAsset, lotGUID);
        }

        internal static void OnEndMoveLotPrefix(Player player, out bool __state)
        {
            __state = player != null && player.IsMovingLot && Plugin.Blueprints.HasPendingPlacement;
        }

        internal static void OnEndMoveLotPostfix(Player player, bool __state)
        {
            if (__state && player != null && !player.IsMovingLot)
            {
                Plugin.Blueprints.OnPremadePlacementConfirmed();
            }
        }

        internal static void OnCancelMoveLotPrefix(Player player, out bool __state)
        {
            __state = player != null && player.IsMovingLot && Plugin.Blueprints.HasPendingPlacement;
        }

        internal static void OnCancelMoveLotPostfix(Player player, bool __state)
        {
            if (__state && player != null && !player.IsMovingLot)
            {
                Plugin.Blueprints.OnPremadePlacementCancelled();
            }
        }

        internal static void OnPremadeLotSelectionResetUIElementsPostfix(UIPremadeLotSelection __instance)
        {
            HideBlueprintBanner(__instance);
        }

        internal static void OnPremadeLotSelectionItemSelectedPostfix(UIPremadeLotSelection __instance, AssetLot lot)
        {
            if (__instance == null)
                return;

            if (lot == null ||
                !Plugin.Blueprints.TryGetBlueprint(lot, out var blueprint) ||
                blueprint == null ||
                blueprint.Units.Count == 0)
            {
                HideBlueprintBanner(__instance);
                return;
            }

            ShowBlueprintBanner(__instance, blueprint);
        }

        private static Transform? GetBannerParent(UIPremadeLotSelection selection)
        {
            if (selection == null)
                return null;

            return selection.BottomBarRect != null ? selection.BottomBarRect.transform : selection.transform;
        }

        private static void HideBlueprintBanner(UIPremadeLotSelection selection)
        {
            var parent = GetBannerParent(selection);
            var existing = parent?.Find(BlueprintBannerName);
            if (existing != null)
                existing.gameObject.SetActive(false);
        }

        private static void ShowBlueprintBanner(UIPremadeLotSelection selection, LotBlueprint blueprint)
        {
            var parent = GetBannerParent(selection);
            if (parent == null)
                return;

            Transform? existing = parent.Find(BlueprintBannerName);
            GameObject bannerGo;
            TMP_Text label;

            if (existing == null)
            {
                bannerGo = new GameObject(
                    BlueprintBannerName,
                    typeof(RectTransform),
                    typeof(Image),
                    typeof(HorizontalLayoutGroup),
                    typeof(ContentSizeFitter),
                    typeof(LayoutElement));
                bannerGo.transform.SetParent(parent, false);

                // Ignore parent HorizontalLayoutGroup on BottomBarRect so the banner floats cleanly outside below the bottom-left edge.
                bannerGo.GetComponent<LayoutElement>().ignoreLayout = true;

                var rt = bannerGo.GetComponent<RectTransform>();
                rt.anchorMin = new Vector2(0f, 0f);
                rt.anchorMax = new Vector2(0f, 0f);
                rt.pivot = new Vector2(0f, 1f);
                rt.anchoredPosition = new Vector2(12f, -6f);

                var img = bannerGo.GetComponent<Image>();
                img.color = new Color(0.06f, 0.11f, 0.16f, 0.96f);
                img.raycastTarget = false;

                var hl = bannerGo.GetComponent<HorizontalLayoutGroup>();
                hl.padding = new RectOffset(14, 18, 8, 8);
                hl.spacing = 10f;
                hl.childAlignment = TextAnchor.MiddleLeft;
                hl.childControlWidth = true;
                hl.childControlHeight = true;
                hl.childForceExpandWidth = false;
                hl.childForceExpandHeight = false;

                var csf = bannerGo.GetComponent<ContentSizeFitter>();
                csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
                csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

                // Teal accent bar on the left
                var accentGo = new GameObject("Accent", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                accentGo.transform.SetParent(bannerGo.transform, false);
                accentGo.GetComponent<Image>().color = NativeUIStyles.BuyTealColor;
                var ale = accentGo.GetComponent<LayoutElement>();
                ale.minWidth = 5f;
                ale.preferredWidth = 5f;
                ale.minHeight = 22f;
                ale.preferredHeight = 22f;

                label = NativeUIStyles.CreateText(
                    bannerGo.transform,
                    "BannerText",
                    string.Empty,
                    17f,
                    FontStyles.Bold,
                    Color.white,
                    TextAlignmentOptions.Left,
                    wordWrap: false);
            }
            else
            {
                bannerGo = existing.gameObject;
                label = bannerGo.transform.Find("BannerText")?.GetComponent<TMP_Text>()
                    ?? bannerGo.GetComponentInChildren<TMP_Text>();
            }

            if (label != null)
            {
                int resCount = blueprint.Units.Count(u => u.Category == UnitCategory.Residential);
                int comCount = blueprint.Units.Count(u => u.Category == UnitCategory.Commercial);
                int commonCount = blueprint.Units.Count(u => u.Category == UnitCategory.Common);

                var parts = new List<string>(3);
                if (resCount > 0) parts.Add(Loc.T("blueprint.count_res", resCount));
                if (comCount > 0) parts.Add(Loc.T("blueprint.count_com", comCount));
                if (commonCount > 0) parts.Add(Loc.T("blueprint.count_common", commonCount));

                string header = Loc.T("blueprint.library_badge", blueprint.Units.Count);
                string details = parts.Count > 0 ? $"  <color=#C8DCE8>({string.Join(", ", parts)})</color>" : string.Empty;
                label.text = $"<color=#4FD1A5>{header}</color>{details}";
            }

            bannerGo.SetActive(true);
            LayoutRebuilder.ForceRebuildLayoutImmediate(bannerGo.GetComponent<RectTransform>());
        }
    }
}

