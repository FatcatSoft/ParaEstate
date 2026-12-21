using System.Collections.Generic;
using System.Linq;
using ParaEstate.Models;
using ParaEstate.Services;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ParaEstate.UI
{
    public static partial class LotInfoNativePanel
    {
        private static void BuildIntegratedMultiPropertyContent(
            Transform bodyRoot,
            UILotInfo lotInfo,
            LotMultiPropertyData lotData,
            ulong currentHh)
        {
            ulong lotGuid = lotData.LotGuid;
            var privateUnits = lotData.Units.Where(u => u.Category != UnitCategory.Common).ToList();
            var commonUnits = lotData.Units.Where(u => u.Category == UnitCategory.Common).ToList();

            int forSaleCount = privateUnits.Count(u => u.IsPurchasableByPlayer(currentHh != 0 ? currentHh : ulong.MaxValue));
            int forRentCount = privateUnits.Count(u => u.Occupancy == OccupancyStatus.ForRent);
            int ownedByPlayerCount = currentHh != 0 ? privateUnits.Count(u => u.OwnerHouseholdGuid == currentHh) : 0;

            // 1. Summary Header Strip (auto-sized so 2-3 lines never overlap)
            var summaryBox = NativeUIStyles.CreateBox(bodyRoot, "SummaryHeader", NativeUIStyles.HeaderBgColor, 0f);
            var sumVl = summaryBox.AddComponent<VerticalLayoutGroup>();
            sumVl.padding = new RectOffset(14, 14, 10, 10);
            sumVl.spacing = 4f;
            sumVl.childControlWidth = true;
            sumVl.childControlHeight = true;
            sumVl.childForceExpandWidth = true;
            sumVl.childForceExpandHeight = false;

            NativeUIStyles.CreateText(
                summaryBox.transform,
                "HeaderTitle",
                Loc.T("lot_info.panel_title", privateUnits.Count),
                15.5f,
                FontStyles.Bold,
                Color.white,
                TextAlignmentOptions.Left);

            var badges = new List<string>();
            if (ownedByPlayerCount > 0)
                badges.Add(Loc.T("lot_info.summary_owned", ownedByPlayerCount));
            if (forSaleCount > 0)
                badges.Add(Loc.T("lot_info.summary_for_sale", forSaleCount));
            if (forRentCount > 0)
                badges.Add(Loc.T("lot_info.summary_for_rent", forRentCount));

            if (badges.Count > 0)
            {
                NativeUIStyles.CreateText(
                    summaryBox.transform,
                    "HeaderStats",
                    string.Join("   •   ", badges),
                    12.5f,
                    FontStyles.Normal,
                    NativeUIStyles.GoldAccentColor,
                    TextAlignmentOptions.Left);
            }

            var companies = Plugin.LotIntegrity.GetLotCompanySummary(lotGuid);
            if (companies.Count > 0)
            {
                string companyList = string.Join(", ", companies.Select(c =>
                    Loc.T("integrity.company_user_tag", c.DisplayName, c.EmployeeCount)));
                NativeUIStyles.CreateText(
                    summaryBox.transform,
                    "HeaderCompanies",
                    Loc.T("integrity.lot_companies_user_line", companyList),
                    11.5f,
                    FontStyles.Normal,
                    new Color(0.84f, 0.90f, 0.98f, 1f),
                    TextAlignmentOptions.Left);
            }

            // 2. Property Units List (auto-sized for 1-3 units with zero dead space; smooth ScrollView for 4+ units)
            if (privateUnits.Count == 0)
            {
                var emptyBox = NativeUIStyles.CreateBox(bodyRoot, "EmptyUnits", NativeUIStyles.SectionBgColor, 46f);
                var evl = emptyBox.AddComponent<VerticalLayoutGroup>();
                evl.padding = new RectOffset(14, 14, 12, 12);
                NativeUIStyles.CreateText(emptyBox.transform, "EmptyMsg", Loc.T("lot_info.no_private_units"), 13.5f, FontStyles.Italic, NativeUIStyles.MutedTextColor, TextAlignmentOptions.Center);
            }
            else if (privateUnits.Count <= 3)
            {
                var listGo = new GameObject("UnitsListContainer", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
                listGo.transform.SetParent(bodyRoot, false);
                var listVl = listGo.GetComponent<VerticalLayoutGroup>();
                listVl.padding = new RectOffset(0, 0, 2, 2);
                listVl.spacing = 10f;
                listVl.childControlWidth = true;
                listVl.childControlHeight = true;
                listVl.childForceExpandWidth = true;
                listVl.childForceExpandHeight = false;

                var listFitter = listGo.GetComponent<ContentSizeFitter>();
                listFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                listFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

                foreach (var unit in privateUnits)
                {
                    BuildUnitCard(listGo.transform, lotInfo, lotData, unit, currentHh);
                }
            }
            else
            {
                float maxScrollHeight = Mathf.Clamp(Screen.height * 0.44f, 300f, 440f);
                NativeUIStyles.CreateVerticalScrollView(
                    bodyRoot,
                    "UnitsScrollView",
                    minHeight: 240f,
                    preferredHeight: maxScrollHeight,
                    flexibleHeight: 0f,
                    spacing: 10f,
                    out RectTransform listContent);

                foreach (var unit in privateUnits)
                {
                    BuildUnitCard(listContent, lotInfo, lotData, unit, currentHh);
                }
            }

            // 3. Common Areas Summary
            if (commonUnits.Count > 0)
            {
                string summary = string.Join(", ", commonUnits.Select(u =>
                    $"{u.DisplayName} ({Loc.T(u.CommonAccess == CommonAccessScope.Public ? "category.public" : "category.residents")})"));
                var commonRow = NativeUIStyles.CreateBox(bodyRoot, "CommonSummary", NativeUIStyles.SectionBgColor, 0f);
                var cLayout = commonRow.AddComponent<VerticalLayoutGroup>();
                cLayout.padding = new RectOffset(12, 12, 8, 8);
                cLayout.childControlWidth = true;
                cLayout.childControlHeight = true;
                NativeUIStyles.CreateText(
                    commonRow.transform,
                    "CommonLabel",
                    Loc.T("lot_info.common_areas", summary),
                    12.5f,
                    FontStyles.Normal,
                    NativeUIStyles.MutedTextColor,
                    TextAlignmentOptions.Left);
            }

            // 4. Owner Footer Actions (Manage Portfolio / Open Build Divider)
            bool ownsAnyUnit = currentHh != 0 &&
                (Plugin.Ownership.DoesHouseholdOwnAnyUnitOnLot(lotGuid, currentHh) ||
                 Plugin.Ownership.CanHouseholdManageFullLot(lotGuid, currentHh));

            if (ownsAnyUnit)
            {
                var footerRow = new GameObject("OwnerActionsFooter", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                footerRow.transform.SetParent(bodyRoot, false);
                var hl = footerRow.GetComponent<HorizontalLayoutGroup>();
                hl.spacing = 10f;
                hl.childControlWidth = true;
                hl.childControlHeight = true;
                hl.childForceExpandWidth = true;
                hl.childForceExpandHeight = false;

                if (ownedByPlayerCount > 0)
                {
                    NativeUIStyles.CreateButton(
                        footerRow.transform,
                        "BtnOpenLandlordModal",
                        Loc.T("lot_info.btn_open_management"),
                        NativeUIStyles.PrimaryBlueColor,
                        36f,
                        () => PropertyManagementModal.Instance?.OpenForLot(lotGuid),
                        fontSize: 13f);
                }

                NativeUIStyles.CreateButton(
                    footerRow.transform,
                    "BtnOpenBuildDivider",
                    Loc.T("lot_info.btn_open_divider_build"),
                    NativeUIStyles.NeutralButtonColor,
                    36f,
                    () => NativeUIStyles.EnterBuildModeAndOpenDivider(lotGuid),
                    fontSize: 13f);
            }
        }

        private static void BuildUnitCard(
            Transform parent,
            UILotInfo lotInfo,
            LotMultiPropertyData lotData,
            PropertyUnit unit,
            ulong currentHh)
        {
            ulong lotGuid = lotData.LotGuid;
            bool isTownOp = unit.IsTownOperated();
            bool ownedByCurrent = currentHh != 0 && unit.OwnerHouseholdGuid == currentHh;
            bool isTenant = unit.IsTenant(currentHh);

            // Calm, high-contrast card surface so colored status pills and action buttons stand out cleanly.
            Color cardColor = isTownOp
                ? NativeUIStyles.RowLockedColor
                : (ownedByCurrent || isTenant
                    ? new Color(0.165f, 0.275f, 0.370f, 0.96f)
                    : NativeUIStyles.RowBgColor);

            var cardGo = NativeUIStyles.CreateBox(parent, $"UnitCard_{unit.UnitId}", cardColor, 0f);
            var vl = cardGo.AddComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(14, 14, 12, 12);
            vl.spacing = 7f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;
            vl.childForceExpandWidth = true;
            vl.childForceExpandHeight = false;

            // Row 1: Unit Color Swatch + Unit Title + Compact Status Pill (+ Primary Home pill)
            var topRow = new GameObject("TopRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            topRow.transform.SetParent(cardGo.transform, false);
            var topHl = topRow.GetComponent<HorizontalLayoutGroup>();
            topHl.spacing = 8f;
            topHl.childAlignment = TextAnchor.MiddleLeft;
            topHl.childControlWidth = true;
            topHl.childControlHeight = true;
            topHl.childForceExpandWidth = false;

            Color unitAccent = NativeUIStyles.GetUnitAccentColor(lotData, unit);
            var swatchGo = NativeUIStyles.CreateBox(topRow.transform, "UnitColorSwatch", unitAccent, minHeight: 20f, preferredWidth: 6f);
            swatchGo.GetComponent<LayoutElement>().flexibleWidth = 0f;

            var nameTxt = NativeUIStyles.CreateText(topRow.transform, "Name", unit.DisplayName, 15.5f, FontStyles.Bold, Color.white, TextAlignmentOptions.Left, wordWrap: false);
            nameTxt.overflowMode = TextOverflowModes.Ellipsis;
            nameTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            var (pillText, pillColor) = GetStatusPill(unit, ownedByCurrent, isTenant);
            var pillBox = NativeUIStyles.CreateBox(topRow.transform, "StatusPill", pillColor, 24f);
            pillBox.GetComponent<LayoutElement>().flexibleWidth = 0f;
            var pillFitter = pillBox.AddComponent<ContentSizeFitter>();
            pillFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            pillFitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;
            var pillLayout = pillBox.AddComponent<HorizontalLayoutGroup>();
            pillLayout.padding = new RectOffset(10, 10, 3, 3);
            pillLayout.childControlWidth = true;
            pillLayout.childControlHeight = true;
            NativeUIStyles.CreateText(pillBox.transform, "PillTxt", pillText, 11.5f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center, wordWrap: false);

            bool canBePrimaryHome = currentHh != 0 &&
                                    unit.Category == UnitCategory.Residential &&
                                    unit.GetEffectiveControllerHouseholdGuid() == currentHh;
            bool isPrimaryUnit = canBePrimaryHome && Plugin.Ownership.IsPrimaryHome(currentHh, lotGuid, unit.UnitId);

            if (isPrimaryUnit)
            {
                var homeBadge = NativeUIStyles.CreateBox(topRow.transform, "PrimaryHomePill", NativeUIStyles.HeaderBgColor, 24f);
                homeBadge.GetComponent<LayoutElement>().flexibleWidth = 0f;
                var homeFitter = homeBadge.AddComponent<ContentSizeFitter>();
                homeFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
                homeFitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;
                var hbl = homeBadge.AddComponent<HorizontalLayoutGroup>();
                hbl.padding = new RectOffset(9, 9, 3, 3);
                hbl.childControlWidth = true;
                hbl.childControlHeight = true;
                NativeUIStyles.CreateText(homeBadge.transform, "HomeTxt", Loc.T("lot_info.pill_primary_home"), 11f, FontStyles.Bold, NativeUIStyles.GoldAccentColor, TextAlignmentOptions.Center, wordWrap: false);
            }

            // Row 2: Category + Area + Rooms / Bedrooms / Bathrooms
            var metricsRow = new GameObject("MetricsRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            metricsRow.transform.SetParent(cardGo.transform, false);
            var metHl = metricsRow.GetComponent<HorizontalLayoutGroup>();
            metHl.spacing = 10f;
            metHl.childAlignment = TextAnchor.MiddleLeft;
            metHl.childControlWidth = true;
            metHl.childControlHeight = true;
            metHl.childForceExpandWidth = false;

            float area = Plugin.ZoneRegistry.CalculateUnitSurfaceArea(lotGuid, unit);
            var (totalRooms, bedrooms, bathrooms) = Plugin.ZoneRegistry.GetUnitRoomCounts(lotGuid, unit);

            string catDesc = FormatDetailedCategory(unit);
            string floorSummary = Plugin.ZoneRegistry.GetUnitFloorSummary(lotGuid, unit);
            string metricsLine = string.IsNullOrEmpty(floorSummary)
                ? $"{catDesc}  •  {area:0.#} m²  •  {Loc.T("lot_info.rooms_short", totalRooms)}"
                : $"{catDesc}  •  {floorSummary}  •  {area:0.#} m²  •  {Loc.T("lot_info.rooms_short", totalRooms)}";
            var catAreaTxt = NativeUIStyles.CreateText(
                metricsRow.transform,
                "CatAndArea",
                metricsLine,
                13f,
                FontStyles.Normal,
                NativeUIStyles.MutedTextColor,
                TextAlignmentOptions.Left,
                wordWrap: true);
            catAreaTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            if (unit.Category == UnitCategory.Residential || bedrooms > 0 || bathrooms > 0)
            {
                NativeUIStyles.CreateMetricBadge(metricsRow.transform, NativeUIStyles.GetBedIcon(), Loc.T("lot_info.bed_short"), bedrooms.ToString(), NativeUIStyles.MutedTextColor);
                NativeUIStyles.CreateMetricBadge(metricsRow.transform, NativeUIStyles.GetBathIcon(), Loc.T("lot_info.bath_short"), bathrooms.ToString(), NativeUIStyles.MutedTextColor);
            }

            // Row 3: Ownership / Price / Lease Details + Contextual Action Buttons
            var bottomRow = new GameObject("BottomRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            bottomRow.transform.SetParent(cardGo.transform, false);
            var botHl = bottomRow.GetComponent<HorizontalLayoutGroup>();
            botHl.spacing = 8f;
            botHl.childAlignment = TextAnchor.MiddleLeft;
            botHl.childControlWidth = true;
            botHl.childControlHeight = true;
            botHl.childForceExpandWidth = false;

            int marketValue = Plugin.ZoneRegistry.CalculateUnitEstimatedValue(lotGuid, unit);
            string detailLine = FormatOwnershipAndPriceLine(lotGuid, unit, marketValue, ownedByCurrent);

            var detailTxt = NativeUIStyles.CreateText(
                bottomRow.transform,
                "Details",
                detailLine,
                13f,
                FontStyles.Normal,
                isTownOp ? NativeUIStyles.SubtleTextColor : Color.white,
                TextAlignmentOptions.Left,
                wordWrap: true);
            detailTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            // Town-Op commercial units are strictly non-purchasable and non-modifiable by the player!
            if (isTownOp)
                return;

            // Place "Set Home" button cleanly on the bottom action row (never squished in the title bar).
            if (canBePrimaryHome && !isPrimaryUnit)
            {
                NativeUIStyles.CreateButton(
                    bottomRow.transform,
                    "BtnSetPrimaryUnit",
                    Loc.T("lot_info.btn_set_primary_short"),
                    NativeUIStyles.HeaderBgColor,
                    32f,
                    () =>
                    {
                        if (Plugin.Ownership.TrySetPrimaryHome(currentHh, lotGuid, unit.UnitId, out string msg))
                        {
                            UnitEditorWindow.Instance?.ShowNotificationToast(msg);
                            lotInfo.Refresh();
                        }
                        else
                        {
                            UnitEditorWindow.Instance?.ShowAccessToast(msg);
                        }
                    },
                    width: 96f,
                    fontSize: 12f);
            }

            BuildUnitActionButtons(bottomRow.transform, lotInfo, lotGuid, unit, currentHh, marketValue, ownedByCurrent, isTenant);
        }

        private static void BuildUnitActionButtons(
            Transform parent,
            UILotInfo lotInfo,
            ulong lotGuid,
            PropertyUnit unit,
            ulong currentHh,
            int marketValue,
            bool ownedByCurrent,
            bool isTenant)
        {
            if (ownedByCurrent)
            {
                // Owner can open the dedicated Property & Lease Management window for this unit.
                NativeUIStyles.CreateButton(
                    parent,
                    "BtnManageUnit",
                    Loc.T("lot_info.btn_manage_single"),
                    NativeUIStyles.PrimaryBlueColor,
                    32f,
                    () => PropertyManagementModal.Instance?.OpenForUnit(lotGuid, unit.UnitId),
                    width: 92f,
                    fontSize: 12.5f);

                // Quick sell if not actively leased to a tenant.
                if (unit.Occupancy != OccupancyStatus.Rented)
                {
                    NativeUIStyles.CreateButton(
                        parent,
                        "BtnSellUnit",
                        Loc.T("lot_info.btn_sell_short"),
                        NativeUIStyles.DangerCoralColor,
                        32f,
                        () =>
                        {
                            NativeUIStyles.ShowConfirmation(
                                Loc.T("lot_info.confirm_sell_title"),
                                Loc.T("lot_info.confirm_sell_body", unit.DisplayName, $"{marketValue:N0}"),
                                Loc.T("lot_info.btn_sell_confirm", $"{marketValue:N0}"),
                                NativeUIStyles.DangerCoralColor,
                                () =>
                                {
                                    Plugin.Ownership.TrySellUnit(lotGuid, unit, out string msg);
                                    UnitEditorWindow.Instance?.ShowNotificationToast(msg);
                                    lotInfo.Refresh();
                                });
                        },
                        width: 78f,
                        fontSize: 12.5f);
                }
                else if (TryGetSwitchableHousehold(unit, currentHh, out ulong tenantHhGuid))
                {
                    CreatePlayHouseholdButton(parent, lotInfo, lotGuid, tenantHhGuid, width: 78f);
                }

                return;
            }

            if (isTenant)
            {
                int dep = unit.Lease != null ? unit.Lease.SecurityDeposit : 0;
                NativeUIStyles.CreateButton(
                    parent,
                    "BtnMoveOut",
                    Loc.T("lot_info.btn_move_out_flat"),
                    NativeUIStyles.DangerCoralColor,
                    32f,
                    () =>
                    {
                        NativeUIStyles.ShowConfirmation(
                            Loc.T("lot_info.confirm_move_out_title"),
                            Loc.T("lot_info.confirm_move_out_body", unit.DisplayName, $"{dep:N0}"),
                            Loc.T("lot_info.btn_move_out_flat"),
                            NativeUIStyles.DangerCoralColor,
                            () =>
                            {
                                if (Plugin.Leases.TryEndLease(lotGuid, unit, relistForRent: true, forfeitDeposit: false, out string msg))
                                    UnitEditorWindow.Instance?.ShowNotificationToast(msg);
                                else
                                    UnitEditorWindow.Instance?.ShowAccessToast(msg);
                                lotInfo.Refresh();
                            });
                    },
                    width: 108f,
                    fontSize: 12.5f);
                return;
            }

            // Allow switching directly to another playable household occupying or owning this unit
            // (works even when currentHh == 0, e.g. in Town View household selection).
            if (TryGetSwitchableHousehold(unit, currentHh, out ulong residentHhGuid))
            {
                CreatePlayHouseholdButton(parent, lotInfo, lotGuid, residentHhGuid, width: 92f);
                return;
            }

            if (currentHh == 0)
                return;

            if (unit.Occupancy == OccupancyStatus.ForRent)
            {
                int rent = unit.Lease != null && unit.Lease.RentPerPeriod > 0
                    ? unit.Lease.RentPerPeriod
                    : Plugin.Leases.CalculateBaseSuggestedRent(lotGuid, unit);
                int days = unit.Lease != null && unit.Lease.PeriodDays > 0
                    ? unit.Lease.PeriodDays
                    : LeaseService.DefaultPeriodDays;
                int deposit = unit.Lease != null ? unit.Lease.SecurityDeposit : 0;
                int upfront = rent + deposit;

                NativeUIStyles.CreateButton(
                    parent,
                    "BtnRentUnit",
                    Loc.T("lot_info.btn_rent_flat", $"{rent:N0}"),
                    NativeUIStyles.RentAmberColor,
                    32f,
                    () =>
                    {
                        NativeUIStyles.ShowConfirmation(
                            Loc.T("lot_info.confirm_rent_title"),
                            Loc.T("lot_info.confirm_rent_body", unit.DisplayName, $"{rent:N0}", days, $"{deposit:N0}", $"{upfront:N0}"),
                            Loc.T("lot_info.btn_rent_confirm", $"{upfront:N0}"),
                            NativeUIStyles.RentAmberColor,
                            () =>
                            {
                                if (Plugin.Leases.TryRentUnit(lotGuid, unit, currentHh, out string msg))
                                    UnitEditorWindow.Instance?.ShowNotificationToast(msg);
                                else
                                    UnitEditorWindow.Instance?.ShowAccessToast(msg);
                                if (lotInfo != null && lotInfo.IsVisible)
                                    lotInfo.Refresh();
                            });
                    },
                    width: 114f,
                    fontSize: 12.5f);
                return;
            }

            if (unit.IsPurchasableByPlayer(currentHh))
            {
                if (unit.Category == UnitCategory.Commercial &&
                    !Plugin.Ownership.DoesHouseholdHaveResidentialHome(currentHh))
                {
                    var btn = NativeUIStyles.CreateButton(
                        parent,
                        "BtnBuyNeedHome",
                        Loc.T("lot_info.btn_need_home_first"),
                        NativeUIStyles.NeutralButtonColor,
                        32f,
                        () => UnitEditorWindow.Instance?.ShowAccessToast(Loc.T("ownership.need_home_before_commercial")),
                        width: 152f,
                        fontSize: 11.5f);
                    return;
                }

                NativeUIStyles.CreateButton(
                    parent,
                    "BtnBuyUnit",
                    Loc.T("lot_info.btn_buy_flat", $"{marketValue:N0}"),
                    NativeUIStyles.BuyTealColor,
                    32f,
                    () =>
                    {
                        NativeUIStyles.ShowConfirmation(
                            Loc.T("lot_info.confirm_buy_title"),
                            Loc.T("lot_info.confirm_buy_body", unit.DisplayName, $"{marketValue:N0}"),
                            Loc.T("lot_info.btn_buy_flat", $"{marketValue:N0}"),
                            NativeUIStyles.BuyTealColor,
                            () =>
                            {
                                Plugin.Ownership.TryBuyUnit(lotGuid, unit, currentHh, out string msg);
                                UnitEditorWindow.Instance?.ShowNotificationToast(msg);
                                if (lotInfo != null && lotInfo.IsVisible)
                                    lotInfo.Refresh();
                            });
                    },
                    width: 118f,
                    fontSize: 12.5f);
            }
        }

        private static (string Label, Color Color) GetStatusPill(PropertyUnit unit, bool ownedByCurrent, bool isTenant)
        {
            if (unit.IsTownOperated())
                return (Loc.T("lot_info.pill_town_op"), NativeUIStyles.NeutralButtonColor);
            if (isTenant)
                return (Loc.T("lot_info.pill_your_rental"), NativeUIStyles.RentAmberColor);
            if (ownedByCurrent)
            {
                if (unit.Occupancy == OccupancyStatus.Rented)
                    return (Loc.T("lot_info.pill_leased_out"), NativeUIStyles.PrimaryBlueColor);
                if (unit.Occupancy == OccupancyStatus.ForRent)
                    return (Loc.T("lot_info.pill_listed_rent"), NativeUIStyles.RentAmberColor);
                return (Loc.T("lot_info.pill_yours"), NativeUIStyles.BuyTealColor);
            }
            if (unit.Occupancy == OccupancyStatus.ForSale)
                return (Loc.T("lot_info.pill_for_sale"), NativeUIStyles.BuyTealColor);
            if (unit.Occupancy == OccupancyStatus.ForRent)
                return (Loc.T("lot_info.pill_for_rent"), NativeUIStyles.RentAmberColor);
            if (unit.Occupancy == OccupancyStatus.Rented)
                return (Loc.T("lot_info.pill_occupied"), NativeUIStyles.NeutralButtonColor);

            return (Loc.T("lot_info.pill_private"), NativeUIStyles.NeutralButtonColor);
        }

        private static string FormatDetailedCategory(PropertyUnit unit)
        {
            if (unit.Category == UnitCategory.Commercial)
            {
                string typeLabel = unit.IsOfficeOrCompany
                    ? Loc.T("category.office")
                    : Plugin.MixedUse.GetCommercialTypeLabel(unit);

                string statePart = !unit.HasAnyPublicCustomerZone()
                    ? Loc.T("lot_info.staff_only")
                    : Loc.T(Plugin.MixedUse.IsCommercialUnitOpen(unit) ? "lot_info.status_open" : "lot_info.status_closed");

                return $"{typeLabel} ({statePart})";
            }

            return Loc.T("category.residential");
        }

        private static string FormatOwnershipAndPriceLine(ulong lotGuid, PropertyUnit unit, int marketValue, bool ownedByCurrent)
        {
            if (unit.IsTownOperated())
            {
                return Loc.T("lot_info.detail_town_op", Plugin.MixedUse.FormatOpeningHours(unit));
            }

            if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease != null && unit.Lease.TenantHouseholdGuid != 0)
            {
                string tenantName = Plugin.Ownership.GetHouseholdDisplayName(unit.Lease.TenantHouseholdGuid);
                if (ownedByCurrent)
                    return Loc.T("lot_info.detail_your_tenant", tenantName, $"{unit.Lease.RentPerPeriod:N0}", unit.Lease.PeriodDays);

                string landlordName = unit.OwnerHouseholdGuid != 0
                    ? Plugin.Ownership.GetHouseholdDisplayName(unit.OwnerHouseholdGuid)
                    : Loc.T("lot_info.landlord_city");
                return Loc.T("lot_info.detail_rented_other", tenantName, landlordName);
            }

            if (unit.Occupancy == OccupancyStatus.ForRent)
            {
                int rent = unit.Lease != null && unit.Lease.RentPerPeriod > 0
                    ? unit.Lease.RentPerPeriod
                    : Plugin.Leases.CalculateBaseSuggestedRent(lotGuid, unit);
                int days = unit.Lease != null && unit.Lease.PeriodDays > 0
                    ? unit.Lease.PeriodDays
                    : LeaseService.DefaultPeriodDays;
                int dep = unit.Lease != null ? unit.Lease.SecurityDeposit : 0;
                return Loc.T("lot_info.detail_for_rent", $"{rent:N0}", days, $"{dep:N0}");
            }

            if (unit.Occupancy == OccupancyStatus.ForSale)
            {
                return Loc.T("lot_info.detail_for_sale", $"{marketValue:N0}");
            }

            if (ownedByCurrent)
            {
                return Loc.T("lot_info.detail_owned_yours", $"{marketValue:N0}");
            }

            string ownerName = Plugin.Ownership.GetHouseholdDisplayName(unit.OwnerHouseholdGuid);
            return Loc.T("lot_info.detail_owned_other", ownerName);
        }

        private static bool TryGetSwitchableHousehold(PropertyUnit unit, ulong currentHh, out ulong targetHhGuid)
        {
            targetHhGuid = 0;

            if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease != null && unit.Lease.TenantHouseholdGuid != 0)
            {
                targetHhGuid = unit.Lease.TenantHouseholdGuid;
            }
            else if (unit.OwnerHouseholdGuid != 0 &&
                     unit.Occupancy != OccupancyStatus.ForSale &&
                     unit.Occupancy != OccupancyStatus.ForRent)
            {
                targetHhGuid = unit.OwnerHouseholdGuid;
            }

            if (targetHhGuid == 0 || targetHhGuid == currentHh)
            {
                targetHhGuid = 0;
                return false;
            }

            if (!Plugin.Ownership.IsPlayableHousehold(targetHhGuid))
            {
                targetHhGuid = 0;
                return false;
            }

            return true;
        }

        private static void CreatePlayHouseholdButton(
            Transform parent,
            UILotInfo lotInfo,
            ulong lotGuid,
            ulong targetHhGuid,
            float width)
        {
            NativeUIStyles.CreateButton(
                parent,
                "BtnPlayHousehold",
                Loc.T("lot_info.btn_play_household"),
                NativeUIStyles.BuyTealColor,
                32f,
                () =>
                {
                    var hhMgr = HouseholdManager.Instance;
                    bool isTemp = hhMgr != null &&
                                  hhMgr.HasCurrentHousehold &&
                                  hhMgr.CurrentHousehold?.IsTemporaryHousehold == true;
                    if (isTemp)
                    {
                        string hhName = Plugin.Ownership.GetHouseholdDisplayName(targetHhGuid);
                        NativeUIStyles.ShowConfirmation(
                            Loc.T("lot_info.confirm_discard_temp_title"),
                            Loc.T("lot_info.confirm_discard_temp_body", hhName),
                            Loc.T("lot_info.btn_confirm_switch"),
                            NativeUIStyles.BuyTealColor,
                            () => ExecuteSwitchHousehold(lotInfo, lotGuid, targetHhGuid));
                    }
                    else
                    {
                        ExecuteSwitchHousehold(lotInfo, lotGuid, targetHhGuid);
                    }
                },
                width: width,
                fontSize: 12.5f);
        }

        private static void ExecuteSwitchHousehold(UILotInfo lotInfo, ulong lotGuid, ulong targetHhGuid)
        {
            if (Plugin.Ownership.TrySwitchToHouseholdOnLot(lotGuid, targetHhGuid, lotInfo, out string msg))
            {
                UnitEditorWindow.Instance?.ShowNotificationToast(msg);
            }
            else
            {
                UnitEditorWindow.Instance?.ShowAccessToast(msg);
            }
        }
    }
}
