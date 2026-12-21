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
    /// <summary>
    /// Dedicated native uGUI modal window ("Gestione Proprietà & Affitti") for player landlords/owners.
    /// Opened from UILotInfo or BuildPropertyDividerUI to manage rental listings, evaluate rent fairness,
    /// accept NPC tenant applications, handle evictions/deposits, sell units at market value, and configure businesses.
    /// </summary>
    public partial class PropertyManagementModal : MonoBehaviour
    {
        public static PropertyManagementModal? Instance { get; private set; }

        private GameObject? _canvasGo;
        private RectTransform? _modalCardRect;
        private Transform? _modalContentRoot;

        private bool _isOpen;
        private ulong _lotGuid;
        private string? _selectedUnitId;

        private string _draftRent = string.Empty;
        private string _draftDays = "7";
        private string _draftDeposit = string.Empty;
        private string _draftOpenHour = "8";
        private string _draftCloseHour = "22";
        private string _statusBanner = string.Empty;
        private bool _showVenueDropdown;
        private bool _showCompanyDropdown;
        private bool _onlyUnhousedCandidates;
        private GameObject? _liveBarButtonGo;

        private void Awake()
        {
            Instance = this;
            CreateModalCanvas();
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            if (_canvasGo != null)
                Destroy(_canvasGo);

            if (_liveBarButtonGo != null)
                Destroy(_liveBarButtonGo);
        }

        public bool IsOpen => _isOpen;

        public void OpenForLot(ulong lotGuid)
        {
            OpenInternal(lotGuid, preferredUnitId: null);
        }

        public void OpenForUnit(ulong lotGuid, string unitId)
        {
            OpenInternal(lotGuid, unitId);
        }

        private void OpenInternal(ulong lotGuid, string? preferredUnitId)
        {
            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            if (canonical == 0 || currentHh == 0)
                return;

            Plugin.SaveService.EnsureLoadedFromCurrentGame();
            Plugin.ZoneRegistry.RefreshLot(canonical);

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                lotData == null ||
                !lotData.IsMultiPropertyEnabled)
            {
                lotData = EnsureWholeLotUnitForOwner(canonical, currentHh);
                if (lotData == null)
                    return;
            }
            else
            {
                // If this is a single whole-lot unit that was initialized while the lot was unloaded (impostor),
                // populate its rooms as soon as the lot's 3D wall zones are loaded.
                TryBackfillSingleWholeLotZones(canonical, lotData);
            }

            var ownedUnits = GetPlayerOwnedUnits(lotData, currentHh);
            if (ownedUnits.Count == 0)
            {
                UnitEditorWindow.Instance?.ShowAccessToast(Loc.T("mgmt.err_no_owned_units"));
                return;
            }

            _lotGuid = canonical;
            _statusBanner = string.Empty;

            var target = preferredUnitId != null
                ? ownedUnits.FirstOrDefault(u => u.UnitId == preferredUnitId)
                : null;
            target ??= ownedUnits[0];

            SelectUnitAndLoadDrafts(target);

            _isOpen = true;
            if (_canvasGo != null)
                _canvasGo.SetActive(true);

            RebuildModalUI();
        }

        public void Close()
        {
            _isOpen = false;
            if (_canvasGo != null)
                _canvasGo.SetActive(false);

            RefreshLotInfoIfOpen();
            if (BuildPropertyDividerUI.Instance != null && BuildPropertyDividerUI.Instance.IsOpen)
                BuildPropertyDividerUI.Instance.RebuildPanelUI();
        }

        private float _nextTopBarSyncTime;

        private void Update()
        {
            if (Time.unscaledTime >= _nextTopBarSyncTime)
            {
                _nextTopBarSyncTime = Time.unscaledTime + 0.4f;
                SyncLiveModeTopBarButton();
            }

            if (!_isOpen)
                return;

            if (Keyboard.current != null &&
                Keyboard.current.escapeKey.wasPressedThisFrame &&
                !NativeUIStyles.IsAnyNativeInputFocused())
            {
                Close();
            }
        }

        public void ToggleFromLiveMode()
        {
            if (_isOpen)
            {
                Close();
                return;
            }

            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            if (currentHh == 0)
                return;

            var ownedLots = GetPlayerOwnedLotGuids(currentHh);
            if (ownedLots.Count == 0)
            {
                UnitEditorWindow.Instance?.ShowAccessToast(Loc.T("mgmt.err_no_owned_units"));
                return;
            }

            ulong detected = Plugin.ZoneRegistry.TryDetectActiveLotGuid();
            ulong targetLot = detected != 0 && ownedLots.Contains(detected) ? detected : ownedLots[0];
            OpenForLot(targetLot);
        }

        private void SyncLiveModeTopBarButton()
        {
            try
            {
                if (SavedGameManager.Instance == null || !SavedGameManager.Instance.HasLoadedSavedGame)
                {
                    if (_liveBarButtonGo != null)
                        _liveBarButtonGo.SetActive(false);
                    return;
                }

                var gameBar = global::UI.Instance != null ? global::UI.GetOrNull<UIGameBar>(0, false) : null;
                if (gameBar == null || !gameBar.IsVisible)
                {
                    if (_liveBarButtonGo != null)
                        _liveBarButtonGo.SetActive(false);
                    return;
                }

                var player = BuildPermissionService.ResolvePlayer(0);
                bool mailboxVisible = gameBar.ButtonMailbox != null && gameBar.ButtonMailbox.activeInHierarchy;
                bool isInBuildOrParamaker =
                    !mailboxVisible ||
                    (LotManager.Instance != null && LotManager.Instance.SpecialLotIsCharacterCreator) ||
                    (player != null && NativeUIStyles.IsInAnyBuildState(player.State));

                ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
                bool hasAnyOwnedMultiLot = !isInBuildOrParamaker &&
                                           currentHh != 0 &&
                                           GetPlayerOwnedLotGuids(currentHh).Count > 0;

                if (!hasAnyOwnedMultiLot)
                {
                    if (_liveBarButtonGo != null)
                        _liveBarButtonGo.SetActive(false);
                    return;
                }

                if (_liveBarButtonGo == null)
                {
                    CreateLiveModeTopBarButton(gameBar);
                }

                if (_liveBarButtonGo != null && !_liveBarButtonGo.activeSelf)
                {
                    _liveBarButtonGo.SetActive(true);
                    if (gameBar.HorizontalLayoutGroup != null && gameBar.HorizontalLayoutGroup.transform is RectTransform hlRt)
                        LayoutRebuilder.ForceRebuildLayoutImmediate(hlRt);
                }
            }
            catch (Exception ex)
            {
                // Ignore if UI is transitioning between scenes.
                Plugin.LogVerbose("PropertyManagementModal", ex);
            }
        }

        private void CreateLiveModeTopBarButton(UIGameBar gameBar)
        {
            Transform? parent = gameBar.HorizontalLayoutGroup != null
                ? gameBar.HorizontalLayoutGroup.transform
                : (gameBar.ButtonMailbox != null ? gameBar.ButtonMailbox.transform.parent : gameBar.transform);

            if (parent == null)
                return;

            var existing = parent.Find("ParaEstate_LivePropertiesBtn");
            if (existing != null)
            {
                _liveBarButtonGo = existing.gameObject;
                return;
            }

            NativeUIStyles.HarvestFromGameBar(gameBar);

            var iconSprite = NativeUIStyles.GetDividerIcon();
            var templateBtn = gameBar.ButtonNewspapers != null ? gameBar.ButtonNewspapers : gameBar.ButtonPhotoMode;
            if (templateBtn != null && iconSprite != null)
            {
                var clone = Instantiate(templateBtn, parent, false);
                clone.name = "ParaEstate_LivePropertiesBtn";

                if (gameBar.ButtonMailbox != null && gameBar.ButtonMailbox.transform.parent == parent)
                    clone.transform.SetSiblingIndex(gameBar.ButtonMailbox.transform.GetSiblingIndex() + 1);
                else if (templateBtn.transform.parent == parent)
                    clone.transform.SetSiblingIndex(templateBtn.transform.GetSiblingIndex() + 1);

                // Swap the primary icon sprite with ParaEstate_icon.png while preserving native size, padding, and hover states.
                var images = clone.GetComponentsInChildren<Image>(true);
                bool swapped = false;
                for (int i = 0; i < images.Length; i++)
                {
                    var imgComp = images[i];
                    if (imgComp == null || imgComp.gameObject == clone || imgComp.sprite == null || imgComp.type == Image.Type.Sliced)
                        continue;

                    imgComp.sprite = iconSprite;
                    imgComp.preserveAspect = true;
                    swapped = true;
                    break;
                }

                if (!swapped)
                {
                    for (int i = 0; i < images.Length; i++)
                    {
                        var imgComp = images[i];
                        if (imgComp == null || imgComp.sprite == null)
                            continue;

                        imgComp.sprite = iconSprite;
                        imgComp.preserveAspect = true;
                        break;
                    }
                }

                // Strip ALL native actions (ButtonOpenUIWindow, tooltips, shortcuts, UnityEvents) and bind only ToggleFromLiveMode.
                NativeUIStyles.StripClonedButtonActionsAndBind(clone, ToggleFromLiveMode);

                _liveBarButtonGo = clone;
                _liveBarButtonGo.SetActive(false);
                return;
            }

            // Fallback procedural button if no native template was available.
            var btnGo = new GameObject(
                "ParaEstate_LivePropertiesBtn",
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(Image),
                typeof(Button),
                typeof(HorizontalLayoutGroup),
                typeof(LayoutElement));
            btnGo.transform.SetParent(parent, false);

            if (gameBar.ButtonMailbox != null && gameBar.ButtonMailbox.transform.parent == parent)
                btnGo.transform.SetSiblingIndex(gameBar.ButtonMailbox.transform.GetSiblingIndex() + 1);
            else if (gameBar.ButtonNewspapers != null && gameBar.ButtonNewspapers.transform.parent == parent)
                btnGo.transform.SetSiblingIndex(gameBar.ButtonNewspapers.transform.GetSiblingIndex() + 1);

            bool hasCustomIcon = iconSprite != null;
            var bgImg = btnGo.GetComponent<Image>();
            NativeUIStyles.ApplyRoundedBackground(bgImg, hasCustomIcon ? new Color(0f, 0f, 0f, 0.01f) : NativeUIStyles.HeaderBgColor);

            float squareSize = 36f;
            if (gameBar.ButtonMailbox != null && gameBar.ButtonMailbox.transform is RectTransform mailRt && mailRt.rect.height > 20f)
                squareSize = Mathf.Clamp(mailRt.rect.height, 30f, 44f);

            var le = btnGo.GetComponent<LayoutElement>();
            le.minWidth = hasCustomIcon ? squareSize : 86f;
            le.preferredWidth = hasCustomIcon ? squareSize : 86f;
            le.minHeight = squareSize;
            le.preferredHeight = squareSize;

            var hlg = btnGo.GetComponent<HorizontalLayoutGroup>();
            hlg.padding = hasCustomIcon ? new RectOffset(3, 3, 3, 3) : new RectOffset(8, 8, 4, 4);
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = hasCustomIcon;
            hlg.childForceExpandHeight = hasCustomIcon;

            if (hasCustomIcon)
            {
                var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                iconGo.transform.SetParent(btnGo.transform, false);
                var iconImg = iconGo.GetComponent<Image>();
                iconImg.sprite = iconSprite;
                iconImg.preserveAspect = true;
                iconImg.color = Color.white;
                iconImg.raycastTarget = false;
            }
            else
            {
                NativeUIStyles.CreateText(btnGo.transform, "Lbl", Loc.T("mgmt.topbar_button"), 12f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center, wordWrap: false);
            }

            var btn = btnGo.GetComponent<Button>();
            btn.targetGraphic = bgImg;
            btn.onClick.AddListener(ToggleFromLiveMode);

            _liveBarButtonGo = btnGo;
            _liveBarButtonGo.SetActive(false);
        }

        private static bool DoesHouseholdOwnVanillaLot(ulong householdGuid, ulong canonicalLotGuid)
        {
            if (householdGuid == 0 || canonicalLotGuid == 0 || HouseholdManager.Instance == null)
                return false;

            var hh = HouseholdManager.Instance.GetHouseholdByGUID(householdGuid);
            var ownedLots = hh?.Data?.OwnedLots;
            if (ownedLots == null || ownedLots.Count == 0)
                return false;

            for (int i = 0; i < ownedLots.Count; i++)
            {
                if (Plugin.ZoneRegistry.ResolveCanonicalLotGuid(ownedLots[i]) == canonicalLotGuid)
                    return true;
            }

            return false;
        }

        private static LotMultiPropertyData? EnsureWholeLotUnitForOwner(ulong canonicalLotGuid, ulong ownerHouseholdGuid)
        {
            if (!DoesHouseholdOwnVanillaLot(ownerHouseholdGuid, canonicalLotGuid))
                return null;

            var state = Plugin.SaveService.CurrentState;
            if (!state.Lots.TryGetValue(canonicalLotGuid, out var lotData) || lotData == null)
            {
                lotData = new LotMultiPropertyData
                {
                    LotGuid = canonicalLotGuid,
                    IsMultiPropertyEnabled = true
                };
                state.Lots[canonicalLotGuid] = lotData;
            }
            else
            {
                lotData.IsMultiPropertyEnabled = true;
            }

            if (lotData.Units.Count == 0)
            {
                string unitName = ResolveLotShortAddress(canonicalLotGuid, 1);
                if (string.IsNullOrWhiteSpace(unitName))
                    unitName = Loc.T("mgmt.whole_lot_unit_name");

                var unit = new PropertyUnit
                {
                    DisplayName = unitName,
                    Category = UnitCategory.Residential,
                    OwnerHouseholdGuid = ownerHouseholdGuid,
                    Occupancy = OccupancyStatus.OwnerOccupied
                };

                var wallZones = Plugin.ZoneRegistry.GetLotWallZones(canonicalLotGuid);
                for (int i = 0; i < wallZones.Count; i++)
                {
                    if (!unit.ZoneInstanceIds.Contains(wallZones[i].InstanceID))
                        unit.ZoneInstanceIds.Add(wallZones[i].InstanceID);
                }

                lotData.Units.Add(unit);
                Plugin.ZoneRegistry.RefreshLot(canonicalLotGuid);
                Plugin.SaveService.SaveCurrent();
                Plugin.Log.LogInfo($"[PropertyMgmt] Initialized single-unit management for whole lot {canonicalLotGuid} ('{unitName}', {unit.ZoneInstanceIds.Count} rooms).");
            }

            return lotData;
        }

        private static void TryBackfillSingleWholeLotZones(ulong canonicalLotGuid, LotMultiPropertyData lotData)
        {
            if (lotData.Units.Count != 1)
                return;

            var unit = lotData.Units[0];
            if (unit.ZoneInstanceIds.Count > 0)
                return;

            var wallZones = Plugin.ZoneRegistry.GetLotWallZones(canonicalLotGuid);
            if (wallZones.Count == 0)
                return;

            for (int i = 0; i < wallZones.Count; i++)
            {
                unit.ZoneInstanceIds.Add(wallZones[i].InstanceID);
            }

            Plugin.SaveService.SaveCurrent();
        }

        private static List<ulong> GetPlayerOwnedLotGuids(ulong householdGuid)
        {
            var result = new List<ulong>();
            if (householdGuid == 0)
                return result;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots != null && lots.Count > 0)
            {
                foreach (var kvp in lots)
                {
                    var ld = kvp.Value;
                    if (ld == null || !ld.IsMultiPropertyEnabled)
                        continue;

                    if (GetPlayerOwnedUnits(ld, householdGuid).Count > 0 && !result.Contains(kvp.Key))
                        result.Add(kvp.Key);
                }
            }

            // Also include vanilla (non-divided) lots owned by this household so they can be managed and rented out too.
            var hh = HouseholdManager.Instance?.GetHouseholdByGUID(householdGuid);
            var vanillaOwned = hh?.Data?.OwnedLots;
            if (vanillaOwned != null)
            {
                for (int i = 0; i < vanillaOwned.Count; i++)
                {
                    ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(vanillaOwned[i]);
                    if (canonical == 0 || result.Contains(canonical))
                        continue;

                    // If this lot is already multi-property enabled, it was evaluated above (skip if player owns 0 units).
                    if (lots != null && lots.TryGetValue(canonical, out var existing) && existing != null && existing.IsMultiPropertyEnabled)
                        continue;

                    result.Add(canonical);
                }
            }

            return result;
        }

        private void CreateModalCanvas()
        {
            _canvasGo = new GameObject("ParaEstate_PropertyMgmtCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            DontDestroyOnLoad(_canvasGo);

            var canvas = _canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 28000;

            var scaler = _canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            // Backdrop
            var backdropGo = new GameObject("Backdrop", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
            backdropGo.transform.SetParent(_canvasGo.transform, false);
            NativeUIStyles.StretchFull(backdropGo.GetComponent<RectTransform>());
            backdropGo.GetComponent<Image>().color = new Color(0.03f, 0.06f, 0.10f, 0.60f);
            backdropGo.GetComponent<Button>().onClick.AddListener(Close);

            // Centered Modal Window
            var cardGo = new GameObject("ModalCard", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(VerticalLayoutGroup));
            cardGo.transform.SetParent(_canvasGo.transform, false);
            NativeUIStyles.ApplyRoundedBackground(cardGo.GetComponent<Image>(), NativeUIStyles.PanelBgColor, largeRadius: true);

            _modalCardRect = cardGo.GetComponent<RectTransform>();
            _modalCardRect.anchorMin = new Vector2(0.5f, 0.5f);
            _modalCardRect.anchorMax = new Vector2(0.5f, 0.5f);
            _modalCardRect.pivot = new Vector2(0.5f, 0.5f);
            _modalCardRect.sizeDelta = new Vector2(840f, 590f);

            var vl = cardGo.GetComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(16, 16, 14, 14);
            vl.spacing = 10f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;
            vl.childForceExpandWidth = true;
            vl.childForceExpandHeight = false;

            _modalContentRoot = cardGo.transform;
            _canvasGo.SetActive(false);
        }

        private void SelectUnitAndLoadDrafts(PropertyUnit unit)
        {
            _selectedUnitId = unit.UnitId;

            int suggested = Plugin.Leases.CalculateBaseSuggestedRent(_lotGuid, unit);
            int rent = unit.Lease != null && unit.Lease.RentPerPeriod > 0 ? unit.Lease.RentPerPeriod : suggested;
            int days = unit.Lease != null && unit.Lease.PeriodDays > 0 ? unit.Lease.PeriodDays : LeaseService.DefaultPeriodDays;
            int dep = unit.Lease != null ? unit.Lease.SecurityDeposit : Plugin.Leases.CalculateSuggestedDeposit(rent);

            _draftRent = rent.ToString();
            _draftDays = days.ToString();
            _draftDeposit = dep.ToString();

            float openH = unit.CommercialOpenHour ?? MixedUseLotService.DefaultOpenHour;
            float closeH = unit.CommercialCloseHour ?? MixedUseLotService.DefaultCloseHour;
            _draftOpenHour = Mathf.RoundToInt(openH).ToString();
            _draftCloseHour = Mathf.RoundToInt(closeH).ToString();
        }

        private void RebuildModalUI()
        {
            if (!_isOpen || _modalContentRoot == null || _lotGuid == 0)
                return;

            NativeUIStyles.ClearChildren(_modalContentRoot);

            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(_lotGuid, out var lotData) || lotData == null)
            {
                Close();
                return;
            }

            var ownedUnits = GetPlayerOwnedUnits(lotData, currentHh);
            if (ownedUnits.Count == 0)
            {
                Close();
                return;
            }

            var selectedUnit = ownedUnits.FirstOrDefault(u => u.UnitId == _selectedUnitId);
            if (selectedUnit == null)
            {
                selectedUnit = ownedUnits[0];
                SelectUnitAndLoadDrafts(selectedUnit);
            }

            // 1. Top Header Bar
            BuildTopHeader(ownedUnits);

            // 2. Main Split Body (Left: Owned Units Scroll | Right: Unit Management Scroll)
            var bodySplit = new GameObject("SplitBody", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            bodySplit.transform.SetParent(_modalContentRoot, false);
            var bodyLe = bodySplit.GetComponent<LayoutElement>();
            bodyLe.flexibleHeight = 1f;
            bodyLe.preferredHeight = 470f;

            var bhl = bodySplit.GetComponent<HorizontalLayoutGroup>();
            bhl.spacing = 12f;
            bhl.childControlWidth = true;
            bhl.childControlHeight = true;
            bhl.childForceExpandWidth = false;
            bhl.childForceExpandHeight = true;

            BuildLeftSidebar(bodySplit.transform, lotData, ownedUnits, selectedUnit);
            BuildRightDetailPane(bodySplit.transform, selectedUnit);

            // 3. Optional Status Banner
            if (!string.IsNullOrEmpty(_statusBanner))
            {
                NativeUIStyles.CreateText(
                    _modalContentRoot,
                    "StatusBanner",
                    _statusBanner,
                    12f,
                    FontStyles.Italic,
                    NativeUIStyles.GoldAccentColor,
                    TextAlignmentOptions.Left);
            }

            NativeUIStyles.CreateFloatingCornerCloseButton(_modalContentRoot, Close);

            Canvas.ForceUpdateCanvases();
            if (_modalCardRect != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(_modalCardRect);
        }

        private void BuildTopHeader(List<PropertyUnit> ownedUnits)
        {
            var headerBox = NativeUIStyles.CreateBox(_modalContentRoot!, "Header", NativeUIStyles.HeaderBgColor, 50f);
            var hl = headerBox.AddComponent<HorizontalLayoutGroup>();
            hl.padding = new RectOffset(14, 12, 8, 8);
            hl.spacing = 10f;
            hl.childAlignment = TextAnchor.MiddleLeft;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = false;

            var titleCol = new GameObject("TitleCol", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            titleCol.transform.SetParent(headerBox.transform, false);
            titleCol.GetComponent<LayoutElement>().flexibleWidth = 1f;
            var tvl = titleCol.GetComponent<VerticalLayoutGroup>();
            tvl.spacing = 2f;
            tvl.childControlWidth = true;
            tvl.childControlHeight = true;

            NativeUIStyles.CreateText(titleCol.transform, "Title", Loc.T("mgmt.window_title"), 17f, FontStyles.Bold, Color.white);

            string addr = string.Empty;
            try
            {
                ulong liveGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(_lotGuid);
                var perim = ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(liveGuid != 0 ? liveGuid : _lotGuid)
                    ?? ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(_lotGuid);
                addr = perim?.GetAddress() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(addr))
                    addr = LotManager.Instance?.GetLotByGUID(liveGuid != 0 ? liveGuid : _lotGuid)?.GetAddress() ?? string.Empty;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("PropertyManagementModal", ex);
            }

            int activeLeases = ownedUnits.Count(u => u.Occupancy == OccupancyStatus.Rented && u.Lease?.TenantHouseholdGuid != 0);
            int totalRentPerCycle = ownedUnits
                .Where(u => u.Occupancy == OccupancyStatus.Rented && u.Lease != null)
                .Sum(u => u.Lease!.RentPerPeriod);

            string summaryText = !string.IsNullOrWhiteSpace(addr)
                ? Loc.T("mgmt.header_summary", addr, ownedUnits.Count, activeLeases, $"{totalRentPerCycle:N0}")
                : Loc.T("mgmt.header_summary_no_addr", ownedUnits.Count, activeLeases, $"{totalRentPerCycle:N0}");

            NativeUIStyles.CreateText(
                titleCol.transform,
                "Subtitle",
                summaryText,
                11.5f,
                FontStyles.Normal,
                NativeUIStyles.PositiveGreenColor,
                wordWrap: false);

            NativeUIStyles.CreateButton(
                headerBox.transform,
                "BtnCenterCameraOnLot",
                Loc.T("mgmt.btn_center_camera"),
                NativeUIStyles.PrimaryBlueColor,
                30f,
                () =>
                {
                    ulong lot = _lotGuid;
                    NativeUIStyles.FocusCameraOnLot(lot);
                    Close();
                },
                width: 145f,
                fontSize: 11.5f);
        }

        private void BuildLeftSidebar(Transform parent, LotMultiPropertyData lotData, List<PropertyUnit> ownedUnits, PropertyUnit selectedUnit)
        {
            var leftCol = NativeUIStyles.CreateBox(parent, "LeftColumn", NativeUIStyles.SectionBgColor, 0f, preferredWidth: 235f);
            var leftLe = leftCol.GetComponent<LayoutElement>();
            leftLe.minWidth = 235f;
            leftLe.preferredWidth = 235f;
            leftLe.flexibleWidth = 0f;

            var vl = leftCol.AddComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(8, 8, 8, 8);
            vl.spacing = 6f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;
            vl.childForceExpandWidth = true;
            vl.childForceExpandHeight = false;

            // If the household owns units across multiple multi-property buildings, show a compact lot switcher.
            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            var allOwnedLots = GetPlayerOwnedLotGuids(currentHh);
            if (allOwnedLots.Count > 1)
            {
                NativeUIStyles.CreateText(
                    leftCol.transform,
                    "LotsSwitcherTitle",
                    Loc.T("mgmt.your_lots_header", allOwnedLots.Count),
                    11.5f,
                    FontStyles.Bold,
                    NativeUIStyles.GoldAccentColor);

                for (int i = 0; i < allOwnedLots.Count; i++)
                {
                    ulong otherLotGuid = allOwnedLots[i];
                    bool isCurrentLot = otherLotGuid == _lotGuid;
                    string lotLabel = ResolveLotShortAddress(otherLotGuid, i + 1);
                    NativeUIStyles.CreateButton(
                        leftCol.transform,
                        $"BtnSwitchLot_{otherLotGuid}",
                        lotLabel,
                        isCurrentLot ? NativeUIStyles.BuyTealColor : NativeUIStyles.NeutralButtonColor,
                        26f,
                        () =>
                        {
                            if (otherLotGuid != _lotGuid)
                                OpenForLot(otherLotGuid);
                        },
                        fontSize: 11f);
                }
            }

            NativeUIStyles.CreateText(
                leftCol.transform,
                "SidebarTitle",
                Loc.T("mgmt.your_units_header", ownedUnits.Count),
                13f,
                FontStyles.Bold,
                Color.white);

            NativeUIStyles.CreateVerticalScrollView(
                leftCol.transform,
                "OwnedUnitsScroll",
                minHeight: 200f,
                preferredHeight: 360f,
                flexibleHeight: 1f,
                spacing: 5f,
                out RectTransform listContent);

            foreach (var unit in ownedUnits)
            {
                bool isSel = unit.UnitId == selectedUnit.UnitId;
                Color bg = isSel ? NativeUIStyles.RowSelectedColor : NativeUIStyles.RowBgColor;

                string statusShort = unit.Occupancy switch
                {
                    OccupancyStatus.Rented => Loc.T("lot_info.pill_leased_out"),
                    OccupancyStatus.ForRent => Loc.T("lot_info.pill_listed_rent"),
                    _ => Loc.T("mgmt.status_owner_use")
                };

                var rowGo = NativeUIStyles.CreateBox(listContent, $"OwnedRow_{unit.UnitId}", bg, 46f);
                var rhl = rowGo.AddComponent<HorizontalLayoutGroup>();
                rhl.padding = new RectOffset(6, 4, 4, 4);
                rhl.spacing = 6f;
                rhl.childAlignment = TextAnchor.MiddleLeft;
                rhl.childControlWidth = true;
                rhl.childControlHeight = true;
                rhl.childForceExpandWidth = false;

                NativeUIStyles.CreateBox(rowGo.transform, "ColorSwatch", NativeUIStyles.GetUnitAccentColor(lotData, unit), minHeight: 28f, preferredWidth: 8f);

                var btn = NativeUIStyles.CreateButton(
                    rowGo.transform,
                    $"SelectOwned_{unit.UnitId}",
                    $"{unit.DisplayName}\n<size=10.5><color=#D5E6F5>{NativeUIStyles.FormatUnitCategoryBadge(unit)} • {statusShort}</color></size>",
                    bg,
                    38f,
                    () =>
                    {
                        SelectUnitAndLoadDrafts(unit);
                        _statusBanner = string.Empty;
                        RebuildModalUI();
                    },
                    fontSize: 12.5f);
                btn.GetComponent<LayoutElement>().flexibleWidth = 1f;

                var tmp = btn.GetComponentInChildren<TextMeshProUGUI>();
                if (tmp != null)
                    tmp.alignment = TextAlignmentOptions.Left;
            }

            NativeUIStyles.CreateButton(
                leftCol.transform,
                "BtnJumpToBuildDivider",
                Loc.T("lot_info.btn_open_divider_build"),
                NativeUIStyles.NeutralButtonColor,
                32f,
                () =>
                {
                    ulong lot = _lotGuid;
                    Close();
                    NativeUIStyles.EnterBuildModeAndOpenDivider(lot);
                },
                fontSize: 11.5f);
        }
    }
}
