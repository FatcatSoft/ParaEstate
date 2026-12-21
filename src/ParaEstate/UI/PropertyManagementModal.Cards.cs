using System;
using System.Collections.Generic;
using System.Linq;
using ParaEstate.Models;
using ParaEstate.Services;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ParaEstate.UI
{
    public partial class PropertyManagementModal
    {
        private void BuildRightDetailPane(Transform parent, PropertyUnit unit)
        {
            var rightCol = new GameObject("RightColumn", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            rightCol.transform.SetParent(parent, false);
            var rightLe = rightCol.GetComponent<LayoutElement>();
            rightLe.minWidth = 500f;
            rightLe.flexibleWidth = 1f;

            var rvl = rightCol.GetComponent<VerticalLayoutGroup>();
            rvl.childControlWidth = true;
            rvl.childControlHeight = true;
            rvl.childForceExpandWidth = true;
            rvl.childForceExpandHeight = true;

            NativeUIStyles.CreateVerticalScrollView(
                rightCol.transform,
                "DetailScroll",
                minHeight: 300f,
                preferredHeight: 460f,
                flexibleHeight: 1f,
                spacing: 10f,
                out RectTransform detailContent);

            BuildOverviewAndSaleCard(detailContent, unit);
            BuildLeaseManagementCard(detailContent, unit);

            if (unit.Category == UnitCategory.Commercial)
            {
                BuildCommercialManagementCard(detailContent, unit);
            }
        }

        private void BuildOverviewAndSaleCard(Transform parent, PropertyUnit unit)
        {
            var card = NativeUIStyles.CreateBox(parent, "OverviewCard", NativeUIStyles.SectionBgColor, 0f);
            var vl = card.AddComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(12, 12, 10, 10);
            vl.spacing = 8f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;

            NativeUIStyles.CreateText(card.transform, "SecTitle", Loc.T("mgmt.section_overview"), 14f, FontStyles.Bold, Color.white);

            // Rename row
            var nameRow = new GameObject("NameRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            nameRow.transform.SetParent(card.transform, false);
            var nhl = nameRow.GetComponent<HorizontalLayoutGroup>();
            nhl.spacing = 8f;
            nhl.childAlignment = TextAnchor.MiddleLeft;
            nhl.childControlWidth = true;
            nhl.childControlHeight = true;
            nhl.childForceExpandWidth = false;

            NativeUIStyles.CreateText(nameRow.transform, "NameLbl", Loc.T("editor.label_name"), 12.5f, FontStyles.Normal, NativeUIStyles.MutedTextColor, wordWrap: false);
            NativeUIStyles.CreateInputField(
                nameRow.transform,
                "UnitNameField",
                unit.DisplayName,
                Loc.T("divider.placeholder_unit_name"),
                width: 0f,
                height: 30f,
                onEndEdit: val =>
                {
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        unit.DisplayName = val.Trim();
                        Plugin.SaveService.SaveCurrent();
                        RebuildModalUI();
                    }
                });

            // Metrics + Market Sale row (price strictly calculated from real structure/furnishings/land)
            var statsRow = new GameObject("StatsRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            statsRow.transform.SetParent(card.transform, false);
            var shl = statsRow.GetComponent<HorizontalLayoutGroup>();
            shl.spacing = 10f;
            shl.childAlignment = TextAnchor.MiddleLeft;
            shl.childControlWidth = true;
            shl.childControlHeight = true;
            shl.childForceExpandWidth = false;

            float area = Plugin.ZoneRegistry.CalculateUnitSurfaceArea(_lotGuid, unit);
            var (rooms, beds, baths) = Plugin.ZoneRegistry.GetUnitRoomCounts(_lotGuid, unit);
            int marketValue = Plugin.ZoneRegistry.CalculateUnitEstimatedValue(_lotGuid, unit);

            var metricsTxt = NativeUIStyles.CreateText(
                statsRow.transform,
                "MetricsSummary",
                Loc.T("mgmt.metrics_line", $"{area:0.#}", rooms, beds, baths, $"{marketValue:N0}"),
                12f,
                FontStyles.Normal,
                NativeUIStyles.MutedTextColor);
            metricsTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            bool isActivelyRented = unit.Occupancy == OccupancyStatus.Rented && unit.Lease?.TenantHouseholdGuid != 0;
            NativeUIStyles.CreateButton(
                statsRow.transform,
                "BtnSellUnitModal",
                Loc.T("lot_info.btn_sell_confirm", $"{marketValue:N0}"),
                NativeUIStyles.DangerCoralColor,
                30f,
                () =>
                {
                    NativeUIStyles.ShowConfirmation(
                        Loc.T("lot_info.confirm_sell_title"),
                        Loc.T("lot_info.confirm_sell_body", unit.DisplayName, $"{marketValue:N0}"),
                        Loc.T("lot_info.btn_sell_confirm", $"{marketValue:N0}"),
                        NativeUIStyles.DangerCoralColor,
                        () =>
                        {
                            if (Plugin.Ownership.TrySellUnit(_lotGuid, unit, out string msg))
                            {
                                UnitEditorWindow.Instance?.ShowAccessToast(msg);
                                RebuildModalUI();
                                RefreshLotInfoIfOpen();
                            }
                            else
                            {
                                _statusBanner = msg;
                                RebuildModalUI();
                            }
                        });
                },
                width: 118f,
                fontSize: 11.5f,
                interactable: !isActivelyRented);

            // Primary Home indicator / selector for controlled Residential units
            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            bool canBePrimaryHome = currentHh != 0 &&
                                    unit.Category == UnitCategory.Residential &&
                                    unit.GetEffectiveControllerHouseholdGuid() == currentHh;
            if (canBePrimaryHome)
            {
                bool isPrimaryUnit = Plugin.Ownership.IsPrimaryHome(currentHh, _lotGuid, unit.UnitId);
                if (isPrimaryUnit)
                {
                    var badgeBox = NativeUIStyles.CreateBox(card.transform, "PrimaryHomeBadgeModal", NativeUIStyles.HeaderBgColor, 26f);
                    var bhl = badgeBox.AddComponent<HorizontalLayoutGroup>();
                    bhl.padding = new RectOffset(10, 10, 3, 3);
                    bhl.childControlWidth = true;
                    bhl.childControlHeight = true;
                    NativeUIStyles.CreateText(
                        badgeBox.transform,
                        "PrimaryHomeBadgeTxt",
                        Loc.T("lot_info.badge_primary_home"),
                        12f,
                        FontStyles.Bold,
                        NativeUIStyles.GoldAccentColor,
                        TextAlignmentOptions.Center);
                }
                else
                {
                    NativeUIStyles.CreateButton(
                        card.transform,
                        "BtnSetPrimaryHomeModal",
                        Loc.T("lot_info.btn_set_primary_home"),
                        NativeUIStyles.BuyTealColor,
                        30f,
                        () =>
                        {
                            if (Plugin.Ownership.TrySetPrimaryHome(currentHh, _lotGuid, unit.UnitId, out string msg))
                            {
                                UnitEditorWindow.Instance?.ShowNotificationToast(msg);
                                _statusBanner = msg;
                                RebuildModalUI();
                                RefreshLotInfoIfOpen();
                            }
                            else
                            {
                                _statusBanner = msg;
                                RebuildModalUI();
                            }
                        },
                        fontSize: 12f);
                }
            }
        }

        private void BuildLeaseManagementCard(Transform parent, PropertyUnit unit)
        {
            var card = NativeUIStyles.CreateBox(parent, "LeaseCard", NativeUIStyles.SectionBgColor, 0f);
            var vl = card.AddComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(12, 12, 10, 10);
            vl.spacing = 8f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;

            NativeUIStyles.CreateText(card.transform, "LeaseTitle", Loc.T("mgmt.section_lease"), 14f, FontStyles.Bold, Color.white);

            // Primary Home cannot be listed for rent while designated as the household's primary residence.
            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            bool isPrimaryHome = currentHh != 0 &&
                                 unit.OwnerHouseholdGuid == currentHh &&
                                 Plugin.Ownership.IsPrimaryHome(currentHh, _lotGuid, unit.UnitId);

            // Case 1: Active Lease with a Tenant
            if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease != null && unit.Lease.TenantHouseholdGuid != 0)
            {
                string tenantName = Plugin.Ownership.GetHouseholdDisplayName(unit.Lease.TenantHouseholdGuid);
                string nextDue = Plugin.Leases.FormatTimeUntilNextRent(unit.Lease);
                int deposit = Math.Max(0, unit.Lease.SecurityDeposit);
                bool hasMissed = unit.Lease.MissedPayments > 0;

                var activeBox = NativeUIStyles.CreateBox(card.transform, "ActiveTenantBox", NativeUIStyles.RowBgColor, 0f);
                var avl = activeBox.AddComponent<VerticalLayoutGroup>();
                avl.padding = new RectOffset(10, 10, 8, 8);
                avl.spacing = 6f;
                avl.childControlWidth = true;
                avl.childControlHeight = true;

                BuildHouseholdPortraitsRow(activeBox.transform, unit.Lease.TenantHouseholdGuid, avatarSize: 42f, maxPortraits: 8);

                NativeUIStyles.CreateText(
                    activeBox.transform,
                    "TenantHeadline",
                    Loc.T("mgmt.active_tenant_name", tenantName),
                    13.5f,
                    FontStyles.Bold,
                    Color.white);

                NativeUIStyles.CreateText(
                    activeBox.transform,
                    "LeaseTermsLine",
                    Loc.T("mgmt.active_lease_terms", $"{unit.Lease.RentPerPeriod:N0}", unit.Lease.PeriodDays, nextDue, $"{deposit:N0}"),
                    12f,
                    FontStyles.Normal,
                    NativeUIStyles.MutedTextColor);

                string standingText = hasMissed
                    ? Loc.T("mgmt.standing_overdue", unit.Lease.MissedPayments, LeaseService.MaxMissedPaymentsBeforeEviction)
                    : Loc.T("mgmt.standing_good");

                NativeUIStyles.CreateText(
                    activeBox.transform,
                    "StandingLine",
                    standingText,
                    12f,
                    FontStyles.Bold,
                    hasMissed ? NativeUIStyles.WarningOrangeColor : NativeUIStyles.PositiveGreenColor);

                NativeUIStyles.CreateButton(
                    card.transform,
                    "BtnTerminateLease",
                    Loc.T("mgmt.btn_terminate_lease"),
                    NativeUIStyles.DangerCoralColor,
                    34f,
                    () =>
                    {
                        if (hasMissed && deposit > 0)
                        {
                            // Overdue tenant: landlord can choose to refund or forfeit deposit!
                            NativeUIStyles.ShowConfirmation(
                                Loc.T("mgmt.confirm_evict_title"),
                                Loc.T("mgmt.confirm_evict_overdue_body", tenantName, $"{deposit:N0}"),
                                Loc.T("mgmt.btn_evict_keep_deposit", $"{deposit:N0}"),
                                NativeUIStyles.DangerCoralColor,
                                () =>
                                {
                                    if (Plugin.Leases.TryEndLease(_lotGuid, unit, relistForRent: false, forfeitDeposit: true, out _statusBanner))
                                        UnitEditorWindow.Instance?.ShowNotificationToast(_statusBanner);
                                    RebuildModalUI();
                                    RefreshLotInfoIfOpen();
                                },
                                secondaryLabel: Loc.T("mgmt.btn_end_refund_deposit"),
                                secondaryColor: NativeUIStyles.RentAmberColor,
                                onSecondary: () =>
                                {
                                    if (Plugin.Leases.TryEndLease(_lotGuid, unit, relistForRent: false, forfeitDeposit: false, out _statusBanner))
                                        UnitEditorWindow.Instance?.ShowNotificationToast(_statusBanner);
                                    RebuildModalUI();
                                    RefreshLotInfoIfOpen();
                                });
                        }
                        else
                        {
                            NativeUIStyles.ShowConfirmation(
                                Loc.T("mgmt.confirm_evict_title"),
                                Loc.T("mgmt.confirm_end_lease_body", tenantName, $"{deposit:N0}"),
                                Loc.T("mgmt.btn_terminate_lease"),
                                NativeUIStyles.DangerCoralColor,
                                () =>
                                {
                                    if (Plugin.Leases.TryEndLease(_lotGuid, unit, relistForRent: false, forfeitDeposit: false, out _statusBanner))
                                        UnitEditorWindow.Instance?.ShowNotificationToast(_statusBanner);
                                    RebuildModalUI();
                                    RefreshLotInfoIfOpen();
                                });
                        }
                    });

                return;
            }

            // Case 1b: Primary Home (cannot be rented out while designated as Primary Home)
            if (isPrimaryHome)
            {
                var infoBox = NativeUIStyles.CreateBox(card.transform, "PrimaryHomeNoRentBox", NativeUIStyles.RowBgColor, 0f);
                var ivl = infoBox.AddComponent<VerticalLayoutGroup>();
                ivl.padding = new RectOffset(10, 10, 8, 8);
                ivl.childControlWidth = true;
                ivl.childControlHeight = true;
                NativeUIStyles.CreateText(
                    infoBox.transform,
                    "PrimaryHomeNoRentTxt",
                    Loc.T("lease.cannot_rent_primary_home"),
                    12f,
                    FontStyles.Normal,
                    NativeUIStyles.GoldAccentColor);
                return;
            }

            // Case 2: Vacant / Listed For Rent — Habitability Checklist (for Residential) + 3 Inputs + Suggested Button
            UnitAmenitiesReport? amenities = null;
            if (unit.Category == UnitCategory.Residential)
            {
                amenities = Plugin.ZoneRegistry.InspectUnitAmenities(_lotGuid, unit);
                BuildAmenitiesChecklistBox(card.transform, amenities);
            }

            int baseSuggested = Plugin.Leases.CalculateBaseSuggestedRent(_lotGuid, unit);

            var inputsRow = new GameObject("LeaseInputsRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            inputsRow.transform.SetParent(card.transform, false);
            var ihl = inputsRow.GetComponent<HorizontalLayoutGroup>();
            ihl.spacing = 10f;
            ihl.childAlignment = TextAnchor.LowerLeft;
            ihl.childControlWidth = true;
            ihl.childControlHeight = true;
            ihl.childForceExpandWidth = true;
            ihl.childForceExpandHeight = false;

            TMP_InputField CreateLabeledFieldColumn(string colName, string headerText, string value, string placeholder, Action<string> onChange, bool rebuildOnEndEdit)
            {
                var col = new GameObject(colName, typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
                col.transform.SetParent(inputsRow.transform, false);
                col.GetComponent<LayoutElement>().flexibleWidth = 1f;

                var cvl = col.GetComponent<VerticalLayoutGroup>();
                cvl.spacing = 3f;
                cvl.childControlWidth = true;
                cvl.childControlHeight = true;
                cvl.childForceExpandWidth = true;
                cvl.childForceExpandHeight = false;

                NativeUIStyles.CreateText(col.transform, "Header", headerText, 11.5f, FontStyles.Bold, NativeUIStyles.MutedTextColor, TextAlignmentOptions.Left, wordWrap: false);
                var field = NativeUIStyles.CreateInputField(
                    col.transform,
                    "Input",
                    value,
                    placeholder,
                    width: 0f,
                    height: 30f,
                    contentType: TMP_InputField.ContentType.IntegerNumber,
                    onEndEdit: v =>
                    {
                        onChange(v);
                        if (rebuildOnEndEdit)
                            RebuildModalUI();
                    });
                field.onValueChanged.AddListener(v => onChange(v));
                return field;
            }

            CreateLabeledFieldColumn("ColRent", Loc.T("mgmt.col_rent"), _draftRent, baseSuggested.ToString(), v => _draftRent = v, rebuildOnEndEdit: true);
            CreateLabeledFieldColumn("ColDays", Loc.T("mgmt.col_period_days"), _draftDays, "7", v => _draftDays = v, rebuildOnEndEdit: true);
            CreateLabeledFieldColumn("ColDeposit", Loc.T("mgmt.col_deposit"), _draftDeposit, baseSuggested.ToString(), v => _draftDeposit = v, rebuildOnEndEdit: false);

            int parsedRent = int.TryParse(_draftRent, out int rVal) && rVal > 0 ? rVal : baseSuggested;
            int parsedDays = int.TryParse(_draftDays, out int dVal) && dVal > 0 ? dVal : LeaseService.DefaultPeriodDays;
            int parsedDep = int.TryParse(_draftDeposit, out int depVal) && depVal >= 0 ? depVal : Plugin.Leases.CalculateSuggestedDeposit(parsedRent);

            // Fairness indicator + Suggested Rent button on a dedicated clean row
            var fairnessRow = new GameObject("FairnessAndSuggestedRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            fairnessRow.transform.SetParent(card.transform, false);
            var fhl = fairnessRow.GetComponent<HorizontalLayoutGroup>();
            fhl.spacing = 8f;
            fhl.childAlignment = TextAnchor.MiddleLeft;
            fhl.childControlWidth = true;
            fhl.childControlHeight = true;
            fhl.childForceExpandWidth = false;

            var fairness = Plugin.Leases.EvaluateRentFairness(_lotGuid, unit, parsedRent, parsedDays);
            var (fairnessLabel, fairnessColor) = FormatFairnessIndicator(fairness);
            var fairTxt = NativeUIStyles.CreateText(fairnessRow.transform, "FairnessLabel", fairnessLabel, 11.5f, FontStyles.Bold, fairnessColor);
            fairTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            NativeUIStyles.CreateButton(
                fairnessRow.transform,
                "BtnUseSuggested",
                Loc.T("mgmt.btn_suggested_rent", $"{baseSuggested:N0}"),
                NativeUIStyles.NeutralButtonColor,
                28f,
                () =>
                {
                    _draftRent = baseSuggested.ToString();
                    _draftDays = LeaseService.DefaultPeriodDays.ToString();
                    _draftDeposit = Plugin.Leases.CalculateSuggestedDeposit(baseSuggested).ToString();
                    RebuildModalUI();
                },
                width: 155f,
                fontSize: 11f);

            // Listing action buttons
            var listBtnRow = new GameObject("ListButtonsRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            listBtnRow.transform.SetParent(card.transform, false);
            var lbhl = listBtnRow.GetComponent<HorizontalLayoutGroup>();
            lbhl.spacing = 8f;
            lbhl.childControlWidth = true;
            lbhl.childControlHeight = true;
            lbhl.childForceExpandWidth = true;

            bool isListed = unit.Occupancy == OccupancyStatus.ForRent;
            NativeUIStyles.CreateButton(
                listBtnRow.transform,
                "BtnPublishOrUpdateRent",
                Loc.T(isListed ? "mgmt.btn_update_listing" : "mgmt.btn_publish_rent"),
                NativeUIStyles.RentAmberColor,
                32f,
                () =>
                {
                    if (!Plugin.Leases.TryListForRent(_lotGuid, unit, parsedRent, parsedDays, parsedDep, out _statusBanner))
                        UnitEditorWindow.Instance?.ShowAccessToast(_statusBanner);
                    RebuildModalUI();
                    RefreshLotInfoIfOpen();
                },
                fontSize: 12f);

            if (isListed)
            {
                NativeUIStyles.CreateButton(
                    listBtnRow.transform,
                    "BtnUnlistRent",
                    Loc.T("mgmt.btn_unlist_rent"),
                    NativeUIStyles.NeutralButtonColor,
                    32f,
                    () =>
                    {
                        if (Plugin.Leases.TryCancelForRent(_lotGuid, unit, out _statusBanner))
                            UnitEditorWindow.Instance?.ShowNotificationToast(_statusBanner);
                        RebuildModalUI();
                        RefreshLotInfoIfOpen();
                    },
                    fontSize: 12f);
            }

            // Candidate NPC Tenants sub-section when listed ForRent
            if (isListed)
            {
                BuildCandidateTenantsBox(card.transform, unit);
            }
        }

        private static void BuildAmenitiesChecklistBox(Transform parent, UnitAmenitiesReport amenities)
        {
            var box = NativeUIStyles.CreateBox(parent, "AmenitiesBox", NativeUIStyles.RowBgColor, 0f);
            var vl = box.AddComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(10, 10, 8, 8);
            vl.spacing = 4f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;

            string titleText = amenities.IsHabitableForRent
                ? Loc.T("mgmt.amenities_ready", Math.Max(1, amenities.BedCapacity))
                : Loc.T("mgmt.amenities_missing_title");

            NativeUIStyles.CreateText(
                box.transform,
                "AmenitiesTitle",
                titleText,
                12f,
                FontStyles.Bold,
                amenities.IsHabitableForRent ? NativeUIStyles.PositiveGreenColor : NativeUIStyles.WarningOrangeColor);

            string ItemMark(bool ok, string label) => ok ? $"<color=#6CE08A>✓ {label}</color>" : $"<color=#FF7A7A>✗ {label}</color>";

            string bedLabel = amenities.HasBed
                ? $"{Loc.T("amenity.bed")} ({Math.Max(1, amenities.BedCapacity)})"
                : Loc.T("amenity.bed");

            string checklistLine = string.Join("   ", new[]
            {
                ItemMark(amenities.HasShowerOrTub, Loc.T("amenity.shower")),
                ItemMark(amenities.HasToilet, Loc.T("amenity.toilet")),
                ItemMark(amenities.HasSink, Loc.T("amenity.sink")),
                ItemMark(amenities.HasKitchen, Loc.T("amenity.kitchen")),
                ItemMark(amenities.HasBed, bedLabel)
            });

            NativeUIStyles.CreateText(
                box.transform,
                "AmenitiesRow",
                checklistLine,
                11.5f,
                FontStyles.Normal,
                Color.white,
                TextAlignmentOptions.Left,
                wordWrap: true);
        }

        private static void BuildHouseholdPortraitsRow(Transform parent, ulong householdGuid, float avatarSize, int maxPortraits)
        {
            if (householdGuid == 0 || HouseholdManager.Instance == null || AssetManager.Instance == null)
                return;

            var hh = HouseholdManager.Instance.GetHouseholdByGUID(householdGuid);
            var charGuids = hh?.Data?.Characters;
            if (charGuids == null || charGuids.Count == 0)
                return;

            var portraits = new List<(Sprite Sprite, Color BgColor)>();
            int limit = Math.Min(charGuids.Count, maxPortraits);
            for (int i = 0; i < limit; i++)
            {
                var ch = AssetManager.Instance.GetCharacter(charGuids[i]);
                var sprite = ch?.ThumbnailSprite;
                if (sprite == null)
                    continue;

                Color bg = NativeUIStyles.HeaderBgColor;
                try
                {
                    if (CharacterManager.Instance != null && ch != null)
                        bg = CharacterManager.Instance.GetColorToDisplayOnCharacterThumbnail(ch, false);
                }
                catch (Exception ex)
                {
                    // Fallback to neutral header background if color lookup fails.
                    Plugin.LogVerbose("PropertyManagementModal", ex);
                }

                portraits.Add((sprite, bg));
            }

            if (portraits.Count == 0)
                return;

            var stripGo = new GameObject("PortraitsStrip", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            stripGo.transform.SetParent(parent, false);
            var hl = stripGo.GetComponent<HorizontalLayoutGroup>();
            hl.spacing = 4f;
            hl.childAlignment = TextAnchor.MiddleLeft;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = false;
            hl.childForceExpandHeight = false;

            var stripLe = stripGo.GetComponent<LayoutElement>();
            stripLe.minHeight = avatarSize;
            stripLe.preferredHeight = avatarSize;
            stripLe.flexibleWidth = 0f;

            for (int i = 0; i < portraits.Count; i++)
            {
                var (sprite, bgColor) = portraits[i];

                var frameGo = new GameObject($"Portrait_{i}", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(LayoutElement));
                frameGo.transform.SetParent(stripGo.transform, false);
                NativeUIStyles.ApplyRoundedBackground(frameGo.GetComponent<Image>(), bgColor);
                var frameLe = frameGo.GetComponent<LayoutElement>();
                frameLe.minWidth = avatarSize;
                frameLe.preferredWidth = avatarSize;
                frameLe.minHeight = avatarSize;
                frameLe.preferredHeight = avatarSize;

                var imgGo = new GameObject("Avatar", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                imgGo.transform.SetParent(frameGo.transform, false);
                var imgRt = imgGo.GetComponent<RectTransform>();
                imgRt.anchorMin = Vector2.zero;
                imgRt.anchorMax = Vector2.one;
                imgRt.offsetMin = new Vector2(2f, 2f);
                imgRt.offsetMax = new Vector2(-2f, -2f);

                var img = imgGo.GetComponent<Image>();
                img.sprite = sprite;
                img.preserveAspect = true;
                img.raycastTarget = false;
            }
        }

        private void BuildCandidateTenantsBox(Transform parent, PropertyUnit unit)
        {
            var box = NativeUIStyles.CreateBox(parent, "CandidatesBox", NativeUIStyles.RowBgColor, 0f);
            var vl = box.AddComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(10, 10, 8, 8);
            vl.spacing = 7f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;

            var headerRow = new GameObject("CandHeaderRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            headerRow.transform.SetParent(box.transform, false);
            var hhl = headerRow.GetComponent<HorizontalLayoutGroup>();
            hhl.spacing = 8f;
            hhl.childAlignment = TextAnchor.MiddleLeft;
            hhl.childControlWidth = true;
            hhl.childControlHeight = true;
            hhl.childForceExpandWidth = false;

            var titleTxt = NativeUIStyles.CreateText(headerRow.transform, "CandTitle", Loc.T("mgmt.candidates_title"), 12.5f, FontStyles.Bold, Color.white);
            titleTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            NativeUIStyles.CreateButton(
                headerRow.transform,
                "BtnFilterUnhoused",
                Loc.T(_onlyUnhousedCandidates ? "mgmt.filter_unhoused_on" : "mgmt.filter_unhoused_off"),
                _onlyUnhousedCandidates ? NativeUIStyles.BuyTealColor : NativeUIStyles.NeutralButtonColor,
                24f,
                () =>
                {
                    _onlyUnhousedCandidates = !_onlyUnhousedCandidates;
                    RebuildModalUI();
                },
                width: 158f,
                fontSize: 10.5f);

            var candidates = Plugin.Leases.GetCandidateTenantHouseholds(_lotGuid, unit, _onlyUnhousedCandidates);
            if (candidates.Count == 0)
            {
                NativeUIStyles.CreateText(
                    box.transform,
                    "NoCandidatesMsg",
                    Loc.T(_onlyUnhousedCandidates ? "mgmt.no_unhoused_candidates_hint" : "mgmt.no_candidates_hint"),
                    11.5f,
                    FontStyles.Italic,
                    NativeUIStyles.MutedTextColor);
                return;
            }

            int rent = unit.Lease?.RentPerPeriod ?? 0;
            foreach (var candidate in candidates)
            {
                var row = new GameObject($"Cand_{candidate.GUID}", typeof(RectTransform), typeof(HorizontalLayoutGroup));
                row.transform.SetParent(box.transform, false);
                var hl = row.GetComponent<HorizontalLayoutGroup>();
                hl.spacing = 8f;
                hl.childAlignment = TextAnchor.MiddleLeft;
                hl.childControlWidth = true;
                hl.childControlHeight = true;
                hl.childForceExpandWidth = false;

                BuildHouseholdPortraitsRow(row.transform, candidate.GUID, avatarSize: 34f, maxPortraits: 4);

                string hhName = candidate.Data?.GetHouseholdName() ?? Loc.T("ownership.household_fallback", candidate.GUID);
                LeaseService.HasValidPlayableMembers(candidate, out int memberCount);
                if (memberCount <= 0)
                    memberCount = Mathf.Max(1, candidate.Data?.Characters?.Count ?? 1);

                bool hasHomeInTown = Plugin.Leases.TryGetHouseholdExistingTownHome(candidate, out string homeLabel, out _);

                var infoCol = new GameObject("CandInfoCol", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
                infoCol.transform.SetParent(row.transform, false);
                infoCol.GetComponent<LayoutElement>().flexibleWidth = 1f;
                var ivl = infoCol.GetComponent<VerticalLayoutGroup>();
                ivl.spacing = 2f;
                ivl.childControlWidth = true;
                ivl.childControlHeight = true;
                ivl.childForceExpandWidth = true;
                ivl.childForceExpandHeight = false;

                NativeUIStyles.CreateText(
                    infoCol.transform,
                    "CandName",
                    Loc.T("mgmt.candidate_row", hhName, memberCount),
                    12.5f,
                    FontStyles.Bold,
                    Color.white,
                    wordWrap: true);

                string housingLine;
                Color housingColor;
                if (!hasHomeInTown)
                {
                    housingLine = Loc.T("mgmt.candidate_homeless");
                    housingColor = NativeUIStyles.PositiveGreenColor;
                }
                else if (!string.IsNullOrWhiteSpace(homeLabel))
                {
                    housingLine = Loc.T("mgmt.candidate_owns_home_addr", homeLabel);
                    housingColor = NativeUIStyles.GoldAccentColor;
                }
                else
                {
                    housingLine = Loc.T("mgmt.candidate_other_lot");
                    housingColor = NativeUIStyles.GoldAccentColor;
                }

                NativeUIStyles.CreateText(
                    infoCol.transform,
                    "CandHousingStatus",
                    housingLine,
                    11f,
                    FontStyles.Normal,
                    housingColor,
                    wordWrap: true);

                ulong candidateGuid = candidate.GUID;
                void AcceptNow()
                {
                    if (Plugin.Leases.TryAcceptTenantCandidate(_lotGuid, unit, candidateGuid, out _statusBanner))
                    {
                        UnitEditorWindow.Instance?.ShowNotificationToast(_statusBanner);
                    }
                    RebuildModalUI();
                    RefreshLotInfoIfOpen();
                }

                NativeUIStyles.CreateButton(
                    row.transform,
                    "BtnAcceptCandidate",
                    Loc.T("mgmt.btn_accept_tenant", $"{rent:N0}"),
                    hasHomeInTown ? NativeUIStyles.RentAmberColor : NativeUIStyles.BuyTealColor,
                    30f,
                    () =>
                    {
                        if (hasHomeInTown)
                        {
                            string body = !string.IsNullOrWhiteSpace(homeLabel)
                                ? Loc.T("mgmt.confirm_accept_homeowner_addr_body", hhName, homeLabel, unit.DisplayName)
                                : Loc.T("mgmt.confirm_accept_homeowner_body", hhName, unit.DisplayName);

                            NativeUIStyles.ShowConfirmation(
                                Loc.T("mgmt.confirm_accept_homeowner_title"),
                                body,
                                Loc.T("mgmt.btn_confirm_accept_homeowner"),
                                NativeUIStyles.RentAmberColor,
                                AcceptNow);
                        }
                        else
                        {
                            AcceptNow();
                        }
                    },
                    width: 155f,
                    fontSize: 11.5f);
            }
        }

        private void BuildCommercialManagementCard(Transform parent, PropertyUnit unit)
        {
            var card = NativeUIStyles.CreateBox(parent, "CommercialCard", NativeUIStyles.SectionBgColor, 0f);
            var vl = card.AddComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(12, 12, 10, 10);
            vl.spacing = 8f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;

            NativeUIStyles.CreateText(card.transform, "ComTitle", Loc.T("mgmt.section_commercial"), 14f, FontStyles.Bold, Color.white);

            string statusLineText;
            Color statusLineColor;
            if (unit.IsOfficeOrCompany)
            {
                statusLineText = Loc.T("commercial.label_activity_type");
                statusLineColor = NativeUIStyles.MutedTextColor;
            }
            else
            {
                bool isOpen = Plugin.MixedUse.IsCommercialUnitOpen(unit);
                string statusBadge = Loc.T(isOpen ? "editor.business_open" : "editor.business_closed");
                string hours = Plugin.MixedUse.FormatOpeningHours(unit);
                statusLineText = Loc.T("editor.label_business_status", statusBadge, hours);
                statusLineColor = isOpen ? NativeUIStyles.PositiveGreenColor : NativeUIStyles.MutedTextColor;
            }

            var typeRow = new GameObject("TypeRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            typeRow.transform.SetParent(card.transform, false);
            var thl = typeRow.GetComponent<HorizontalLayoutGroup>();
            thl.spacing = 8f;
            thl.childAlignment = TextAnchor.MiddleLeft;
            thl.childControlWidth = true;
            thl.childControlHeight = true;
            thl.childForceExpandWidth = false;

            var statusTxt = NativeUIStyles.CreateText(
                typeRow.transform,
                "BusinessHoursStatus",
                statusLineText,
                12f,
                FontStyles.Normal,
                statusLineColor);
            statusTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            NativeUIStyles.CreateButton(
                typeRow.transform,
                "BtnVenueDropdown",
                $"{Plugin.MixedUse.GetCommercialTypeLabel(unit)} {(_showVenueDropdown ? "▲" : "▼")}",
                unit.IsOfficeOrCompany ? NativeUIStyles.BuyTealColor : NativeUIStyles.PrimaryBlueColor,
                30f,
                () =>
                {
                    _showVenueDropdown = !_showVenueDropdown;
                    if (_showVenueDropdown)
                        _showCompanyDropdown = false;
                    RebuildModalUI();
                },
                width: 220f,
                fontSize: 11.5f);

            if (_showVenueDropdown)
            {
                var dropBox = NativeUIStyles.CreateBox(card.transform, "VenueDropdownList", NativeUIStyles.HeaderBgColor, 0f);
                var dvl = dropBox.AddComponent<VerticalLayoutGroup>();
                dvl.padding = new RectOffset(8, 8, 6, 6);
                dvl.spacing = 4f;
                dvl.childControlWidth = true;
                dvl.childControlHeight = true;

                NativeUIStyles.CreateButton(
                    dropBox.transform,
                    "VenueOpt_OfficeCompany",
                    Loc.T("commercial.type_office_company"),
                    unit.IsOfficeOrCompany ? NativeUIStyles.BuyTealColor : NativeUIStyles.NeutralButtonColor,
                    26f,
                    () =>
                    {
                        unit.IsOfficeOrCompany = true;
                        unit.CommercialLotTypeGuid = 0;
                        if (NativeUIStyles.IsAutoDefaultUnitName(unit.DisplayName) &&
                            Plugin.SaveService.CurrentState.Lots.TryGetValue(_lotGuid, out var ld))
                        {
                            unit.DisplayName = NativeUIStyles.GetDefaultUnitName(ld, unit.Category, true);
                        }
                        _showVenueDropdown = false;
                        Plugin.SaveService.SaveCurrent();
                        RebuildModalUI();
                        RefreshLotInfoIfOpen();
                    },
                    fontSize: 11.5f);

                NativeUIStyles.CreateButton(
                    dropBox.transform,
                    "VenueOpt_Custom",
                    Loc.T("mixed_use.custom_commercial"),
                    !unit.IsOfficeOrCompany && unit.CommercialLotTypeGuid == 0 ? NativeUIStyles.BuyTealColor : NativeUIStyles.NeutralButtonColor,
                    26f,
                    () =>
                    {
                        unit.IsOfficeOrCompany = false;
                        unit.CommercialLotTypeGuid = 0;
                        if (NativeUIStyles.IsAutoDefaultUnitName(unit.DisplayName) &&
                            Plugin.SaveService.CurrentState.Lots.TryGetValue(_lotGuid, out var ld))
                        {
                            unit.DisplayName = NativeUIStyles.GetDefaultUnitName(ld, unit.Category, false);
                        }
                        _showVenueDropdown = false;
                        Plugin.SaveService.SaveCurrent();
                        RebuildModalUI();
                        RefreshLotInfoIfOpen();
                    },
                    fontSize: 11.5f);

                var types = Plugin.MixedUse.GetAvailableCommercialLotTypes();
                types.Sort((a, b) => string.Compare(
                    MixedUseLotService.GetLocalizedLotTypeName(a),
                    MixedUseLotService.GetLocalizedLotTypeName(b),
                    System.StringComparison.OrdinalIgnoreCase));
                for (int i = 0; i < types.Count; i++)
                {
                    var lt = types[i];
                    string ltName = MixedUseLotService.GetLocalizedLotTypeName(lt);
                    ulong capturedGuid = lt.GUID;
                    NativeUIStyles.CreateButton(
                        dropBox.transform,
                        $"VenueOpt_{lt.GUID}",
                        ltName,
                        !unit.IsOfficeOrCompany && unit.CommercialLotTypeGuid == capturedGuid ? NativeUIStyles.BuyTealColor : NativeUIStyles.NeutralButtonColor,
                        26f,
                        () =>
                        {
                            unit.IsOfficeOrCompany = false;
                            unit.CommercialLotTypeGuid = capturedGuid;
                            if (NativeUIStyles.IsAutoDefaultUnitName(unit.DisplayName) &&
                                Plugin.SaveService.CurrentState.Lots.TryGetValue(_lotGuid, out var ld))
                            {
                                unit.DisplayName = NativeUIStyles.GetDefaultUnitName(ld, unit.Category, false);
                            }
                            _showVenueDropdown = false;
                            Plugin.SaveService.SaveCurrent();
                            RebuildModalUI();
                            RefreshLotInfoIfOpen();
                        },
                        fontSize: 11.5f);
                }
            }

            // Optional company binding row (available for both Office/Company and public venues like Chez Maurice)
            {
                var companyRow = new GameObject("CompanyRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
                companyRow.transform.SetParent(card.transform, false);
                var chl = companyRow.GetComponent<HorizontalLayoutGroup>();
                chl.spacing = 8f;
                chl.childAlignment = TextAnchor.MiddleLeft;
                chl.childControlWidth = true;
                chl.childControlHeight = true;
                chl.childForceExpandWidth = false;

                var compLbl = NativeUIStyles.CreateText(
                    companyRow.transform,
                    "CompanyLabel",
                    Loc.T(unit.IsOfficeOrCompany ? "commercial.label_company" : "commercial.label_company_optional"),
                    12f,
                    FontStyles.Normal,
                    NativeUIStyles.MutedTextColor,
                    wordWrap: false);
                compLbl.gameObject.AddComponent<LayoutElement>().minWidth = unit.IsOfficeOrCompany ? 76f : 128f;

                var compBtn = NativeUIStyles.CreateButton(
                    companyRow.transform,
                    "BtnCompanyDropdown",
                    $"{Plugin.LotIntegrity.GetCompanyDisplayName(unit.AssignedCompanyGuid)} {(_showCompanyDropdown ? "▲" : "▼")}",
                    unit.AssignedCompanyGuid != 0 ? NativeUIStyles.BuyTealColor : NativeUIStyles.NeutralButtonColor,
                    30f,
                    () =>
                    {
                        _showCompanyDropdown = !_showCompanyDropdown;
                        if (_showCompanyDropdown)
                            _showVenueDropdown = false;
                        RebuildModalUI();
                    },
                    fontSize: 11.5f);
                compBtn.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

                if (_showCompanyDropdown)
                {
                    var cDropBox = NativeUIStyles.CreateBox(card.transform, "CompanyDropdownList", NativeUIStyles.HeaderBgColor, 0f);
                    var cvl = cDropBox.AddComponent<VerticalLayoutGroup>();
                    cvl.padding = new RectOffset(8, 8, 6, 6);
                    cvl.spacing = 4f;
                    cvl.childControlWidth = true;
                    cvl.childControlHeight = true;

                    NativeUIStyles.CreateButton(
                        cDropBox.transform,
                        "CompOpt_None",
                        Loc.T("commercial.company_none"),
                        unit.AssignedCompanyGuid == 0 ? NativeUIStyles.BuyTealColor : NativeUIStyles.NeutralButtonColor,
                        26f,
                        () =>
                        {
                            Plugin.LotIntegrity.AssignCompanyToUnit(_lotGuid, unit, 0, out _statusBanner);
                            _showCompanyDropdown = false;
                            RebuildModalUI();
                            RefreshLotInfoIfOpen();
                        },
                        fontSize: 11.5f);

                    var options = Plugin.LotIntegrity.GetCompanyOptions(_lotGuid, includeOtherLots: false);
                    for (int i = 0; i < options.Count; i++)
                    {
                        var opt = options[i];
                        ulong capturedGuid = opt.CompanyGuid;
                        string locTag = opt.IsOnCurrentLot ? Loc.T("commercial.tag_this_lot") : Loc.T("commercial.tag_free");
                        string btnLabel = $"{opt.DisplayName} ({locTag})";
                        Color btnColor = unit.AssignedCompanyGuid == capturedGuid
                            ? NativeUIStyles.BuyTealColor
                            : (opt.IsOnCurrentLot ? NativeUIStyles.PrimaryBlueColor : NativeUIStyles.NeutralButtonColor);

                        NativeUIStyles.CreateButton(
                            cDropBox.transform,
                            $"CompOpt_{capturedGuid}",
                            btnLabel,
                            btnColor,
                            26f,
                            () =>
                            {
                                Plugin.LotIntegrity.AssignCompanyToUnit(_lotGuid, unit, capturedGuid, out _statusBanner);
                                _showCompanyDropdown = false;
                                RebuildModalUI();
                                RefreshLotInfoIfOpen();
                            },
                            fontSize: 11.5f);
                    }
                }
            }

            // Custom hours row when using Custom Commercial (!IsOfficeOrCompany && CommercialLotTypeGuid == 0)
            if (!unit.IsOfficeOrCompany && unit.CommercialLotTypeGuid == 0)
            {
                var hoursRow = new GameObject("CustomHoursRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
                hoursRow.transform.SetParent(card.transform, false);
                var hhl = hoursRow.GetComponent<HorizontalLayoutGroup>();
                hhl.spacing = 8f;
                hhl.childAlignment = TextAnchor.MiddleLeft;
                hhl.childControlWidth = true;
                hhl.childControlHeight = true;
                hhl.childForceExpandWidth = false;

                NativeUIStyles.CreateText(hoursRow.transform, "OpenLbl", Loc.T("mgmt.label_open_hour"), 12f, FontStyles.Normal, NativeUIStyles.MutedTextColor, wordWrap: false);
                var openInput = NativeUIStyles.CreateInputField(hoursRow.transform, "OpenHourInput", _draftOpenHour, "8", 52f, 28f, TMP_InputField.ContentType.IntegerNumber, v => _draftOpenHour = v);
                openInput.onValueChanged.AddListener(v => _draftOpenHour = v);

                NativeUIStyles.CreateText(hoursRow.transform, "CloseLbl", Loc.T("mgmt.label_close_hour"), 12f, FontStyles.Normal, NativeUIStyles.MutedTextColor, wordWrap: false);
                var closeInput = NativeUIStyles.CreateInputField(hoursRow.transform, "CloseHourInput", _draftCloseHour, "22", 52f, 28f, TMP_InputField.ContentType.IntegerNumber, v => _draftCloseHour = v);
                closeInput.onValueChanged.AddListener(v => _draftCloseHour = v);

                NativeUIStyles.CreateButton(
                    hoursRow.transform,
                    "BtnApplyCustomHours",
                    Loc.T("editor.btn_apply"),
                    NativeUIStyles.PrimaryBlueColor,
                    28f,
                    () =>
                    {
                        if (float.TryParse(_draftOpenHour, out float oh) && float.TryParse(_draftCloseHour, out float ch))
                        {
                            unit.CommercialOpenHour = Mathf.Clamp(oh, 0f, 24f);
                            unit.CommercialCloseHour = Mathf.Clamp(ch, 0f, 24f);
                            Plugin.SaveService.SaveCurrent();
                            _statusBanner = Loc.T("mgmt.status_hours_saved", Plugin.MixedUse.FormatOpeningHours(unit));
                            RebuildModalUI();
                        }
                    },
                    width: 82f,
                    fontSize: 11.5f);
            }
        }

        private static (string Label, Color Color) FormatFairnessIndicator(RentFairnessTier tier)
        {
            return tier switch
            {
                RentFairnessTier.GreatDeal => (Loc.T("mgmt.fairness_great"), NativeUIStyles.PositiveGreenColor),
                RentFairnessTier.Fair => (Loc.T("mgmt.fairness_fair"), Color.white),
                RentFairnessTier.High => (Loc.T("mgmt.fairness_high"), NativeUIStyles.WarningOrangeColor),
                _ => (Loc.T("mgmt.fairness_overpriced"), NativeUIStyles.DangerCoralColor)
            };
        }

        private static string ResolveLotShortAddress(ulong lotGuid, int fallbackIndex)
        {
            try
            {
                ulong liveGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(lotGuid);
                var perim = ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(liveGuid != 0 ? liveGuid : lotGuid)
                    ?? ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(lotGuid);
                string addr = perim?.GetAddress() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(addr))
                    addr = LotManager.Instance?.GetLotByGUID(liveGuid != 0 ? liveGuid : lotGuid)?.GetAddress() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(addr))
                    return addr;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("PropertyManagementModal", ex);
            }

            return Loc.T("mgmt.lot_fallback_short", fallbackIndex);
        }

        private static List<PropertyUnit> GetPlayerOwnedUnits(LotMultiPropertyData lotData, ulong currentHh)
        {
            return lotData.Units
                .Where(u => u.Category != UnitCategory.Common &&
                            !u.IsTownOperated() &&
                            u.OwnerHouseholdGuid == currentHh)
                .ToList();
        }

        private static void RefreshLotInfoIfOpen()
        {
            try
            {
                var lotInfo = global::UI.Instance != null ? global::UI.GetOrNull<UILotInfo>(0, false) : null;
                if (lotInfo != null && lotInfo.IsVisible)
                    lotInfo.Refresh();
            }
            catch (Exception ex)
            {
                // Ignore if UILotInfo is not instantiated.
                Plugin.LogVerbose("PropertyManagementModal", ex);
            }
        }
    }
}
