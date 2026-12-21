using System;
using System.Collections.Generic;
using System.Linq;
using ParaEstate.Models;
using ParaEstate.Services;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ParaEstate.UI
{
    public partial class BuildPropertyDividerUI
    {
        public void RebuildPanelUI()
        {
            if (!_isOpen || _panelContentRoot == null || _activeLotGuid == 0)
                return;

            NativeUIStyles.ClearChildren(_panelContentRoot);
            Plugin.ZoneRegistry.RefreshLot(_activeLotGuid);

            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            bool fullOwner = Plugin.Ownership.CanHouseholdManageFullLot(_activeLotGuid, currentHh);
            bool hasLotData = Plugin.SaveService.CurrentState.Lots.TryGetValue(_activeLotGuid, out var lotData)
                && lotData != null
                && lotData.IsMultiPropertyEnabled;

            // 1. Header Bar
            BuildHeaderBar(fullOwner, hasLotData);

            if (!hasLotData || lotData == null)
            {
                BuildEnableMultiPropertyPrompt(currentHh);
                NativeUIStyles.CreateFloatingCornerCloseButton(_panelContentRoot, Close);
                ClearWorldOutlines();
                ForceRebuildPanel();
                return;
            }

            EnsureValidSelectedUnit();

            // 2. 3D Tools Bar
            BuildWorldToolsBar();

            // 3. Create Sub-Unit Section
            BuildCreateUnitSection(lotData, currentHh, fullOwner);

            // 4. Scrollable Units List
            BuildUnitsScrollSection(lotData, currentHh, fullOwner);

            // 5. Selected Unit Inspector (Name, Category, Merge, Open Landlord Modal)
            BuildSelectedUnitInspector(lotData, currentHh, fullOwner);

            // 6. Scrollable Rooms List on Lot (temporarily hidden — kept in code for future use)
            var zones = Plugin.ZoneRegistry.GetLotWallZones(_activeLotGuid);
            // BuildRoomsScrollSection(lotData, zones, currentHh, fullOwner);

            // 7. Feedback Toast / Status Line + Revert to Single Lot Footer
            if (!string.IsNullOrEmpty(_feedbackMessage))
            {
                var fb = NativeUIStyles.CreateText(
                    _panelContentRoot,
                    "FeedbackLine",
                    _feedbackMessage,
                    11.5f,
                    FontStyles.Italic,
                    NativeUIStyles.GoldAccentColor,
                    TextAlignmentOptions.Left);
                var fbLe = fb.gameObject.AddComponent<LayoutElement>();
                fbLe.minHeight = 20f;
            }

            BuildFooterActions(lotData, currentHh, fullOwner);

            // Floating Paralives-style circular "X" close button straddling the top-right corner of the card.
            NativeUIStyles.CreateFloatingCornerCloseButton(_panelContentRoot, Close);

            RebuildWorldOutlines(lotData, zones, currentHh, fullOwner);
            ForceRebuildPanel();
        }

        private void BuildHeaderBar(bool fullOwner, bool isMultiProperty)
        {
            var headerBox = NativeUIStyles.CreateBox(_panelContentRoot!, "Header", NativeUIStyles.HeaderBgColor, 46f);
            var hl = headerBox.AddComponent<HorizontalLayoutGroup>();
            hl.padding = new RectOffset(12, 10, 6, 6);
            hl.spacing = 8f;
            hl.childAlignment = TextAnchor.MiddleLeft;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = false;

            var titleCol = new GameObject("TitleCol", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            titleCol.transform.SetParent(headerBox.transform, false);
            titleCol.GetComponent<LayoutElement>().flexibleWidth = 1f;
            var tvl = titleCol.GetComponent<VerticalLayoutGroup>();
            tvl.spacing = 1f;
            tvl.childControlWidth = true;
            tvl.childControlHeight = true;

            NativeUIStyles.CreateText(titleCol.transform, "Title", Loc.T("divider.title"), 15.5f, FontStyles.Bold, Color.white);

            string lotAddr = LotManager.Instance?.GetLotByGUID(_activeLotGuid)?.GetAddress() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(lotAddr))
                lotAddr = Loc.T("editor.lot_fallback_title", _activeLotGuid);

            string modeTag = !isMultiProperty
                ? Loc.T("divider.mode_single_lot")
                : Loc.T(fullOwner ? "divider.mode_full_owner" : "divider.mode_partial_owner");

            NativeUIStyles.CreateText(
                titleCol.transform,
                "Subtitle",
                $"{lotAddr}  •  {modeTag}",
                11f,
                FontStyles.Normal,
                fullOwner ? NativeUIStyles.PositiveGreenColor : NativeUIStyles.GoldAccentColor,
                wordWrap: false);
        }

        private void BuildEnableMultiPropertyPrompt(ulong currentHh)
        {
            var box = NativeUIStyles.CreateBox(_panelContentRoot!, "EnablePrompt", NativeUIStyles.SectionBgColor, 0f);
            var vl = box.AddComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(14, 14, 14, 14);
            vl.spacing = 10f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;

            NativeUIStyles.CreateText(box.transform, "Desc", Loc.T("divider.enable_description"), 13f, FontStyles.Normal, NativeUIStyles.MutedTextColor);

            NativeUIStyles.CreateButton(
                box.transform,
                "BtnSplitNow",
                Loc.T("lot_info.btn_enable_split"),
                NativeUIStyles.PrimaryBlueColor,
                36f,
                () =>
                {
                    if (Plugin.Ownership.TryEnableMultiPropertyForOwner(
                        _activeLotGuid,
                        currentHh,
                        out ulong resolvedGuid,
                        out var initialUnit,
                        out _feedbackMessage))
                    {
                        _activeLotGuid = resolvedGuid;
                        _selectedUnitId = initialUnit?.UnitId;
                    }
                    RebuildPanelUI();
                });
        }

        private void BuildWorldToolsBar()
        {
            var bar = NativeUIStyles.CreateBox(_panelContentRoot!, "ToolsBar", NativeUIStyles.SectionBgColor, 32f);
            var hl = bar.AddComponent<HorizontalLayoutGroup>();
            hl.padding = new RectOffset(6, 6, 4, 4);
            hl.spacing = 6f;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = true;

            NativeUIStyles.CreateButton(
                bar.transform,
                "Toggle3DOutlines",
                Loc.T(_show3dOutlines ? "divider.btn_3d_on" : "divider.btn_3d_off"),
                _show3dOutlines ? NativeUIStyles.PrimaryBlueColor : NativeUIStyles.NeutralButtonColor,
                26f,
                () =>
                {
                    _show3dOutlines = !_show3dOutlines;
                    if (!_show3dOutlines)
                        ClearWorldOutlines();
                    RebuildPanelUI();
                },
                fontSize: 11f);

            NativeUIStyles.CreateButton(
                bar.transform,
                "ToggleFloorFilter",
                Loc.T(_activeFloorOnly ? "divider.btn_floor_active" : "divider.btn_floor_all"),
                _activeFloorOnly ? NativeUIStyles.PrimaryBlueColor : NativeUIStyles.NeutralButtonColor,
                26f,
                () =>
                {
                    _activeFloorOnly = !_activeFloorOnly;
                    RebuildPanelUI();
                },
                fontSize: 11f);

            NativeUIStyles.CreateButton(
                bar.transform,
                "ToggleClickRoom",
                Loc.T(_clickFloorToAssign ? "divider.btn_pick_on" : "divider.btn_pick_off"),
                _clickFloorToAssign ? NativeUIStyles.BuyTealColor : NativeUIStyles.NeutralButtonColor,
                26f,
                () =>
                {
                    _clickFloorToAssign = !_clickFloorToAssign;
                    RebuildPanelUI();
                },
                fontSize: 11f);
        }

        private void BuildCreateUnitSection(LotMultiPropertyData lotData, ulong currentHh, bool fullOwner)
        {
            if (!fullOwner && _draftCategory == UnitCategory.Common)
                _draftCategory = UnitCategory.Residential;

            var box = NativeUIStyles.CreateBox(_panelContentRoot!, "CreateSection", NativeUIStyles.SectionBgColor, 0f);
            var vl = box.AddComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(8, 8, 6, 6);
            vl.spacing = 5f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;

            NativeUIStyles.CreateText(box.transform, "Lbl", Loc.T("divider.section_new_unit"), 11.5f, FontStyles.Bold, NativeUIStyles.MutedTextColor);

            var row = new GameObject("CreateRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(box.transform, false);
            var hl = row.GetComponent<HorizontalLayoutGroup>();
            hl.spacing = 5f;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = false;

            var nameInput = NativeUIStyles.CreateInputField(
                row.transform,
                "NewUnitNameInput",
                _draftNewUnitName,
                Loc.T("divider.placeholder_unit_name"),
                width: 0f,
                height: 28f,
                onEndEdit: val => _draftNewUnitName = val);
            nameInput.onValueChanged.AddListener(val => _draftNewUnitName = val);

            NativeUIStyles.CreateButton(
                row.transform,
                "BtnCreateUnit",
                Loc.T("editor.btn_add_unit"),
                NativeUIStyles.BuyTealColor,
                28f,
                () =>
                {
                    if (Plugin.Ownership.TryCreateUnitAsPlayer(
                        _activeLotGuid,
                        currentHh,
                        _draftNewUnitName,
                        _draftCategory,
                        _draftCommonAccess,
                        out var created,
                        out _feedbackMessage) && created != null)
                    {
                        _selectedUnitId = created.UnitId;
                        _draftNewUnitName = NativeUIStyles.GetDefaultUnitName(lotData, _draftCategory);
                    }
                    RebuildPanelUI();
                },
                width: 74f,
                fontSize: 11.5f);

            // Explicit category selector bar so players immediately see Residential, Commercial, and Common Areas.
            var catRow = new GameObject("CategoryRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            catRow.transform.SetParent(box.transform, false);
            var chl = catRow.GetComponent<HorizontalLayoutGroup>();
            chl.spacing = 4f;
            chl.childControlWidth = true;
            chl.childControlHeight = true;
            chl.childForceExpandWidth = true;

            void SelectCategory(UnitCategory category)
            {
                if (_draftCategory == category)
                    return;

                _draftCategory = category;
                if (NativeUIStyles.IsAutoDefaultUnitName(_draftNewUnitName))
                {
                    _draftNewUnitName = NativeUIStyles.GetDefaultUnitName(lotData, _draftCategory);
                }
                RebuildPanelUI();
            }

            NativeUIStyles.CreateButton(
                catRow.transform,
                "BtnCatResidential",
                Loc.T("category.residential"),
                _draftCategory == UnitCategory.Residential ? NativeUIStyles.PrimaryBlueColor : NativeUIStyles.NeutralButtonColor,
                25f,
                () => SelectCategory(UnitCategory.Residential),
                fontSize: 10.5f);

            NativeUIStyles.CreateButton(
                catRow.transform,
                "BtnCatCommercial",
                Loc.T("category.commercial"),
                _draftCategory == UnitCategory.Commercial ? NativeUIStyles.PrimaryBlueColor : NativeUIStyles.NeutralButtonColor,
                25f,
                () => SelectCategory(UnitCategory.Commercial),
                fontSize: 10.5f);

            if (fullOwner)
            {
                NativeUIStyles.CreateButton(
                    catRow.transform,
                    "BtnCatCommon",
                    Loc.T("category.common"),
                    _draftCategory == UnitCategory.Common ? NativeUIStyles.PrimaryBlueColor : NativeUIStyles.NeutralButtonColor,
                    25f,
                    () => SelectCategory(UnitCategory.Common),
                    fontSize: 10.5f);
            }

            if (_draftCategory == UnitCategory.Common && fullOwner)
            {
                var scopeRow = new GameObject("ScopeRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
                scopeRow.transform.SetParent(box.transform, false);
                var shl = scopeRow.GetComponent<HorizontalLayoutGroup>();
                shl.spacing = 4f;
                shl.childControlWidth = true;
                shl.childControlHeight = true;
                shl.childForceExpandWidth = true;

                NativeUIStyles.CreateButton(
                    scopeRow.transform,
                    "BtnScopeResidents",
                    Loc.T("category.residents"),
                    _draftCommonAccess == CommonAccessScope.ResidentsOnly ? NativeUIStyles.BuyTealColor : NativeUIStyles.NeutralButtonColor,
                    24f,
                    () =>
                    {
                        _draftCommonAccess = CommonAccessScope.ResidentsOnly;
                        RebuildPanelUI();
                    },
                    fontSize: 10.5f);

                NativeUIStyles.CreateButton(
                    scopeRow.transform,
                    "BtnScopePublic",
                    Loc.T("category.public"),
                    _draftCommonAccess == CommonAccessScope.Public ? NativeUIStyles.BuyTealColor : NativeUIStyles.NeutralButtonColor,
                    24f,
                    () =>
                    {
                        _draftCommonAccess = CommonAccessScope.Public;
                        RebuildPanelUI();
                    },
                    fontSize: 10.5f);
            }
        }

        private void BuildUnitsScrollSection(LotMultiPropertyData lotData, ulong currentHh, bool fullOwner)
        {
            // Show only units owned by the player (plus Common areas when the player owns the entire lot).
            var visibleUnits = lotData.Units
                .Where(u => !u.IsTownOperated() &&
                            (u.OwnerHouseholdGuid == currentHh || (fullOwner && u.Category == UnitCategory.Common)))
                .ToList();

            NativeUIStyles.CreateText(
                _panelContentRoot!,
                "UnitsHeader",
                Loc.T("editor.section_units_count", visibleUnits.Count),
                12f,
                FontStyles.Bold,
                Color.white);

            float scrollHeight = Mathf.Clamp(visibleUnits.Count * 38f + 12f, 64f, 175f);
            NativeUIStyles.CreateVerticalScrollView(
                _panelContentRoot!,
                "DividerUnitsScroll",
                minHeight: Mathf.Min(scrollHeight, 64f),
                preferredHeight: scrollHeight,
                flexibleHeight: 0f,
                spacing: 4f,
                out RectTransform contentRt);

            foreach (var unit in visibleUnits)
            {
                bool editable = IsUnitEditableByPlayer(unit, currentHh, fullOwner);
                bool isSelected = unit.UnitId == _selectedUnitId;

                Color bg = isSelected
                    ? NativeUIStyles.RowSelectedColor
                    : (editable ? NativeUIStyles.RowBgColor : NativeUIStyles.RowLockedColor);

                var rowGo = NativeUIStyles.CreateBox(contentRt, $"UnitRow_{unit.UnitId}", bg, 32f);
                var hl = rowGo.AddComponent<HorizontalLayoutGroup>();
                hl.padding = new RectOffset(6, 6, 3, 3);
                hl.spacing = 6f;
                hl.childAlignment = TextAnchor.MiddleLeft;
                hl.childControlWidth = true;
                hl.childControlHeight = true;
                hl.childForceExpandWidth = false;

                // Matching color swatch pill linking this unit row directly to its 3D floor outline color.
                Color unitOutlineColor = GetUnitOutlineColor(lotData, unit, currentHh, editable);
                NativeUIStyles.CreateBox(rowGo.transform, "ColorSwatch", unitOutlineColor, minHeight: 18f, preferredWidth: 10f);

                float area = Plugin.ZoneRegistry.CalculateUnitSurfaceArea(_activeLotGuid, unit);
                string lockOrOwnerTag = GetDividerUnitTag(unit, currentHh, editable);
                int roomCount = Plugin.ZoneRegistry.CountSignificantUnitRooms(_activeLotGuid, unit);
                string rowLabel = $"[{NativeUIStyles.FormatUnitCategoryBadge(unit)}] {unit.DisplayName}{lockOrOwnerTag} ({roomCount} st., {area:0.#}m²)";

                var selectBtn = NativeUIStyles.CreateButton(
                    rowGo.transform,
                    "SelectUnitBtn",
                    rowLabel,
                    bg,
                    26f,
                    () =>
                    {
                        _selectedUnitId = unit.UnitId;
                        RebuildPanelUI();
                    },
                    fontSize: 11.2f,
                    interactable: true);
                selectBtn.GetComponent<LayoutElement>().flexibleWidth = 1f;
                var selectTmp = selectBtn.GetComponentInChildren<TextMeshProUGUI>();
                if (selectTmp != null)
                {
                    selectTmp.alignment = TextAlignmentOptions.Left;
                    selectTmp.textWrappingMode = TextWrappingModes.NoWrap;
                    selectTmp.overflowMode = TextOverflowModes.Ellipsis;
                }

                if (editable)
                {
                    NativeUIStyles.CreateButton(
                        rowGo.transform,
                        "BtnDeleteUnit",
                        "X",
                        NativeUIStyles.DangerCoralColor,
                        24f,
                        () =>
                        {
                            if (Plugin.Ownership.TryDeleteUnitAsPlayer(_activeLotGuid, unit, currentHh, out _feedbackMessage))
                            {
                                EnsureValidSelectedUnit();
                            }
                            RebuildPanelUI();
                        },
                        width: 26f,
                        fontSize: 11f);
                }
            }
        }

        private void BuildSelectedUnitInspector(LotMultiPropertyData lotData, ulong currentHh, bool fullOwner)
        {
            var selected = lotData.Units.FirstOrDefault(u => u.UnitId == _selectedUnitId);
            if (selected == null)
                return;

            bool isRentedOut = selected.Occupancy == OccupancyStatus.Rented && selected.Lease?.TenantHouseholdGuid != 0;
            bool editable = IsUnitEditableByPlayer(selected, currentHh, fullOwner);
            if (!editable && !(selected.OwnerHouseholdGuid == currentHh && isRentedOut))
                return;

            var box = NativeUIStyles.CreateBox(_panelContentRoot!, "SelectedInspector", NativeUIStyles.SectionBgColor, 0f);
            var vl = box.AddComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(8, 8, 6, 6);
            vl.spacing = 5f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;

            // Row 1: Rename + Category/Scope
            var row1 = new GameObject("RowNameCat", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row1.transform.SetParent(box.transform, false);
            var hl1 = row1.GetComponent<HorizontalLayoutGroup>();
            hl1.spacing = 5f;
            hl1.childAlignment = TextAnchor.MiddleLeft;
            hl1.childControlWidth = true;
            hl1.childControlHeight = true;
            hl1.childForceExpandWidth = false;

            NativeUIStyles.CreateInputField(
                row1.transform,
                "EditUnitName",
                selected.DisplayName,
                Loc.T("divider.placeholder_unit_name"),
                width: 0f,
                height: 27f,
                onEndEdit: val =>
                {
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        selected.DisplayName = val.Trim();
                        Plugin.SaveService.SaveCurrent();
                        RebuildPanelUI();
                    }
                });

            string catLabel = selected.Category switch
            {
                UnitCategory.Common => Loc.T("category.common"),
                UnitCategory.Commercial => Loc.T("category.commercial"),
                _ => Loc.T("category.residential")
            };

            NativeUIStyles.CreateButton(
                row1.transform,
                "BtnEditCat",
                catLabel,
                NativeUIStyles.NeutralButtonColor,
                27f,
                () =>
                {
                    if (fullOwner)
                    {
                        selected.Category = (UnitCategory)(((int)selected.Category + 1) % 3);
                        if (selected.Category == UnitCategory.Common)
                        {
                            selected.OwnerHouseholdGuid = 0;
                            selected.Occupancy = OccupancyStatus.Unassigned;
                        }
                        else if (selected.OwnerHouseholdGuid == 0)
                        {
                            selected.OwnerHouseholdGuid = currentHh;
                            selected.Occupancy = OccupancyStatus.OwnerOccupied;
                        }
                    }
                    else
                    {
                        selected.Category = selected.Category == UnitCategory.Residential
                            ? UnitCategory.Commercial
                            : UnitCategory.Residential;
                    }
                    Plugin.SaveService.SaveCurrent();
                    RebuildPanelUI();
                },
                width: 90f,
                fontSize: 11f);

            if (selected.Category == UnitCategory.Common && fullOwner)
            {
                string scopeLabel = Loc.T(selected.CommonAccess == CommonAccessScope.Public ? "category.public" : "category.residents");
                NativeUIStyles.CreateButton(
                    row1.transform,
                    "BtnEditScope",
                    scopeLabel,
                    NativeUIStyles.NeutralButtonColor,
                    27f,
                    () =>
                    {
                        selected.CommonAccess = selected.CommonAccess == CommonAccessScope.Public
                            ? CommonAccessScope.ResidentsOnly
                            : CommonAccessScope.Public;
                        Plugin.SaveService.SaveCurrent();
                        RebuildPanelUI();
                    },
                    width: 78f,
                    fontSize: 11f);
            }

            // Row 2: Value/Rooms summary + Manage Rent/Business shortcut
            if (selected.Category != UnitCategory.Common)
            {
                var row2 = new GameObject("RowMetricsManage", typeof(RectTransform), typeof(HorizontalLayoutGroup));
                row2.transform.SetParent(box.transform, false);
                var hl2 = row2.GetComponent<HorizontalLayoutGroup>();
                hl2.spacing = 6f;
                hl2.childAlignment = TextAnchor.MiddleLeft;
                hl2.childControlWidth = true;
                hl2.childControlHeight = true;
                hl2.childForceExpandWidth = false;

                int val = Plugin.ZoneRegistry.CalculateUnitEstimatedValue(_activeLotGuid, selected);
                var (rooms, beds, baths) = Plugin.ZoneRegistry.GetUnitRoomCounts(_activeLotGuid, selected);
                var infoTxt = NativeUIStyles.CreateText(
                    row2.transform,
                    "ValInfo",
                    Loc.T("divider.selected_summary", $"{val:N0}", rooms, beds, baths),
                    11f,
                    FontStyles.Normal,
                    NativeUIStyles.MutedTextColor,
                    wordWrap: false);
                infoTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

                NativeUIStyles.CreateButton(
                    row2.transform,
                    "BtnOpenLandlordForSelected",
                    Loc.T("lot_info.btn_manage_single"),
                    NativeUIStyles.PrimaryBlueColor,
                    25f,
                    () => PropertyManagementModal.Instance?.OpenForUnit(_activeLotGuid, selected.UnitId),
                    width: 86f,
                    fontSize: 11f);
            }

            // Row 3: Merge with another owned unit of the same category (only when not actively rented)
            if (!isRentedOut)
            {
                var mergeCandidates = lotData.Units
                    .Where(u => u.UnitId != selected.UnitId &&
                                u.Category == selected.Category &&
                                u.OwnerHouseholdGuid == selected.OwnerHouseholdGuid &&
                                !u.IsTownOperated() &&
                                u.Occupancy != OccupancyStatus.Rented)
                    .ToList();

                if (mergeCandidates.Count > 0)
                {
                    var mergeRow = new GameObject("MergeRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
                    mergeRow.transform.SetParent(box.transform, false);
                    var mhl = mergeRow.GetComponent<HorizontalLayoutGroup>();
                    mhl.spacing = 6f;
                    mhl.childAlignment = TextAnchor.MiddleLeft;
                    mhl.childControlWidth = true;
                    mhl.childControlHeight = true;
                    mhl.childForceExpandWidth = false;

                    var mergeLbl = NativeUIStyles.CreateText(mergeRow.transform, "MergeLbl", Loc.T("editor.label_merge_with"), 11f, FontStyles.Normal, NativeUIStyles.MutedTextColor, wordWrap: false);
                    var lblLe = mergeLbl.gameObject.AddComponent<LayoutElement>();
                    lblLe.minWidth = 66f;
                    lblLe.preferredWidth = 66f;

                    foreach (var cand in mergeCandidates.Take(3))
                    {
                        string btnText = $"+ {cand.DisplayName}";
                        float btnWidth = Mathf.Clamp(btnText.Length * 7.2f + 22f, 88f, 155f);
                        var mBtn = NativeUIStyles.CreateButton(
                            mergeRow.transform,
                            $"BtnMerge_{cand.UnitId}",
                            btnText,
                            NativeUIStyles.NeutralButtonColor,
                            25f,
                            () =>
                            {
                                if (Plugin.Ownership.TryMergeUnits(_activeLotGuid, selected, cand, out _feedbackMessage))
                                {
                                    Plugin.ZoneRegistry.RefreshLot(_activeLotGuid);
                                }
                                RebuildPanelUI();
                            },
                            width: btnWidth,
                            fontSize: 11f);
                        var mTmp = mBtn.GetComponentInChildren<TextMeshProUGUI>();
                        if (mTmp != null)
                        {
                            mTmp.textWrappingMode = TextWrappingModes.NoWrap;
                            mTmp.overflowMode = TextOverflowModes.Ellipsis;
                        }
                    }
                }
            }
        }

        private void BuildRoomsScrollSection(
            LotMultiPropertyData lotData,
            List<ZoneWallObject> allZones,
            ulong currentHh,
            bool fullOwner)
        {
            int activeFloor = ZoneRegistryService.GetHighestVisibleLayer(allZones);
            var filteredZones = _activeFloorOnly
                ? allZones.Where(z => z.Layer == activeFloor).ToList()
                : allZones;

            NativeUIStyles.CreateText(
                _panelContentRoot!,
                "RoomsHeader",
                Loc.T("divider.section_rooms", filteredZones.Count, allZones.Count),
                12f,
                FontStyles.Bold,
                Color.white);

            NativeUIStyles.CreateVerticalScrollView(
                _panelContentRoot!,
                "DividerRoomsScroll",
                minHeight: 100f,
                preferredHeight: 150f,
                flexibleHeight: 1f,
                spacing: 4f,
                out RectTransform contentRt);

            var selectedUnit = lotData.Units.FirstOrDefault(u => u.UnitId == _selectedUnitId);

            foreach (var zone in filteredZones)
            {
                var ownerUnit = lotData.FindUnitByZoneId(zone.InstanceID);
                bool canTouchRoom = CanPlayerReassignRoom(ownerUnit, currentHh, fullOwner);

                var rowGo = NativeUIStyles.CreateBox(
                    contentRt,
                    $"Room_{zone.InstanceID}",
                    canTouchRoom ? NativeUIStyles.RowBgColor : NativeUIStyles.RowLockedColor,
                    28f);
                var hl = rowGo.AddComponent<HorizontalLayoutGroup>();
                hl.padding = new RectOffset(8, 6, 3, 3);
                hl.spacing = 5f;
                hl.childAlignment = TextAnchor.MiddleLeft;
                hl.childControlWidth = true;
                hl.childControlHeight = true;
                hl.childForceExpandWidth = false;

                string assignedLabel = ownerUnit != null ? ownerUnit.DisplayName : Loc.T("editor.room_unassigned");
                var roomTxt = NativeUIStyles.CreateText(
                    rowGo.transform,
                    "Info",
                    $"P{zone.Layer} #{zone.InstanceID} ({zone.SurfaceArea:0.#}m²) → {assignedLabel}",
                    11f,
                    FontStyles.Normal,
                    canTouchRoom ? Color.white : NativeUIStyles.SubtleTextColor,
                    wordWrap: false);
                roomTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

                // Staff-Only toggle on player-owned Commercial units
                if (ownerUnit != null &&
                    ownerUnit.Category == UnitCategory.Commercial &&
                    !ownerUnit.IsTownOperated() &&
                    (fullOwner || ownerUnit.OwnerHouseholdGuid == currentHh))
                {
                    bool staffOnly = ownerUnit.IsZoneStaffOnly(zone.InstanceID);
                    NativeUIStyles.CreateButton(
                        rowGo.transform,
                        "BtnStaffScope",
                        Loc.T(staffOnly ? "category.staff_only" : "category.customers"),
                        staffOnly ? NativeUIStyles.RentAmberColor : NativeUIStyles.NeutralButtonColor,
                        22f,
                        () =>
                        {
                            Plugin.ZoneRegistry.ToggleZoneStaffOnly(lotData, ownerUnit, zone.InstanceID);
                            Plugin.SaveService.SaveCurrent();
                            RebuildPanelUI();
                        },
                        width: 72f,
                        fontSize: 10f);
                }

                if (selectedUnit != null && IsUnitEditableByPlayer(selectedUnit, currentHh, fullOwner) && canTouchRoom)
                {
                    bool alreadyInSelected = ownerUnit != null && ownerUnit.UnitId == selectedUnit.UnitId;
                    if (!alreadyInSelected || fullOwner)
                    {
                        NativeUIStyles.CreateButton(
                            rowGo.transform,
                            "BtnToggleRoom",
                            Loc.T(alreadyInSelected ? "editor.btn_remove" : "editor.btn_assign"),
                            alreadyInSelected ? NativeUIStyles.NeutralButtonColor : NativeUIStyles.BuyTealColor,
                            22f,
                            () =>
                            {
                                Plugin.Ownership.TryToggleZoneAssignmentAsPlayer(
                                    _activeLotGuid,
                                    selectedUnit,
                                    zone,
                                    currentHh,
                                    out _feedbackMessage);
                                _suppressBuildClickUntil = Time.unscaledTime + 0.18f;
                                RebuildPanelUI();
                            },
                            width: 68f,
                            fontSize: 10.5f);
                    }
                }
            }
        }

        private void BuildFooterActions(LotMultiPropertyData lotData, ulong currentHh, bool fullOwner)
        {
            if (!fullOwner)
            {
                var hint = NativeUIStyles.CreateText(
                    _panelContentRoot!,
                    "PartialHint",
                    Loc.T("divider.partial_owner_hint"),
                    11f,
                    FontStyles.Normal,
                    NativeUIStyles.SubtleTextColor);
                hint.gameObject.AddComponent<LayoutElement>().minHeight = 32f;
                return;
            }

            int activeLeasesCount = lotData.Units.Count(u => u.Occupancy == OccupancyStatus.Rented && u.Lease?.TenantHouseholdGuid != 0);

            NativeUIStyles.CreateButton(
                _panelContentRoot!,
                "BtnRevertSingleLot",
                Loc.T("divider.btn_revert_single_lot"),
                NativeUIStyles.DangerCoralColor,
                32f,
                () =>
                {
                    string body = activeLeasesCount > 0
                        ? Loc.T("divider.confirm_revert_with_leases", activeLeasesCount)
                        : Loc.T("divider.confirm_revert_body");

                    NativeUIStyles.ShowConfirmation(
                        Loc.T("divider.confirm_revert_title"),
                        body,
                        Loc.T("divider.btn_revert_single_lot"),
                        NativeUIStyles.DangerCoralColor,
                        () =>
                        {
                            if (Plugin.Ownership.TryDisableMultiPropertyAndMergeLot(_activeLotGuid, currentHh, out string msg))
                            {
                                UnitEditorWindow.Instance?.ShowAccessToast(msg);
                                Close();
                            }
                            else
                            {
                                _feedbackMessage = msg;
                                RebuildPanelUI();
                            }
                        });
                },
                fontSize: 12f);
        }

        private sealed class BoundaryEdge
        {
            public Vector3 A;
            public Vector3 B;
            public Vector3 InwardNormal;
            public bool Used;
        }
    }
}
