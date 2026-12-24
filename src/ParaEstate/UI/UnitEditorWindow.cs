using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ParaEstate.Models;
using ParaEstate.Services;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ParaEstate.UI
{
    /// <summary>
    /// Lightweight in-game IMGUI editor toggled with F8.
    /// Allows enabling multi-property mode on a lot, creating Common / Residential / Commercial units,
    /// assigning rooms via list or 3D floor clicking, and displaying floating room badges.
    /// </summary>
    public partial class UnitEditorWindow : MonoBehaviour
    {
        public static UnitEditorWindow? Instance { get; private set; }

        private static readonly FieldInfo? AnimatedContentInitedField =
            AccessTools.Field(typeof(Paralives.UIAnimations.AnimatedContent), "_inited");

        private const string TextFieldPrefix = "PA_TextField_";

        private bool _isOpen;
        private bool _hasTextFieldFocus;
        private bool _clearTextFocusNextGui;
        private bool _gameInputSuspended;
        private bool _showRoomLabels = true;
        private bool _showFloorHighlights = true;
        private bool _onlyVisibleFloorLabels = true;
        private bool _pickRoomInWorld;

        private Rect _windowRect = new(24f, 40f, 950f, 740f);
        private Vector2 _unitsScroll;
        private Vector2 _unitRoomsScroll;
        private Vector2 _roomsScroll;
        private Vector2 _dropdownScroll;
        private bool _filterUnassignedOnly;
        private bool _filterActiveFloorOnly;
        private bool _showLotTypeDropdown;
        private bool _showCompanyDropdown;

        private ulong _activeLotGuid;
        private string? _selectedUnitId;
        private string _newUnitName = string.Empty;
        private UnitCategory _newUnitCategory = UnitCategory.Residential;
        private CommonAccessScope _newCommonAccess = CommonAccessScope.ResidentsOnly;
        private string _customPriceInput = string.Empty;
        private string _rentInput = string.Empty;
        private string _rentPeriodInput = "7";
        private string _depositInput = string.Empty;
        private string _statusMessage = string.Empty;

        // Floating toast shown near the cursor when an interaction is blocked (works even when F8 editor is closed).
        private string _toastMessage = string.Empty;
        private float _toastExpireTime;
        private Vector2 _toastGuiPos;
        internal static bool IsShowingModFloatingAlert { get; private set; }
        internal static float SuppressVanillaErrorUntil { get; private set; }

        internal static void SuppressVanillaFloatingErrorsFor(float seconds)
        {
            float until = Time.unscaledTime + seconds;
            if (until > SuppressVanillaErrorUntil)
                SuppressVanillaErrorUntil = until;
        }

        private GUIStyle? _labelBadgeStyle;
        private GUIStyle? _toastStyle;
        private GUIStyle? _windowStyle;
        private GUIStyle? _sectionHeaderStyle;
        private GUIStyle? _unitButtonStyle;
        private Texture2D? _windowBgTex;
        private readonly List<Rect> _badgeRects = new();
        private float _suppressBuildClickUntil;

        // Invisible uGUI blocker synced to _windowRect so clicks do not pass through to Paralives UI or 3D world.
        private GameObject? _blockerCanvasGo;
        private RectTransform? _blockerPanelRect;

        // 3D translucent floor surface highlights for rooms grouped by unit.
        private GameObject? _floorHighlightRootGo;
        private GameObject? _floorFillMeshGo;
        private Mesh? _floorFillMesh;
        private Material? _floorFillMaterial;
        private Material? _floorOutlineMaterial;
        private bool _floorHighlightDirty = true;
        private string _lastFloorHighlightKey = string.Empty;

        // Cached ViewModel for IMGUI OnGUI() passes (refreshed on Layout when dirty or every 0.35s)
        // so Layout + Repaint never recalculate room/unit prices, sorts, or lot queries per frame.
        private bool _viewModelDirty = true;
        private float _nextViewModelRefreshTime;
        private ulong _vmLotGuid;
        private string? _vmSelectedUnitId;
        private string _vmLotTitle = string.Empty;
        private string _vmCompanySummary = string.Empty;
        private List<AssetLot> _vmEditableLots = new();
        private List<ZoneWallObject> _vmZones = new();
        private int _vmMappedWalls;
        private int _vmVisibleRoomsCount;
        private int _vmActiveLayer;
        private int _vmUnassignedCount;
        private readonly List<ZoneWallObject> _vmUnitRooms = new();
        private readonly List<ZoneWallObject> _vmOtherRooms = new();
        private readonly Dictionary<int, int> _vmRoomPrices = new();
        private readonly Dictionary<string, string> _vmUnitButtonLabels = new();

        private void MarkViewModelDirty()
        {
            _viewModelDirty = true;
            _floorHighlightDirty = true;
        }

        private void RefreshViewModelIfNeeded(LotMultiPropertyData? lotData)
        {
            bool isLayoutOrNonGui = Event.current == null || Event.current.type == EventType.Layout;
            bool lotChanged = _vmLotGuid != _activeLotGuid;
            bool stateChanged =
                _viewModelDirty ||
                lotChanged ||
                _vmSelectedUnitId != _selectedUnitId ||
                Time.unscaledTime >= _nextViewModelRefreshTime;

            if (!stateChanged || (!isLayoutOrNonGui && !lotChanged))
                return;

            _viewModelDirty = false;
            _nextViewModelRefreshTime = Time.unscaledTime + 0.35f;
            _vmLotGuid = _activeLotGuid;
            _vmSelectedUnitId = _selectedUnitId;

            _vmEditableLots = Plugin.ZoneRegistry.GetLoadedEditableLots();
            _vmLotTitle = _activeLotGuid == 0 ? Loc.T("editor.lot_none") : Loc.T("editor.lot_fallback_title", _activeLotGuid);
            _vmCompanySummary = string.Empty;

            if (_activeLotGuid != 0)
            {
                ulong liveAssetGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(_activeLotGuid);
                var lotAsset = LotManager.Instance?.GetLotByGUID(liveAssetGuid != 0 ? liveAssetGuid : _activeLotGuid)
                    ?? LotManager.Instance?.GetLotByGUID(_activeLotGuid);
                if (lotAsset != null)
                {
                    string addr = lotAsset.GetAddress();
                    if (!string.IsNullOrEmpty(addr))
                        _vmLotTitle = $"{addr} ({_activeLotGuid})";
                }

                var companies = Plugin.LotIntegrity.GetLotCompanySummary(_activeLotGuid);
                if (companies.Count > 0)
                {
                    var sb = new System.Text.StringBuilder();
                    for (int i = 0; i < companies.Count; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        var c = companies[i];
                        sb.Append(c.IsRabbitHole
                            ? Loc.T("integrity.company_rabbithole_tag", c.DisplayName, c.EmployeeCount)
                            : Loc.T("integrity.company_open_tag", c.DisplayName, c.EmployeeCount));
                    }
                    _vmCompanySummary = Loc.T("integrity.lot_companies_line", sb.ToString());
                }
            }

            _vmUnitRooms.Clear();
            _vmOtherRooms.Clear();
            _vmRoomPrices.Clear();
            _vmUnitButtonLabels.Clear();
            _vmUnassignedCount = 0;

            if (_activeLotGuid == 0 || lotData == null)
            {
                _vmZones = new List<ZoneWallObject>();
                _vmMappedWalls = 0;
                _vmVisibleRoomsCount = 0;
                _vmActiveLayer = 0;
                return;
            }

            _vmZones = Plugin.ZoneRegistry.GetLotWallZones(_activeLotGuid);
            _vmMappedWalls = Plugin.ZoneRegistry.GetMappedWallCount(_activeLotGuid);
            _vmActiveLayer = ZoneRegistryService.GetHighestVisibleLayer(_vmZones);

            PropertyUnit? selectedUnit = null;
            for (int i = 0; i < lotData.Units.Count; i++)
            {
                var unit = lotData.Units[i];
                if (unit.UnitId == _selectedUnitId)
                    selectedUnit = unit;

                float area = Plugin.ZoneRegistry.CalculateUnitSurfaceArea(_activeLotGuid, unit);
                int value = Plugin.ZoneRegistry.CalculateUnitEstimatedValue(_activeLotGuid, unit);

                string ownerTag;
                if (unit.Category == UnitCategory.Common)
                {
                    ownerTag = string.Empty;
                }
                else if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease != null && unit.Lease.TenantHouseholdGuid != 0)
                {
                    ownerTag = Loc.T("editor.unit_tag_rented", Plugin.Ownership.GetHouseholdDisplayName(unit.Lease.TenantHouseholdGuid)).Trim();
                }
                else if (unit.Occupancy == OccupancyStatus.ForRent && unit.Lease != null)
                {
                    ownerTag = Loc.T("editor.unit_tag_for_rent", unit.Lease.RentPerPeriod, unit.Lease.PeriodDays).Trim();
                }
                else if (unit.Category == UnitCategory.Commercial && unit.OwnerHouseholdGuid == 0 && unit.Occupancy == OccupancyStatus.Unassigned)
                {
                    ownerTag = Loc.T("editor.unit_tag_town_business").Trim();
                }
                else
                {
                    ownerTag = Plugin.Ownership.GetHouseholdDisplayName(unit.OwnerHouseholdGuid);
                }

                int unitRoomCount = Plugin.ZoneRegistry.CountSignificantUnitRooms(_activeLotGuid, unit);

                string line1 = $"<b>{unit.DisplayName}</b>  [{FormatCategoryBadge(unit)}]";
                string stats = $"{Loc.T("lot_info.rooms_short", unitRoomCount)}  •  {area:0.#}m²  •  ${value}";
                string line2 = string.IsNullOrEmpty(ownerTag) ? stats : $"{ownerTag}  •  {stats}";
                _vmUnitButtonLabels[unit.UnitId] = $"{line1}\n{line2}";
            }

            for (int i = 0; i < _vmZones.Count; i++)
            {
                var zone = _vmZones[i];

                _vmRoomPrices[zone.InstanceID] = Plugin.ZoneRegistry.CalculateRoomEstimatedValue(_activeLotGuid, zone);

                var ownerUnit = lotData.FindUnitByZoneId(zone.InstanceID);
                if (selectedUnit != null && ownerUnit != null && ownerUnit.UnitId == selectedUnit.UnitId)
                {
                    _vmUnitRooms.Add(zone);
                }
                else
                {
                    if (ownerUnit == null)
                        _vmUnassignedCount++;
                    _vmOtherRooms.Add(zone);
                }
            }

            _vmVisibleRoomsCount = _vmZones.Count;

            _vmUnitRooms.Sort((a, b) =>
            {
                int layerCmp = a.Layer.CompareTo(b.Layer);
                return layerCmp != 0 ? layerCmp : a.InstanceID.CompareTo(b.InstanceID);
            });

            _vmOtherRooms.Sort((a, b) =>
            {
                bool aFree = lotData.FindUnitByZoneId(a.InstanceID) == null;
                bool bFree = lotData.FindUnitByZoneId(b.InstanceID) == null;
                if (aFree != bFree)
                    return aFree ? -1 : 1;

                int layerCmp = a.Layer.CompareTo(b.Layer);
                return layerCmp != 0 ? layerCmp : a.InstanceID.CompareTo(b.InstanceID);
            });
        }

        private void Awake()
        {
            Instance = this;
            _newUnitName = string.Empty;
            const float topMargin = 86f;
            const float rightMargin = 64f;
            float width = Mathf.Min(950f, Screen.width - rightMargin - 24f);
            float height = Mathf.Min(760f, Screen.height - topMargin - 36f);
            float startX = Mathf.Max(24f, Screen.width - width - rightMargin);
            _windowRect = new Rect(startX, topMargin, width, height);
            CreateInputBlocker();
        }

        private void OnDisable()
        {
            SetGameInputSuspended(false);
            ClearFloorHighlights();
        }

        private void OnDestroy()
        {
            SetGameInputSuspended(false);
            ClearFloorHighlights();

            if (Instance == this)
                Instance = null;

            if (_blockerCanvasGo != null)
                Destroy(_blockerCanvasGo);

            if (_floorHighlightRootGo != null)
                Destroy(_floorHighlightRootGo);

            if (_floorFillMesh != null)
                Destroy(_floorFillMesh);

            if (_floorFillMaterial != null)
                Destroy(_floorFillMaterial);

            if (_floorOutlineMaterial != null)
                Destroy(_floorOutlineMaterial);

            if (_windowBgTex != null)
                Destroy(_windowBgTex);
        }

        private void SetGameInputSuspended(bool suspend)
        {
            if (_gameInputSuspended == suspend)
                return;

            _gameInputSuspended = suspend;
            foreach (var playerInput in PlayerInput.all)
            {
                if (playerInput == null)
                    continue;

                if (suspend)
                    playerInput.DeactivateInput();
                else
                    playerInput.ActivateInput();
            }
        }

        /// <summary>
        /// Opens the F8 Unit Editor focused directly on the specified lot.
        /// </summary>
        public void OpenForLot(ulong lotGuid)
        {
            _isOpen = true;
            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (canonical != 0)
            {
                _activeLotGuid = canonical;
                Plugin.SaveService.EnsureLoadedFromCurrentGame();
                Plugin.ZoneRegistry.RefreshLot(_activeLotGuid);
                SyncSelectedUnit();
            }
            else
            {
                DetectOrRefreshActiveLot();
            }
        }

        public void CloseWindow()
        {
            _isOpen = false;
            _pickRoomInWorld = false;
            _hasTextFieldFocus = false;
            SetGameInputSuspended(false);
            ClearFloorHighlights();
            SyncInputBlocker();
        }

        /// <summary>
        /// Displays Paralives' native top-right side notification banner (UINotifications / toast),
        /// optionally showing the current household's primary Para portrait. Falls back to ShowAccessToast if unavailable.
        /// </summary>
        public void ShowNotificationToast(string message, ulong portraitCharacterGuid = 0)
        {
            if (string.IsNullOrWhiteSpace(message))
                return;

            try
            {
                if (NotificationManager.Instance != null)
                {
                    if (portraitCharacterGuid == 0)
                    {
                        var chars = HouseholdManager.Instance?.CurrentHousehold?.Data?.Characters;
                        if (chars != null && chars.Count > 0)
                            portraitCharacterGuid = chars[0];
                    }

                    var data = new NotificationData
                    {
                        NotificationGUID = Patches.BootstrapPatches.ModSideNotificationGuid,
                        CustomString = message,
                        NotificationDisplayType = Setting.NotificationDisplayType.SideOfScreen,
                        CharacterGUIDs = portraitCharacterGuid != 0 ? new[] { portraitCharacterGuid } : null,
                        IsVisualDirty = true
                    };

                    NotificationManager.Instance.ShowNotification(data, ignoreNonHouseholdCharacters: false);
                    LotInfoNativePanel.SyncNotificationsPosition();
                    return;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Notifications] Native side notification failed, falling back to toast: {ex.Message}");
            }

            ShowAccessToast(message, 4.0f);
        }

        /// <summary>
        /// Displays Paralives' native rising red floating alert (UIFloatingText + Setting.FloatingText.ProfileError)
        /// at the current cursor position, falling back to an IMGUI toast only if UIFloatingText is unavailable.
        /// </summary>
        public void ShowAccessToast(string message, float durationSeconds = 2.2f)
        {
            if (string.IsNullOrWhiteSpace(message))
                return;

            Vector2 mousePos = Mouse.current != null
                ? Mouse.current.position.ReadValue()
                : new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);

            try
            {
                if (global::UI.Instance != null)
                {
                    var floatingText = global::UI.Get<UIFloatingText>(0);
                    var ftSettings = global::Settings.Get<Setting.FloatingText>();
                    if (floatingText != null && ftSettings != null && ftSettings.ProfileError != 0)
                    {
                        // Prevent Paralives' UIFloatingText.Background AnimatedContent from playing its
                        // fade-out transition on first-ever show when HasBackground is false (_inited == false),
                        // which otherwise flashes the full-screen dark backdrop for ~1 second on the first click.
                        if (floatingText.Background != null && !floatingText.Background.IsVisible && !floatingText.Background.IsAnimating)
                        {
                            AnimatedContentInitedField?.SetValue(floatingText.Background, true);
                            if (floatingText.Background.Content != null)
                                floatingText.Background.Content.SetActive(false);
                        }

                        floatingText.HideAllItemsWithProfile(ftSettings.ProfileError);
                        IsShowingModFloatingAlert = true;
                        SuppressVanillaErrorUntil = Time.unscaledTime + 0.35f;
                        try
                        {
                            floatingText.ShowAtScreenPosition(ftSettings.ProfileError, message, mousePos);
                        }
                        finally
                        {
                            IsShowingModFloatingAlert = false;
                        }
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                // Fall back to IMGUI toast below if UIFloatingText is not ready.
                Plugin.LogVerbose("UnitEditorWindow", ex);
            }

            _toastMessage = message;
            _toastExpireTime = Time.unscaledTime + durationSeconds;
            _toastGuiPos = new Vector2(mousePos.x, Screen.height - mousePos.y);
        }

        /// <summary>
        /// Returns true while the user is focused inside one of the editor's text fields
        /// so Paralives suppresses gameplay hotkeys (speed, rotate, camera WASD, etc.).
        /// </summary>
        public bool IsTypingInTextField => _isOpen && _hasTextFieldFocus;

        /// <summary>
        /// Returns true if the given screen-space cursor position (bottom-left origin)
        /// is currently over the open editor window or any clickable 3D room badge.
        /// </summary>
        public bool IsScreenPointOverWindow(Vector2 screenPosBottomLeft)
        {
            if (PropertyManagementModal.Instance != null && PropertyManagementModal.Instance.IsOpen)
                return true;

            if (BuildPropertyDividerUI.Instance != null && BuildPropertyDividerUI.Instance.ShouldBlockBuildWorldClick())
                return true;

            if (!_isOpen)
                return false;

            Vector2 guiPos = new(screenPosBottomLeft.x, Screen.height - screenPosBottomLeft.y);
            if (_windowRect.Contains(guiPos))
                return true;

            for (int i = 0; i < _badgeRects.Count; i++)
            {
                if (_badgeRects[i].Contains(guiPos))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Returns true if the current mouse cursor is over the open F8 window, Build Mode Property Divider,
        /// Property Management modal, or any 3D room badge, so Build Mode never processes click-throughs.
        /// </summary>
        public bool IsPointerOverEditorOrBadge()
        {
            if (Time.unscaledTime < _suppressBuildClickUntil)
                return true;

            if (PropertyManagementModal.Instance != null && PropertyManagementModal.Instance.IsOpen)
                return true;

            if (BuildPropertyDividerUI.Instance != null && BuildPropertyDividerUI.Instance.ShouldBlockBuildWorldClick())
                return true;

            if (!_isOpen || Mouse.current == null)
                return false;

            return IsScreenPointOverWindow(Mouse.current.position.ReadValue());
        }

        private void CreateInputBlocker()
        {
            _blockerCanvasGo = new GameObject("ParaEstate_InputBlocker");
            DontDestroyOnLoad(_blockerCanvasGo);

            var canvas = _blockerCanvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 30000;

            _blockerCanvasGo.AddComponent<GraphicRaycaster>();

            var panelGo = new GameObject("BlockerPanel");
            panelGo.transform.SetParent(_blockerCanvasGo.transform, false);

            var image = panelGo.AddComponent<Image>();
            image.color = new Color(0f, 0f, 0f, 0f);
            image.raycastTarget = true;

            _blockerPanelRect = panelGo.GetComponent<RectTransform>();
            _blockerPanelRect.anchorMin = new Vector2(0f, 1f);
            _blockerPanelRect.anchorMax = new Vector2(0f, 1f);
            _blockerPanelRect.pivot = new Vector2(0f, 1f);

            _blockerCanvasGo.SetActive(false);
        }

        private void SyncInputBlocker()
        {
            if (_blockerCanvasGo == null || _blockerPanelRect == null)
                return;

            if (_blockerCanvasGo.activeSelf != _isOpen)
                _blockerCanvasGo.SetActive(_isOpen);

            if (_isOpen)
            {
                _blockerPanelRect.anchoredPosition = new Vector2(_windowRect.x, -_windowRect.y);
                _blockerPanelRect.sizeDelta = new Vector2(_windowRect.width, _windowRect.height);
            }
        }

        private void Update()
        {
            // Self-heal FreezeCameraMovement if a blocked Build Mode transform left it stuck on true
            // (which freezes WASD and mouse panning while leaving Q/E rotation working).
            var players = PlayerManager.Instance?.Players;
            if (players != null && players.Count > 0)
            {
                var p = players[0];
                if (p != null && p.FreezeCameraMovement &&
                    p.ItemInPlacement == null &&
                    p.ItemInRotation == null &&
                    p.ItemInResize == null &&
                    p.ItemInScale == null)
                {
                    p.FreezeCameraMovement = false;
                }
            }

            var keyboard = Keyboard.current;
            if (!Plugin.Settings.EnableDebugEditor.Value && _isOpen)
            {
                _isOpen = false;
                _pickRoomInWorld = false;
                _hasTextFieldFocus = false;
            }
            else if (Plugin.Settings.IsDebugEditorHotkeyPressed())
            {
                _isOpen = !_isOpen;
                if (_isOpen)
                {
                    DetectOrRefreshActiveLot();
                }
                else
                {
                    _pickRoomInWorld = false;
                    _hasTextFieldFocus = false;
                }
            }

            if (_isOpen && _hasTextFieldFocus)
            {
                bool clickedOutside = false;
                var mouse = Mouse.current;
                if (mouse != null &&
                    (mouse.leftButton.wasPressedThisFrame ||
                     mouse.rightButton.wasPressedThisFrame ||
                     mouse.middleButton.wasPressedThisFrame))
                {
                    Vector2 sp = mouse.position.ReadValue();
                    Vector2 gp = new(sp.x, Screen.height - sp.y);
                    if (!_windowRect.Contains(gp))
                        clickedOutside = true;
                }

                bool pressedDoneKey = keyboard != null &&
                    (keyboard.escapeKey.wasPressedThisFrame ||
                     keyboard.enterKey.wasPressedThisFrame ||
                     keyboard.numpadEnterKey.wasPressedThisFrame);

                if (clickedOutside || pressedDoneKey)
                {
                    _hasTextFieldFocus = false;
                    _clearTextFocusNextGui = true;
                    SetGameInputSuspended(false);
                }
            }

            if (_isOpen && _pickRoomInWorld)
            {
                HandleWorldRoomPick();
            }

            SetGameInputSuspended(_isOpen && _hasTextFieldFocus);
            SyncInputBlocker();
            SyncFloorHighlights();
        }

        private void OnGUI()
        {
            bool hasActiveToast = !string.IsNullOrEmpty(_toastMessage) && Time.unscaledTime < _toastExpireTime;
            if (!_isOpen && !hasActiveToast)
                return;

            EnsureStyles();

            if (hasActiveToast)
            {
                DrawAccessToast();
            }

            if (!_isOpen)
                return;

            if (IsInTownView())
            {
                DrawTownMapLotBadges();
            }
            else if (_showRoomLabels && _activeLotGuid != 0)
            {
                DrawWorldRoomLabels();
            }
            else
            {
                _badgeRects.Clear();
            }

            _windowRect = GUI.Window(847291, _windowRect, DrawWindow, Loc.T("editor.window_title"), _windowStyle!);
            SyncInputBlocker();
        }

        private void DrawAccessToast()
        {
            var content = new GUIContent(_toastMessage);
            Vector2 size = _toastStyle!.CalcSize(content);
            float width = size.x + 24f;
            float height = size.y + 12f;
            float x = Mathf.Clamp(_toastGuiPos.x - width * 0.5f, 12f, Screen.width - width - 12f);
            float y = Mathf.Clamp(_toastGuiPos.y - height - 14f, 12f, Screen.height - height - 12f);

            Color prevBg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.75f, 0.18f, 0.18f, 0.96f);
            GUI.Box(new Rect(x, y, width, height), content, _toastStyle);
            GUI.backgroundColor = prevBg;
        }

        private void DetectOrRefreshActiveLot()
        {
            Plugin.SaveService.EnsureLoadedFromCurrentGame();

            ulong detected = Plugin.ZoneRegistry.TryDetectActiveLotGuid();
            if (detected != 0)
            {
                _activeLotGuid = detected;
            }

            if (_activeLotGuid != 0)
            {
                Plugin.ZoneRegistry.RefreshLot(_activeLotGuid);
                SyncSelectedUnit();
            }
        }

        private void SyncSelectedUnit()
        {
            if (_activeLotGuid == 0)
            {
                _selectedUnitId = null;
                return;
            }

            if (Plugin.SaveService.CurrentState.Lots.TryGetValue(_activeLotGuid, out var lotData) &&
                lotData.Units.Count > 0)
            {
                if (_selectedUnitId == null || lotData.Units.All(u => u.UnitId != _selectedUnitId))
                {
                    SelectUnit(lotData.Units[0]);
                }
            }
            else
            {
                _selectedUnitId = null;
                _customPriceInput = string.Empty;
            }
        }

        private void SelectUnit(PropertyUnit unit)
        {
            _selectedUnitId = unit.UnitId;
            _unitRoomsScroll = Vector2.zero;
            _floorHighlightDirty = true;
            _showLotTypeDropdown = false;
            _showCompanyDropdown = false;
            _customPriceInput = unit.CustomSalePrice.HasValue ? unit.CustomSalePrice.Value.ToString() : string.Empty;

            int suggestedRent = Plugin.Leases.CalculateSuggestedRent(_activeLotGuid, unit);
            int periodDays = unit.Lease != null && unit.Lease.PeriodDays > 0
                ? unit.Lease.PeriodDays
                : Services.LeaseService.DefaultPeriodDays;
            int deposit = unit.Lease != null
                ? unit.Lease.SecurityDeposit
                : Plugin.Leases.CalculateSuggestedDeposit(suggestedRent);

            _rentInput = suggestedRent.ToString();
            _rentPeriodInput = periodDays.ToString();
            _depositInput = deposit.ToString();
        }

        private void HandleWorldRoomPick()
        {
            var mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame)
                return;

            Vector2 screenPos = mouse.position.ReadValue();
            // Convert InputSystem bottom-left coordinates to IMGUI top-left coordinates to ignore clicks inside the editor window.
            Vector2 guiPos = new(screenPos.x, Screen.height - screenPos.y);
            if (_windowRect.Contains(guiPos))
                return;

            var cam = Camera.main;
            if (cam == null)
                return;

            Ray ray = cam.ScreenPointToRay(new Vector3(screenPos.x, screenPos.y, 0f));
            ZoneWallObject? wallZone = TryPickRoomByPolygon(ray) ?? TryPickRoomByPhysics(ray);
            if (wallZone == null || wallZone.IsGlobal)
                return;

            ulong pickedCanonicalLot = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(wallZone.LotPlacedOnGUID);
            if (pickedCanonicalLot != 0 && pickedCanonicalLot != _activeLotGuid)
            {
                _activeLotGuid = pickedCanonicalLot;
                Plugin.ZoneRegistry.RefreshLot(_activeLotGuid);
                SyncSelectedUnit();
            }

            var lotData = Plugin.SaveService.GetOrCreateLot(_activeLotGuid);
            ToggleZoneAssignment(lotData, wallZone);
        }

        private void ToggleZoneAssignment(LotMultiPropertyData lotData, ZoneWallObject wallZone)
        {
            var selectedUnit = lotData.Units.FirstOrDefault(u => u.UnitId == _selectedUnitId);
            if (selectedUnit == null)
            {
                _statusMessage = Loc.T("editor.status_select_unit_first");
                return;
            }

            if (selectedUnit.ZoneInstanceIds.Contains(wallZone.InstanceID))
            {
                Plugin.ZoneRegistry.UnassignZone(lotData, wallZone.InstanceID);
                Plugin.SaveService.SaveCurrent();
                _statusMessage = Loc.T("editor.status_room_unassigned", wallZone.InstanceID);
            }
            else
            {
                Plugin.ZoneRegistry.AssignZoneToUnit(lotData, selectedUnit, wallZone);
                Plugin.SaveService.SaveCurrent();
                _statusMessage = Loc.T("editor.status_room_assigned", wallZone.InstanceID, selectedUnit.DisplayName);
            }

            _suppressBuildClickUntil = Time.unscaledTime + 0.2f;
            _floorHighlightDirty = true;
        }

        /// <summary>
        /// Intersects the mouse ray with each visible floor plane and checks 2D point-in-polygon
        /// against ZoneWallObject.Segments. Works in both Live Mode and Build Mode regardless of colliders.
        /// </summary>
        private ZoneWallObject? TryPickRoomByPolygon(Ray ray)
        {
            if (_activeLotGuid == 0)
                return null;

            var zones = Plugin.ZoneRegistry.GetLotWallZones(_activeLotGuid);
            if (zones.Count == 0)
                return null;

            int activeLayer = ZoneRegistryService.GetHighestVisibleLayer(zones);
            IEnumerable<ZoneWallObject> candidates = _onlyVisibleFloorLabels
                ? zones.Where(z => z.Layer == activeLayer).OrderBy(z => z.SurfaceArea)
                : zones.Where(z => !z.InvisibleBecauseOfLayers).OrderByDescending(z => z.Layer).ThenBy(z => z.SurfaceArea);

            foreach (var zone in candidates)
            {
                float planeY = Services.ZoneRegistryService.GetZoneFloorWorldY(zone);
                var floorPlane = new Plane(Vector3.up, new Vector3(0f, planeY, 0f));
                if (!floorPlane.Raycast(ray, out float enter) || enter <= 0f)
                    continue;

                Vector3 hitPoint = ray.GetPoint(enter);
                if (Services.ZoneRegistryService.IsPointInsideZoneXZ(zone, hitPoint.x, hitPoint.z))
                    return zone;
            }

            return null;
        }

        private static ZoneWallObject? TryPickRoomByPhysics(Ray ray)
        {
            var hits = Physics.RaycastAll(ray, 500f);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

            foreach (var hit in hits)
            {
                var renderer = hit.collider.GetComponent<ZoneWallPlatformRenderer>()
                    ?? hit.collider.GetComponentInParent<ZoneWallPlatformRenderer>();

                var wallZone = renderer?.WallZonePlatform?.WallZone;
                if (wallZone != null && !wallZone.IsGlobal)
                    return wallZone;
            }

            return null;
        }

        private void DrawWindow(int windowId)
        {
            GUILayout.BeginVertical(GUILayout.ExpandHeight(true));

            var lotData = _activeLotGuid != 0 ? Plugin.SaveService.GetOrCreateLot(_activeLotGuid) : null;
            RefreshViewModelIfNeeded(lotData);

            DrawLotHeader();
            GUILayout.Space(6f);

            if (_activeLotGuid == 0 || lotData == null)
            {
                GUILayout.Label(Loc.T("editor.no_lot_detected"));
                GUILayout.EndVertical();
                GUI.DragWindow();
                return;
            }

            var zones = _vmZones;
            int mappedWalls = _vmMappedWalls;

            GUILayout.BeginHorizontal();
            bool enabled = GUILayout.Toggle(lotData.IsMultiPropertyEnabled, Loc.T("editor.toggle_multi_property"));
            if (enabled != lotData.IsMultiPropertyEnabled)
            {
                if (enabled)
                {
                    if (Plugin.Ownership.EnableMultiPropertyWithSmartBootstrap(
                        _activeLotGuid,
                        explicitOwnerHouseholdGuid: 0,
                        out ulong resolvedLotGuid,
                        out var initialUnit,
                        out _))
                    {
                        if (resolvedLotGuid != 0)
                            _activeLotGuid = resolvedLotGuid;
                        if (initialUnit != null)
                            _selectedUnitId = initialUnit.UnitId;
                        lotData = Plugin.SaveService.GetOrCreateLot(_activeLotGuid);
                        MarkViewModelDirty();
                        RefreshViewModelIfNeeded(lotData);
                        zones = _vmZones;
                        mappedWalls = _vmMappedWalls;
                    }
                    else
                    {
                        lotData.IsMultiPropertyEnabled = true;
                        MarkViewModelDirty();
                    }
                    _statusMessage = Loc.T("editor.status_multi_enabled");
                }
                else
                {
                    lotData.IsMultiPropertyEnabled = false;
                    MarkViewModelDirty();
                    _statusMessage = Loc.T("editor.status_multi_disabled");
                }
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label(Loc.T("editor.rooms_walls_count", _vmVisibleRoomsCount, mappedWalls));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            _showRoomLabels = GUILayout.Toggle(_showRoomLabels, Loc.T("editor.toggle_3d_labels"));
            bool floorHl = GUILayout.Toggle(_showFloorHighlights, Loc.T("editor.toggle_floor_highlights"));
            if (floorHl != _showFloorHighlights)
            {
                _showFloorHighlights = floorHl;
                _floorHighlightDirty = true;
            }
            bool activeFloor = GUILayout.Toggle(_onlyVisibleFloorLabels, Loc.T("editor.toggle_active_floor"));
            if (activeFloor != _onlyVisibleFloorLabels)
            {
                _onlyVisibleFloorLabels = activeFloor;
                _floorHighlightDirty = true;
            }
            _pickRoomInWorld = GUILayout.Toggle(_pickRoomInWorld, Loc.T("editor.toggle_pick_room"));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            Color prevColor = GUI.contentColor;
            if (Plugin.BuildPermissions.SandboxBuildAnywhere)
                GUI.contentColor = new Color(1f, 0.85f, 0.35f, 1f);
            bool sandbox = GUILayout.Toggle(
                Plugin.BuildPermissions.SandboxBuildAnywhere,
                Loc.T("editor.toggle_sandbox"));
            GUI.contentColor = prevColor;
            if (sandbox != Plugin.BuildPermissions.SandboxBuildAnywhere)
            {
                Plugin.BuildPermissions.SetSandboxBuildAnywhere(sandbox);
                _statusMessage = Loc.T(sandbox ? "editor.status_sandbox_on" : "editor.status_sandbox_off");
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            float leftColumnWidth = Mathf.Max(420f, Mathf.Floor((_windowRect.width - 32f) * 0.505f));
            float estimatedHeaderHeight = 250f;
            if (!string.IsNullOrEmpty(_statusMessage))
                estimatedHeaderHeight += 24f;
            float bodyHeight = Mathf.Max(260f, _windowRect.height - estimatedHeaderHeight);
            GUILayout.BeginHorizontal(GUILayout.ExpandHeight(true));

            // Left column: Create Unit, Units list, Selected Unit details
            GUILayout.BeginVertical(GUILayout.Width(leftColumnWidth), GUILayout.ExpandHeight(true));
            DrawCreateUnitSection(lotData);

            GUILayout.Space(6f);
            DrawUnitsListSection(lotData, bodyHeight);

            GUILayout.Space(6f);
            DrawSelectedUnitDetails(lotData);
            GUILayout.EndVertical();

            GUILayout.Space(8f);

            // Right column: Selected unit's rooms (top) + other rooms on the lot (bottom)
            GUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            DrawRoomsListSection(lotData, zones, bodyHeight);
            GUILayout.EndVertical();

            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Loc.T("editor.btn_save_now"), GUILayout.Height(26f)))
            {
                if (_activeLotGuid != 0)
                {
                    ulong materialized = Plugin.ZoneRegistry.EnsureLotMaterializedInSave(_activeLotGuid);
                    if (materialized != 0 && materialized != _activeLotGuid)
                    {
                        _activeLotGuid = materialized;
                        HouseholdManager.Instance?.RefreshPlayerLots();
                    }
                    else if (LotManager.Instance != null)
                    {
                        ulong liveAsset = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(_activeLotGuid);
                        if (liveAsset != 0)
                            LotManager.Instance.SetLotAssetOrTownLotSaveDirty(liveAsset);
                    }
                }
                Plugin.SaveService.SaveCurrent();
                _statusMessage = Loc.T("editor.status_saved");
            }
            if (GUILayout.Button(Loc.T("editor.btn_refresh_zones"), GUILayout.Height(26f)))
            {
                Plugin.ZoneRegistry.RefreshLot(_activeLotGuid);
                MarkViewModelDirty();
                _statusMessage = Loc.T("editor.status_refreshed_zones");
            }
            if (GUILayout.Button(Loc.T("preset.btn_export"), GUILayout.Height(26f)))
            {
                if (Plugin.NewGamePresets.ExportLotPreset(_activeLotGuid, out string? savedPath, out string? err))
                {
                    string fileName = System.IO.Path.GetFileName(savedPath) ?? "preset.json";
                    _statusMessage = Loc.T("preset.export_ok", fileName);
                    ShowNotificationToast(_statusMessage);
                }
                else
                {
                    _statusMessage = err ?? Loc.T("preset.export_not_multiproperty");
                }
            }
            if (GUILayout.Button(Loc.T("editor.btn_close"), GUILayout.Width(70f), GUILayout.Height(26f)))
            {
                _isOpen = false;
                _pickRoomInWorld = false;
            }
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(_statusMessage))
            {
                GUILayout.Label(_statusMessage);
            }

            if (_clearTextFocusNextGui)
            {
                GUI.FocusControl(null);
                GUIUtility.keyboardControl = 0;
                _clearTextFocusNextGui = false;
                _hasTextFieldFocus = false;
            }
            else if (Event.current.type == EventType.Repaint)
            {
                string focused = GUI.GetNameOfFocusedControl();
                _hasTextFieldFocus = GUIUtility.keyboardControl != 0 &&
                    !string.IsNullOrEmpty(focused) &&
                    focused.StartsWith(TextFieldPrefix, StringComparison.Ordinal);
            }

            GUILayout.EndVertical();
            GUI.DragWindow();
        }

        private void DrawLotHeader()
        {
            var editableLots = _vmEditableLots;

            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T("editor.active_lot", _vmLotTitle), GUILayout.ExpandWidth(true));
            if (GUILayout.Button(Loc.T("editor.btn_detect"), GUILayout.Width(60f)))
            {
                DetectOrRefreshActiveLot();
                MarkViewModelDirty();
            }
            if (editableLots.Count > 1 && GUILayout.Button(Loc.T("editor.btn_next"), GUILayout.Width(50f)))
            {
                int idx = editableLots.FindIndex(l => Plugin.ZoneRegistry.ResolveCanonicalLotGuid(l.GUID) == _activeLotGuid);
                int nextIdx = (idx + 1) % editableLots.Count;
                _activeLotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(editableLots[nextIdx].GUID);
                Plugin.ZoneRegistry.RefreshLot(_activeLotGuid);
                SyncSelectedUnit();
                MarkViewModelDirty();
            }
            GUILayout.EndHorizontal();

            if (_activeLotGuid != 0)
            {
                if (!string.IsNullOrEmpty(_vmCompanySummary))
                {
                    GUILayout.Label(_vmCompanySummary);
                }

                GUILayout.BeginHorizontal();
                Color prevBg = GUI.backgroundColor;
                GUI.backgroundColor = new Color(0.22f, 0.62f, 0.36f, 1f);
                if (GUILayout.Button(Loc.T("editor.btn_buy_lot_free"), GUILayout.Height(24f)))
                {
                    DebugBuySelectedLotFree();
                }
                GUI.backgroundColor = prevBg;
                GUILayout.EndHorizontal();
            }
        }

        private void DebugBuySelectedLotFree()
        {
            if (_activeLotGuid == 0)
                return;

            var hhMgr = HouseholdManager.Instance;
            var currentHh = hhMgr?.CurrentHousehold;
            if (hhMgr == null || currentHh?.Data == null)
            {
                _statusMessage = Loc.T("editor.status_no_household_buy_lot");
                return;
            }

            // 1. Materialize proxy premade lot at $0 cost so it becomes a persistent savegame AssetLot.
            ulong materialized = Plugin.ZoneRegistry.EnsureLotMaterializedInSave(_activeLotGuid);
            if (materialized != 0)
                _activeLotGuid = materialized;

            ulong liveAssetGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(_activeLotGuid);
            ulong targetLotGuid = Services.ZoneRegistryService.IsValidAssetLotGuid(liveAssetGuid)
                ? liveAssetGuid
                : _activeLotGuid;

            // 2. Remove from any other household's OwnedLots to keep single-owner vanilla state clean.
            if (hhMgr.AllHouseholds != null)
            {
                for (int i = 0; i < hhMgr.AllHouseholds.Count; i++)
                {
                    var other = hhMgr.AllHouseholds[i];
                    if (other == null || other.GUID == currentHh.GUID || other.Data?.OwnedLots == null)
                        continue;

                    if (other.Data.OwnedLots.Remove(targetLotGuid) || other.Data.OwnedLots.Remove(_activeLotGuid))
                    {
                        other.IsSaveDirty = true;
                    }
                }
            }

            // 3. Grant ownership to current household for $0.
            currentHh.Data.OwnedLots ??= new List<ulong>();
            if (!currentHh.Data.OwnedLots.Contains(targetLotGuid))
            {
                currentHh.Data.OwnedLots.Add(targetLotGuid);
            }
            currentHh.Data.BoughtLotOnce = true;
            currentHh.IsSaveDirty = true;

            // 4. If multi-property is already enabled on this lot, assign all private units to current household.
            if (Plugin.SaveService.CurrentState.Lots.TryGetValue(_activeLotGuid, out var lotData) &&
                lotData != null && lotData.IsMultiPropertyEnabled)
            {
                foreach (var unit in lotData.Units)
                {
                    if (unit.Category == UnitCategory.Common)
                        continue;

                    unit.OwnerHouseholdGuid = currentHh.GUID;
                    if (unit.Occupancy != OccupancyStatus.Rented)
                        unit.Occupancy = OccupancyStatus.OwnerOccupied;
                }
            }

            // 5. If the lot is still rendered as an impostor, load its real 3D structure immediately.
            var lotAsset = LotManager.Instance?.GetLotByGUID(targetLotGuid);
            if (lotAsset != null && lotAsset.ImpostorObject != null)
            {
                try
                {
                    LotManager.Instance!.ReplaceImpostorWithRealLot(lotAsset, false);
                }
                catch (System.Exception ex)
                {
                    Plugin.Log.LogWarning($"[UnitEditor] ReplaceImpostorWithRealLot skipped for {targetLotGuid}: {ex.Message}");
                }
            }

            hhMgr.RefreshPlayerLots();
            Plugin.ZoneRegistry.RefreshLot(_activeLotGuid);
            Plugin.LotIntegrity.CaptureAndAuditLotIntegrity(_activeLotGuid);
            Plugin.SaveService.SaveCurrent();

            var uiLotInfo = global::UI.Instance != null ? global::UI.GetOrNull<UILotInfo>(0, false) : null;
            if (uiLotInfo != null && uiLotInfo.IsVisible)
                uiLotInfo.Refresh();

            string hhName = Plugin.Ownership.GetHouseholdDisplayName(currentHh.GUID);
            _statusMessage = Loc.T("editor.status_lot_bought_free", targetLotGuid, hhName);
            Plugin.Log.LogInfo($"[Debug] Bought lot {targetLotGuid} for free for household {hhName} ({currentHh.GUID}).");
        }

        private void DrawCreateUnitSection(LotMultiPropertyData lotData)
        {
            if (string.IsNullOrEmpty(_newUnitName))
                _newUnitName = NativeUIStyles.GetDefaultUnitName(lotData, _newUnitCategory);

            GUILayout.BeginVertical("box");
            GUILayout.Label(Loc.T("editor.section_create_unit"));
            GUILayout.BeginHorizontal();
            GUI.SetNextControlName(TextFieldPrefix + "NewName");
            _newUnitName = GUILayout.TextField(_newUnitName, GUILayout.ExpandWidth(true));
            if (GUILayout.Button(FormatCategory(_newUnitCategory), GUILayout.Width(95f)))
            {
                _newUnitCategory = (UnitCategory)(((int)_newUnitCategory + 1) % 3);
                if (NativeUIStyles.IsAutoDefaultUnitName(_newUnitName))
                    _newUnitName = NativeUIStyles.GetDefaultUnitName(lotData, _newUnitCategory);
            }
            if (_newUnitCategory == UnitCategory.Common)
            {
                string scopeLabel = Loc.T(_newCommonAccess == CommonAccessScope.Public ? "category.public" : "category.residents");
                if (GUILayout.Button(scopeLabel, GUILayout.Width(76f)))
                {
                    _newCommonAccess = _newCommonAccess == CommonAccessScope.Public
                        ? CommonAccessScope.ResidentsOnly
                        : CommonAccessScope.Public;
                }
            }
            if (GUILayout.Button(Loc.T("editor.btn_add_unit"), GUILayout.Width(55f)))
            {
                string name = string.IsNullOrWhiteSpace(_newUnitName)
                    ? NativeUIStyles.GetDefaultUnitName(lotData, _newUnitCategory)
                    : _newUnitName.Trim();

                ulong defaultCommercialLotType = 0;
                if (_newUnitCategory == UnitCategory.Commercial)
                {
                    ulong candidateLt = lotData.OriginalLotTypeGuid;
                    if (candidateLt == 0)
                        candidateLt = LotManager.Instance?.GetLotByGUID(_activeLotGuid)?.Data?.LotTypeGUID ?? 0;

                    var lt = Plugin.MixedUse.GetLotType(candidateLt);
                    if (lt != null && lt.CanBeVisitedByPlayer && !lt.CanPurchase)
                        defaultCommercialLotType = lt.GUID;
                }

                var unit = new PropertyUnit
                {
                    DisplayName = name,
                    Category = _newUnitCategory,
                    CommonAccess = _newCommonAccess,
                    CommercialLotTypeGuid = defaultCommercialLotType,
                    Occupancy = _newUnitCategory == UnitCategory.Residential
                        ? OccupancyStatus.ForSale
                        : OccupancyStatus.Unassigned
                };

                lotData.Units.Add(unit);
                lotData.IsMultiPropertyEnabled = true;
                Plugin.LotIntegrity.CaptureAndAuditLotIntegrity(_activeLotGuid);
                SelectUnit(unit);
                _newUnitName = NativeUIStyles.GetDefaultUnitName(lotData, _newUnitCategory);
                _statusMessage = Loc.T("editor.status_unit_created", unit.DisplayName, FormatCategoryBadge(unit));
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
        }

        private void DrawUnitsListSection(LotMultiPropertyData lotData, float bodyHeight)
        {
            GUILayout.Label(Loc.T("editor.section_units_count", lotData.Units.Count), _sectionHeaderStyle!);
            float minUnitsHeight = (_showLotTypeDropdown || _showCompanyDropdown)
                ? 95f
                : Mathf.Clamp(bodyHeight * 0.36f, 120f, 240f);
            _unitsScroll = GUILayout.BeginScrollView(_unitsScroll, "box", GUILayout.ExpandHeight(true), GUILayout.MinHeight(minUnitsHeight));

            if (lotData.Units.Count == 0)
            {
                GUILayout.Label(Loc.T("editor.no_units_yet"));
            }
            else
            {
                for (int i = 0; i < lotData.Units.Count; i++)
                {
                    var unit = lotData.Units[i];
                    bool isSelected = unit.UnitId == _selectedUnitId;

                    GUILayout.BeginHorizontal();
                    GUI.backgroundColor = isSelected ? GetUnitColor(lotData, unit) : Color.white;
                    string label = _vmUnitButtonLabels.TryGetValue(unit.UnitId, out var cachedLabel)
                        ? cachedLabel
                        : $"<b>{unit.DisplayName}</b>  [{FormatCategoryBadge(unit)}]";

                    if (GUILayout.Button(label, _unitButtonStyle!, GUILayout.ExpandWidth(true), GUILayout.Height(38f)))
                    {
                        SelectUnit(unit);
                        MarkViewModelDirty();
                    }
                    GUI.backgroundColor = Color.white;

                    if (GUILayout.Button("X", GUILayout.Width(26f), GUILayout.Height(38f)))
                    {
                        lotData.Units.RemoveAt(i);
                        SyncSelectedUnit();
                        MarkViewModelDirty();
                        _statusMessage = Loc.T("editor.status_unit_deleted", unit.DisplayName);
                        GUILayout.EndHorizontal();
                        break;
                    }
                    GUILayout.EndHorizontal();
                }
            }

            GUILayout.EndScrollView();
        }

        private void DrawSelectedUnitDetails(LotMultiPropertyData lotData)
        {
            var unit = lotData.Units.FirstOrDefault(u => u.UnitId == _selectedUnitId);
            if (unit == null)
                return;

            GUILayout.BeginVertical("box");
            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T("editor.label_name"), GUILayout.Width(48f));
            GUI.SetNextControlName(TextFieldPrefix + "EditName");
            unit.DisplayName = GUILayout.TextField(unit.DisplayName, GUILayout.ExpandWidth(true));
            if (GUILayout.Button(FormatCategory(unit.Category), GUILayout.Width(95f)))
            {
                unit.Category = (UnitCategory)(((int)unit.Category + 1) % 3);
                if (unit.Category == UnitCategory.Common)
                {
                    unit.OwnerHouseholdGuid = 0;
                    unit.Occupancy = OccupancyStatus.Unassigned;
                }
                else if (unit.Category == UnitCategory.Commercial &&
                         unit.OwnerHouseholdGuid == 0 &&
                         unit.Occupancy == OccupancyStatus.ForSale)
                {
                    unit.Occupancy = OccupancyStatus.Unassigned;
                }
                else if (unit.Category == UnitCategory.Residential &&
                         unit.OwnerHouseholdGuid == 0 &&
                         unit.Occupancy == OccupancyStatus.Unassigned)
                {
                    unit.Occupancy = OccupancyStatus.ForSale;
                }
                _floorHighlightDirty = true;
            }
            if (unit.Category == UnitCategory.Common)
            {
                string scopeLabel = Loc.T(unit.CommonAccess == CommonAccessScope.Public ? "category.public" : "category.residents");
                if (GUILayout.Button(scopeLabel, GUILayout.Width(76f)))
                {
                    unit.CommonAccess = unit.CommonAccess == CommonAccessScope.Public
                        ? CommonAccessScope.ResidentsOnly
                        : CommonAccessScope.Public;
                    _floorHighlightDirty = true;
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T("editor.label_price_override"), GUILayout.Width(205f));
            GUI.SetNextControlName(TextFieldPrefix + "Price");
            _customPriceInput = GUILayout.TextField(_customPriceInput, GUILayout.Width(90f));
            if (GUILayout.Button(Loc.T("editor.btn_apply"), GUILayout.Width(60f)))
            {
                if (string.IsNullOrWhiteSpace(_customPriceInput))
                {
                    unit.CustomSalePrice = null;
                    _statusMessage = Loc.T("editor.status_price_auto");
                }
                else if (int.TryParse(_customPriceInput, out int parsed) && parsed >= 0)
                {
                    unit.CustomSalePrice = parsed;
                    _statusMessage = Loc.T("editor.status_price_custom", parsed);
                }
                else
                {
                    _statusMessage = Loc.T("editor.status_price_invalid");
                }
            }
            GUILayout.EndHorizontal();

            if (unit.Category == UnitCategory.Commercial)
            {
                DrawCommercialControls(unit);
            }

            if (unit.Category != UnitCategory.Common)
            {
                DrawOwnershipControls(unit);
                DrawLeaseControls(unit);
            }

            DrawMergeControls(lotData, unit);

            GUILayout.EndVertical();
        }

        private void DrawCommercialControls(PropertyUnit unit)
        {
            string typeLabel = Plugin.MixedUse.GetCommercialTypeLabel(unit);
            string hoursLabel = Plugin.MixedUse.FormatOpeningHours(unit);
            bool isOpen = Plugin.MixedUse.IsCommercialUnitOpen(unit);
            string openBadge = Loc.T(isOpen ? "editor.business_open" : "editor.business_closed");

            // Row 1: Business hours + Venue Preset dropdown + Town-Op / Vacant toggle
            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T("editor.label_business_status", openBadge, hoursLabel), GUILayout.ExpandWidth(true));
            if (GUILayout.Button($"{typeLabel} {(_showLotTypeDropdown ? "▲" : "▼")}", GUILayout.Width(148f)))
            {
                _showLotTypeDropdown = !_showLotTypeDropdown;
                if (_showLotTypeDropdown)
                    _showCompanyDropdown = false;
                _dropdownScroll = Vector2.zero;
            }
            {
                bool isTownOp = unit.IsTownOperated();
                Color prevBg = GUI.backgroundColor;
                if (isTownOp)
                    GUI.backgroundColor = new Color(0.24f, 0.66f, 0.56f, 1f);

                string toggleLabel = isTownOp
                    ? Loc.T("editor.btn_town_op")
                    : (unit.OwnerHouseholdGuid == 0 && unit.Occupancy == OccupancyStatus.ForSale
                        ? Loc.T("editor.btn_vacant")
                        : Loc.T("editor.btn_town_op"));

                if (GUILayout.Button(toggleLabel, GUILayout.Width(72f)))
                {
                    if (isTownOp)
                    {
                        unit.Occupancy = OccupancyStatus.ForSale;
                        Plugin.SaveService.SaveCurrent();
                        RoomVisibilityService.Instance?.MarkDirty();
                        _floorHighlightDirty = true;
                        _statusMessage = Loc.T("editor.status_vacant", unit.DisplayName);
                    }
                    else
                    {
                        if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease != null && unit.Lease.TenantHouseholdGuid != 0)
                            Plugin.Leases.TryEndLease(_activeLotGuid, unit, relistForRent: false, forfeitDeposit: false, out _);
                        else if (unit.Occupancy == OccupancyStatus.ForRent)
                            Plugin.Leases.TryCancelForRent(_activeLotGuid, unit, out _);

                        if (unit.OwnerHouseholdGuid != 0)
                            Plugin.Ownership.AssignUnitOwnerFree(_activeLotGuid, unit, 0);

                        unit.Occupancy = OccupancyStatus.Unassigned;
                        unit.Lease = null;
                        Plugin.SaveService.SaveCurrent();
                        RoomVisibilityService.Instance?.MarkDirty();
                        _floorHighlightDirty = true;
                        _statusMessage = Loc.T("editor.status_town_op", unit.DisplayName);
                    }
                }
                GUI.backgroundColor = prevBg;
            }
            GUILayout.EndHorizontal();

            if (_showLotTypeDropdown)
            {
                var types = Plugin.MixedUse.GetAvailableCommercialLotTypes();
                types.Sort((a, b) => string.Compare(
                    Services.MixedUseLotService.GetLocalizedLotTypeName(a),
                    Services.MixedUseLotService.GetLocalizedLotTypeName(b),
                    System.StringComparison.OrdinalIgnoreCase));

                _dropdownScroll = GUILayout.BeginScrollView(_dropdownScroll, "box", GUILayout.Height(130f));
                Color prevBg = GUI.backgroundColor;

                if (unit.IsOfficeOrCompany)
                    GUI.backgroundColor = new Color(0.20f, 0.65f, 0.52f, 1f);
                if (GUILayout.Button(Loc.T("commercial.type_office_company"), GUILayout.ExpandWidth(true)))
                {
                    unit.IsOfficeOrCompany = true;
                    unit.CommercialLotTypeGuid = 0;
                    if (NativeUIStyles.IsAutoDefaultUnitName(unit.DisplayName) &&
                        Plugin.SaveService.CurrentState.Lots.TryGetValue(_activeLotGuid, out var ld))
                    {
                        unit.DisplayName = NativeUIStyles.GetDefaultUnitName(ld, unit.Category, true);
                    }
                    _showLotTypeDropdown = false;
                    _statusMessage = Loc.T("editor.status_office_on", unit.DisplayName);
                }
                GUI.backgroundColor = prevBg;

                if (!unit.IsOfficeOrCompany && unit.CommercialLotTypeGuid == 0)
                    GUI.backgroundColor = new Color(0.24f, 0.56f, 0.88f, 1f);
                if (GUILayout.Button(Loc.T("mixed_use.custom_commercial"), GUILayout.ExpandWidth(true)))
                {
                    unit.IsOfficeOrCompany = false;
                    unit.CommercialLotTypeGuid = 0;
                    _showLotTypeDropdown = false;
                    _statusMessage = Loc.T("editor.status_custom_commercial", unit.DisplayName);
                }
                GUI.backgroundColor = prevBg;

                for (int i = 0; i < types.Count; i++)
                {
                    var lt = types[i];
                    if (!unit.IsOfficeOrCompany && unit.CommercialLotTypeGuid == lt.GUID)
                        GUI.backgroundColor = new Color(0.24f, 0.56f, 0.88f, 1f);
                    string ltName = Services.MixedUseLotService.GetLocalizedLotTypeName(lt);
                    if (GUILayout.Button(ltName, GUILayout.ExpandWidth(true)))
                    {
                        unit.IsOfficeOrCompany = false;
                        unit.CommercialLotTypeGuid = lt.GUID;
                        _showLotTypeDropdown = false;
                        _statusMessage = Loc.T("editor.status_commercial_type_set", unit.DisplayName, ltName, Plugin.MixedUse.FormatOpeningHours(unit));
                    }
                    GUI.backgroundColor = prevBg;
                }
                GUILayout.EndScrollView();
            }

            // Row 2: Optional linked Setting.Company dropdown (available for both Office/Company and public venues)
            {
                string companyLabel = Plugin.LotIntegrity.GetCompanyDisplayName(unit.AssignedCompanyGuid);
                GUILayout.BeginHorizontal();
                GUILayout.Label(Loc.T(unit.IsOfficeOrCompany ? "commercial.label_company" : "commercial.label_company_optional"), GUILayout.Width(unit.IsOfficeOrCompany ? 62f : 115f));
                if (GUILayout.Button($"{companyLabel} {(_showCompanyDropdown ? "▲" : "▼")}", GUILayout.ExpandWidth(true)))
                {
                    _showCompanyDropdown = !_showCompanyDropdown;
                    if (_showCompanyDropdown)
                        _showLotTypeDropdown = false;
                    _dropdownScroll = Vector2.zero;
                }
                GUILayout.EndHorizontal();

                if (_showCompanyDropdown)
                {
                    var options = Plugin.LotIntegrity.GetCompanyOptions(_activeLotGuid, includeOtherLots: true);
                    _dropdownScroll = GUILayout.BeginScrollView(_dropdownScroll, "box", GUILayout.Height(140f));

                    Color prevBg = GUI.backgroundColor;
                    if (unit.AssignedCompanyGuid == 0)
                        GUI.backgroundColor = new Color(0.24f, 0.56f, 0.88f, 1f);
                    if (GUILayout.Button(Loc.T("commercial.company_none"), GUILayout.ExpandWidth(true)))
                    {
                        Plugin.LotIntegrity.AssignCompanyToUnit(_activeLotGuid, unit, 0, out _statusMessage);
                        _showCompanyDropdown = false;
                    }
                    GUI.backgroundColor = prevBg;

                    for (int i = 0; i < options.Count; i++)
                    {
                        var opt = options[i];
                        if (unit.AssignedCompanyGuid == opt.CompanyGuid)
                            GUI.backgroundColor = new Color(0.24f, 0.56f, 0.88f, 1f);
                        else if (opt.IsOnCurrentLot)
                            GUI.backgroundColor = new Color(0.20f, 0.62f, 0.48f, 1f);

                        string rhTag = Loc.T(opt.IsRabbitHole ? "commercial.tag_rabbithole" : "commercial.tag_open");
                        string locTag = opt.IsOnCurrentLot
                            ? Loc.T("commercial.tag_this_lot")
                            : (opt.IsFreeInTown ? Loc.T("commercial.tag_free") : Loc.T("commercial.tag_other_lot"));
                        string rowText = $"{opt.DisplayName} [{rhTag}] ({locTag})";

                        if (GUILayout.Button(rowText, GUILayout.ExpandWidth(true)))
                        {
                            Plugin.LotIntegrity.AssignCompanyToUnit(_activeLotGuid, unit, opt.CompanyGuid, out _statusMessage);
                            _showCompanyDropdown = false;
                        }
                        GUI.backgroundColor = prevBg;
                    }

                    GUILayout.EndScrollView();
                }
            }
        }

        private void DrawLeaseControls(PropertyUnit unit)
        {
            ulong currentHouseholdGuid = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;

            if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease != null && unit.Lease.TenantHouseholdGuid != 0)
            {
                string tenantName = Plugin.Ownership.GetHouseholdDisplayName(unit.Lease.TenantHouseholdGuid);
                string nextDue = Plugin.Leases.FormatTimeUntilNextRent(unit.Lease);
                string missedNote = unit.Lease.MissedPayments > 0 ? Loc.T("editor.lease_missed_note", unit.Lease.MissedPayments) : string.Empty;

                GUILayout.BeginHorizontal();
                GUILayout.Label(Loc.T("editor.label_tenant_summary", tenantName, unit.Lease.RentPerPeriod, unit.Lease.PeriodDays, nextDue, missedNote), GUILayout.ExpandWidth(true));
                GUILayout.EndHorizontal();

                GUILayout.BeginHorizontal();
                if (GUILayout.Button(Loc.T("editor.btn_collect_rent_now"), GUILayout.Height(21f)))
                {
                    Plugin.Leases.TryCollectRentNow(_activeLotGuid, unit, out _statusMessage);
                }
                if (GUILayout.Button(Loc.T("editor.btn_end_lease"), GUILayout.Width(85f), GUILayout.Height(21f)))
                {
                    Plugin.Leases.TryEndLease(_activeLotGuid, unit, relistForRent: false, forfeitDeposit: false, out _statusMessage);
                }
                GUILayout.EndHorizontal();
                return;
            }

            // Vacant / Owner-occupied / ForRent lease configuration
            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T("editor.label_rent"), GUILayout.Width(42f));
            GUI.SetNextControlName(TextFieldPrefix + "Rent");
            _rentInput = GUILayout.TextField(_rentInput, GUILayout.Width(58f));
            GUILayout.Label(Loc.T("editor.label_days"), GUILayout.Width(44f));
            GUI.SetNextControlName(TextFieldPrefix + "RentDays");
            _rentPeriodInput = GUILayout.TextField(_rentPeriodInput, GUILayout.Width(34f));
            GUILayout.Label(Loc.T("editor.label_deposit"), GUILayout.Width(44f));
            GUI.SetNextControlName(TextFieldPrefix + "Deposit");
            _depositInput = GUILayout.TextField(_depositInput, GUILayout.Width(56f));

            if (unit.Occupancy == OccupancyStatus.ForRent)
            {
                if (GUILayout.Button(Loc.T("editor.btn_unlist"), GUILayout.Width(58f)))
                {
                    Plugin.Leases.TryCancelForRent(_activeLotGuid, unit, out _statusMessage);
                }
            }
            else
            {
                if (GUILayout.Button(Loc.T("editor.btn_list_rent"), GUILayout.Width(72f)))
                {
                    int rent = int.TryParse(_rentInput, out int r) && r > 0 ? r : Plugin.Leases.CalculateSuggestedRent(_activeLotGuid, unit);
                    int days = int.TryParse(_rentPeriodInput, out int d) && d > 0 ? d : Services.LeaseService.DefaultPeriodDays;
                    int dep = int.TryParse(_depositInput, out int dp) && dp >= 0 ? dp : Plugin.Leases.CalculateSuggestedDeposit(rent);
                    Plugin.Leases.TryListForRent(_activeLotGuid, unit, rent, days, dep, out _statusMessage);
                }
            }
            GUILayout.EndHorizontal();

            if (unit.Occupancy == OccupancyStatus.ForRent)
            {
                GUILayout.BeginHorizontal();
                if (currentHouseholdGuid != 0 && unit.OwnerHouseholdGuid != currentHouseholdGuid)
                {
                    if (GUILayout.Button(Loc.T("editor.btn_rent_current_hh"), GUILayout.Height(21f)))
                    {
                        Plugin.Leases.TryRentUnit(_activeLotGuid, unit, currentHouseholdGuid, out _statusMessage);
                    }
                }
                if (GUILayout.Button(Loc.T("editor.btn_assign_tenant_free"), GUILayout.Height(21f)))
                {
                    AssignNextHouseholdAsTenantFree(unit);
                }
                GUILayout.EndHorizontal();
            }
        }

        private void AssignNextHouseholdAsTenantFree(PropertyUnit unit)
        {
            var households = HouseholdManager.Instance?.AllHouseholds;
            if (households == null || households.Count == 0)
            {
                _statusMessage = Loc.T("editor.status_no_households");
                return;
            }

            var candidate = households.FirstOrDefault(h => h != null && h.GUID != 0 && h.GUID != unit.OwnerHouseholdGuid);
            if (candidate == null)
            {
                _statusMessage = Loc.T("editor.status_no_other_household");
                return;
            }

            Plugin.Leases.TryRentUnit(_activeLotGuid, unit, candidate.GUID, out _statusMessage, freeSandboxAssign: true);
        }

        private void DrawMergeControls(LotMultiPropertyData lotData, PropertyUnit selectedUnit)
        {
            var mergeCandidates = lotData.Units
                .Where(u => u.UnitId != selectedUnit.UnitId &&
                            u.Category == selectedUnit.Category &&
                            u.OwnerHouseholdGuid == selectedUnit.OwnerHouseholdGuid)
                .ToList();

            if (mergeCandidates.Count == 0)
                return;

            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T("editor.label_merge_with"), GUILayout.Width(76f));
            foreach (var candidate in mergeCandidates)
            {
                if (GUILayout.Button($"+ {candidate.DisplayName}", GUILayout.Height(21f)))
                {
                    if (Plugin.Ownership.TryMergeUnits(_activeLotGuid, selectedUnit, candidate, out _statusMessage))
                    {
                        Plugin.ZoneRegistry.RefreshLot(_activeLotGuid);
                        _floorHighlightDirty = true;
                    }
                    break;
                }
            }
            GUILayout.EndHorizontal();
        }

        private void DrawOwnershipControls(PropertyUnit unit)
        {
            int price = Plugin.ZoneRegistry.CalculateUnitEstimatedValue(_activeLotGuid, unit);
            string ownerName = Plugin.Ownership.GetHouseholdDisplayName(unit.OwnerHouseholdGuid);
            ulong currentHouseholdGuid = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;

            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T("editor.label_owner", ownerName), GUILayout.ExpandWidth(true));

            if (currentHouseholdGuid != 0 && unit.OwnerHouseholdGuid != currentHouseholdGuid)
            {
                if (GUILayout.Button(Loc.T("editor.btn_buy_price", price), GUILayout.Width(95f)))
                {
                    Plugin.Ownership.TryBuyUnit(_activeLotGuid, unit, currentHouseholdGuid, out _statusMessage, allowAdminBypass: true);
                }
            }

            if (unit.OwnerHouseholdGuid != 0)
            {
                if (GUILayout.Button(Loc.T("editor.btn_sell"), GUILayout.Width(52f)))
                {
                    Plugin.Ownership.TrySellUnit(_activeLotGuid, unit, out _statusMessage);
                }
            }

            if (GUILayout.Button(Loc.T("editor.btn_assign_hh"), GUILayout.Width(76f)))
            {
                CycleUnitHouseholdFree(unit);
            }
            GUILayout.EndHorizontal();
        }

        private void CycleUnitHouseholdFree(PropertyUnit unit)
        {
            var households = HouseholdManager.Instance?.AllHouseholds;
            if (households == null || households.Count == 0)
            {
                _statusMessage = Loc.T("editor.status_no_households");
                return;
            }

            int currentIdx = households.FindIndex(h => h != null && h.GUID == unit.OwnerHouseholdGuid);
            int nextIdx = currentIdx + 1;
            if (nextIdx >= households.Count)
            {
                Plugin.Ownership.AssignUnitOwnerFree(_activeLotGuid, unit, 0);
                _statusMessage = Loc.T("editor.status_set_unowned", unit.DisplayName);
            }
            else
            {
                var nextHh = households[nextIdx];
                Plugin.Ownership.AssignUnitOwnerFree(_activeLotGuid, unit, nextHh.GUID);
                _statusMessage = Loc.T("editor.status_assigned_sandbox", unit.DisplayName, Plugin.Ownership.GetHouseholdDisplayName(nextHh.GUID));
            }
        }
    }
}
