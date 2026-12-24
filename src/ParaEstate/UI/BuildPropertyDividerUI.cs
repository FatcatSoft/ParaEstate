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
    /// <summary>
    /// Native uGUI Build Mode Property Divider & Top-Right UIGameBar button.
    /// Allows full lot owners to split/configure the entire lot (or revert to a single lot),
    /// and partial owners to subdivide or merge ONLY their own units while locking others and Town-Op venues.
    /// </summary>
    public partial class BuildPropertyDividerUI : MonoBehaviour
    {
        public static BuildPropertyDividerUI? Instance { get; private set; }

        private const string TopBarButtonName = "ParaEstate_BuildDividerTopBtn";

        private GameObject? _canvasGo;
        private RectTransform? _panelRect;
        private Transform? _panelContentRoot;
        private Transform? _worldBadgesRoot;
        private GameObject? _topBarButtonGo;
        private GameObject? _topBarButtonIsOnGo;
        private bool _topBarButtonIsClonedNative;

        private bool _isOpen;
        private ulong _activeLotGuid;
        private ulong _queuedLotGuidOnBuildEnter;
        private float _queuedExpireTime;

        private string? _selectedUnitId;
        private string _draftNewUnitName = string.Empty;
        private UnitCategory _draftCategory = UnitCategory.Residential;
        private CommonAccessScope _draftCommonAccess = CommonAccessScope.ResidentsOnly;

        private bool _show3dOutlines = true;
        private bool _activeFloorOnly = true;
        private bool _clickFloorToAssign = true;
        private string _feedbackMessage = string.Empty;
        private float _suppressBuildClickUntil;
        private int _lastVisibleFloorLayer = int.MinValue;
        private int _pendingDeferredRebuildFrames;
        private int _openedFrame;
        private bool _isInternalCursorReset;
        private bool _lastSyncedBuildMode;
        private float _nextTopBarSyncTime;

        private GameObject? _outlinesRootGo;
        private Material? _outlineVisibleMaterial;
        private Material? _outlineOccludedMaterial;
        private Material? _outlineDashedMaterial;
        private Texture2D? _outlineDashTexture;
        private readonly List<LineRenderer> _outlinePool = new();
        private int _outlineActiveCount;

        private void Awake()
        {
            Instance = this;
            CreateCanvasAndContainers();
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            ClearWorldOutlines();
            _outlinePool.Clear();

            if (_outlinesRootGo != null)
                Destroy(_outlinesRootGo);

            if (_outlineVisibleMaterial != null)
                Destroy(_outlineVisibleMaterial);

            if (_outlineOccludedMaterial != null)
                Destroy(_outlineOccludedMaterial);

            if (_outlineDashedMaterial != null)
                Destroy(_outlineDashedMaterial);

            if (_outlineDashTexture != null)
                Destroy(_outlineDashTexture);

            if (_canvasGo != null)
                Destroy(_canvasGo);

            if (_topBarButtonGo != null)
                Destroy(_topBarButtonGo);
        }

        public bool IsOpen => _isOpen;

        /// <summary>
        /// True while the dedicated "Unità" Build Mode tool is active and intercepting room clicks.
        /// </summary>
        public bool IsRoomSelectToolActive => _isOpen && _clickFloorToAssign;

        public void OnExternalDefaultCursorClicked()
        {
            if (_isOpen && !_isInternalCursorReset)
            {
                Close();
            }
        }

        public void QueueOpenOnBuildMode(ulong lotGuid)
        {
            _queuedLotGuidOnBuildEnter = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            _queuedExpireTime = Time.unscaledTime + 12f;
        }

        public void OpenForLot(ulong lotGuid)
        {
            if (IsInTownMapView(BuildPermissionService.ResolvePlayer(0)))
                return;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(
                lotGuid != 0 ? lotGuid : Plugin.ZoneRegistry.TryDetectActiveLotGuid());
            if (canonical == 0)
                return;

            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            if (!CanCurrentPlayerUseDividerOnLot(canonical, currentHh))
            {
                UnitEditorWindow.Instance?.ShowAccessToast(Loc.T("divider.err_no_owned_units"));
                return;
            }

            _activeLotGuid = canonical;
            _isOpen = true;
            _clickFloorToAssign = true;
            _openedFrame = Time.frameCount;
            _feedbackMessage = string.Empty;

            CancelActiveBuildToolForUnitMode();

            Plugin.SaveService.EnsureLoadedFromCurrentGame();
            Plugin.ZoneRegistry.RefreshLot(_activeLotGuid);
            EnsureValidSelectedUnit();

            if (NativeUIStyles.IsAutoDefaultUnitName(_draftNewUnitName))
            {
                Plugin.SaveService.CurrentState.Lots.TryGetValue(_activeLotGuid, out var ld);
                _draftNewUnitName = NativeUIStyles.GetDefaultUnitName(ld, _draftCategory);
            }

            if (_canvasGo != null)
                _canvasGo.SetActive(true);

            RebuildPanelUI();
        }

        public void Close()
        {
            _isOpen = false;
            ClearWorldOutlines();

            if (_canvasGo != null)
                _canvasGo.SetActive(false);

            // Restore native Pointer highlight if still in neutral BuildMode.
            try
            {
                var player = BuildPermissionService.ResolvePlayer(0);
                var gameBar = global::UI.Instance != null ? global::UI.GetOrNull<UIGameBar>(0, false) : null;
                if (gameBar != null && gameBar.DefaultCursorIsOn != null &&
                    player != null && player.State == GameStates.BuildMode)
                {
                    gameBar.DefaultCursorIsOn.SetActive(true);
                }
            }
            catch (Exception ex)
            {
                // Ignore if UI is tearing down.
                Plugin.LogVerbose("BuildPropertyDividerUI", ex);
            }
        }

        private void CancelActiveBuildToolForUnitMode()
        {
            _isInternalCursorReset = true;
            try
            {
                if (global::UI.Instance != null)
                {
                    var catalog = global::UI.GetOrNull<UIBuildModeCatalog>(0, false);
                    if (catalog != null && catalog.IsVisible)
                        catalog.OnCancelPlacement();

                    var gameBar = global::UI.GetOrNull<UIGameBar>(0, false);
                    if (gameBar != null)
                    {
                        gameBar.OnButtonDefaultCursor();
                        if (gameBar.DefaultCursorIsOn != null)
                            gameBar.DefaultCursorIsOn.SetActive(false);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogDebug($"[Divider] CancelActiveBuildToolForUnitMode note: {ex.Message}");
            }
            finally
            {
                _isInternalCursorReset = false;
            }
        }

        public void ToggleForActiveLot()
        {
            if (_isOpen)
            {
                Close();
                return;
            }

            ulong detected = Plugin.ZoneRegistry.TryDetectActiveLotGuid();
            OpenForLot(detected);
        }

        /// <summary>
        /// Used by BuildModePatches to block accidental wall/floor/item clicks while interacting
        /// with the Property Divider panel, 3D room badges, or floor-pick mode.
        /// </summary>
        public bool ShouldBlockBuildWorldClick()
        {
            if (Time.unscaledTime < _suppressBuildClickUntil)
                return true;

            if (!_isOpen || Mouse.current == null)
                return false;

            Vector2 screenPos = Mouse.current.position.ReadValue();
            if (_panelRect != null &&
                RectTransformUtility.RectangleContainsScreenPoint(_panelRect, screenPos, null))
            {
                return true;
            }

            return _clickFloorToAssign;
        }

        public void ScheduleDeferredRebuild(int frames = 2)
        {
            if (_isOpen)
                _pendingDeferredRebuildFrames = Mathf.Max(_pendingDeferredRebuildFrames, frames);
        }

        private void Update()
        {
            if (_pendingDeferredRebuildFrames > 0)
            {
                _pendingDeferredRebuildFrames--;
                if (_pendingDeferredRebuildFrames == 0 && _isOpen)
                    RebuildPanelUI();
            }
            bool anyNativeInputFocused = (_isOpen || (PropertyManagementModal.Instance != null && PropertyManagementModal.Instance.IsOpen))
                                         && NativeUIStyles.IsAnyNativeInputFocused();

            var player = BuildPermissionService.ResolvePlayer(0);
            bool inBuildMode = player != null && NativeUIStyles.IsInAnyBuildState(player.State);
            bool inTownMap = IsInTownMapView(player);

            if (!inBuildMode || inTownMap)
            {
                if (_isOpen)
                    Close();
                if (_lastSyncedBuildMode || Time.unscaledTime >= _nextTopBarSyncTime)
                {
                    _lastSyncedBuildMode = false;
                    _nextTopBarSyncTime = Time.unscaledTime + 0.35f;
                    SyncTopRightGameBarButton(false);
                }
                return;
            }

            if (!_lastSyncedBuildMode || Time.unscaledTime >= _nextTopBarSyncTime)
            {
                _lastSyncedBuildMode = true;
                _nextTopBarSyncTime = Time.unscaledTime + 0.35f;
                SyncTopRightGameBarButton(inBuildMode);
            }

            // Auto-open if queued from UILotInfo ("Split into Units" / "Open Divider in Build Mode")
            if (_queuedLotGuidOnBuildEnter != 0)
            {
                if (Time.unscaledTime > _queuedExpireTime)
                {
                    _queuedLotGuidOnBuildEnter = 0;
                }
                else
                {
                    ulong canonicalQueued = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(_queuedLotGuidOnBuildEnter);
                    if (Plugin.ZoneRegistry.GetLotWallZones(canonicalQueued).Count > 0 || Time.unscaledTime > _queuedExpireTime - 9f)
                    {
                        ulong target = canonicalQueued;
                        _queuedLotGuidOnBuildEnter = 0;
                        OpenForLot(target);
                    }
                }
            }

            if (!_isOpen)
                return;

            // Exclusive tool behavior (like Hammer / Eyedropper): if the player switches to another Build Mode tool
            // (Walls, Paint, Bulldozer, Pipette, Terrain) or picks an item from the catalog, exit Unit mode cleanly.
            if (Time.frameCount > _openedFrame + 2 && player != null)
            {
                if (player.State != GameStates.BuildMode || player.ItemInPlacement != null)
                {
                    Close();
                    return;
                }
            }

            if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame && !anyNativeInputFocused)
            {
                Close();
                return;
            }

            // Automatically refresh 3D floor outlines whenever the player changes visible floor in Build Mode.
            if (_show3dOutlines && _activeFloorOnly && _activeLotGuid != 0)
            {
                var zones = Plugin.ZoneRegistry.GetLotWallZones(_activeLotGuid);
                int currentFloor = ZoneRegistryService.GetHighestVisibleLayer(zones);
                if (currentFloor != _lastVisibleFloorLayer)
                {
                    _lastVisibleFloorLayer = currentFloor;
                    if (Plugin.SaveService.CurrentState.Lots.TryGetValue(_activeLotGuid, out var ld) && ld != null && ld.IsMultiPropertyEnabled)
                    {
                        ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
                        bool fullOwner = Plugin.Ownership.CanHouseholdManageFullLot(_activeLotGuid, currentHh);
                        RebuildWorldOutlines(ld, zones, currentHh, fullOwner);
                    }
                }
            }

            if (_clickFloorToAssign && _activeLotGuid != 0)
            {
                HandleFloorPickClick();
            }
        }

        private void LateUpdate()
        {
            // Runs AFTER UIGameBar.Update() so Pointer and "Unità" are NEVER highlighted at the same time.
            if (!_isOpen)
                return;

            try
            {
                var gameBar = global::UI.Instance != null ? global::UI.GetOrNull<UIGameBar>(0, false) : null;
                if (gameBar != null && gameBar.DefaultCursorIsOn != null && gameBar.DefaultCursorIsOn.activeSelf)
                {
                    gameBar.DefaultCursorIsOn.SetActive(false);
                }
            }
            catch (Exception ex)
            {
                // Ignore if UI is unavailable.
                Plugin.LogVerbose("BuildPropertyDividerUI", ex);
            }
        }

        private static ulong ResolveTopBarBuildLotGuid()
        {
            var player = BuildPermissionService.ResolvePlayer(0);
            if (player != null && player.CameraLookingAtLotGUID != 0)
            {
                ulong camCanonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(player.CameraLookingAtLotGUID);
                if (camCanonical != 0)
                    return camCanonical;
            }

            return Plugin.ZoneRegistry.TryDetectActiveLotGuid();
        }

        public void SyncTopRightGameBarButton(bool inBuildMode)
        {
            UIGameBar? gameBar = null;
            try
            {
                if (global::UI.Instance != null)
                    gameBar = global::UI.GetOrNull<UIGameBar>(0, false);
            }
            catch
            {
                return;
            }

            if (gameBar == null || gameBar.HorizontalLayoutGroup == null)
                return;

            NativeUIStyles.HarvestFromGameBar(gameBar);

            if (_topBarButtonGo == null)
            {
                CreateTopBarButton(gameBar);
            }

            if (_topBarButtonGo == null)
                return;

            bool shouldShow = false;
            if (inBuildMode && gameBar.IsVisible)
            {
                ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
                ulong activeLot = _activeLotGuid != 0 && _isOpen
                    ? _activeLotGuid
                    : ResolveTopBarBuildLotGuid();

                shouldShow = CanCurrentPlayerUseDividerOnLot(activeLot, currentHh);
            }

            if (_topBarButtonGo.activeSelf != shouldShow)
            {
                _topBarButtonGo.SetActive(shouldShow);
            }

            if (shouldShow)
            {
                if (_topBarButtonIsClonedNative)
                {
                    if (_topBarButtonIsOnGo != null && _topBarButtonIsOnGo.activeSelf != _isOpen)
                        _topBarButtonIsOnGo.SetActive(_isOpen);
                }
                else
                {
                    var bgImg = _topBarButtonGo.GetComponent<Image>();
                    if (bgImg != null)
                    {
                        bool hasCustom = NativeUIStyles.HasCustomDividerIcon();
                        bgImg.color = _isOpen
                            ? NativeUIStyles.PrimaryBlueColor
                            : (hasCustom ? new Color(0f, 0f, 0f, 0.01f) : NativeUIStyles.HeaderBgColor);
                    }
                }

                // While our exclusive "Unità" tool is active, turn off the Pointer arrow's active highlight
                // so only "Unità" is lit up in blue (just like Hammer / Eyedropper).
                if (_isOpen && gameBar.DefaultCursorIsOn != null && gameBar.DefaultCursorIsOn.activeSelf)
                {
                    gameBar.DefaultCursorIsOn.SetActive(false);
                }
            }
        }

        private void CreateTopBarButton(UIGameBar gameBar)
        {
            Transform parent = gameBar.HorizontalLayoutGroup.transform;
            Transform? existing = parent.Find(TopBarButtonName);
            if (existing != null)
            {
                _topBarButtonGo = existing.gameObject;
                return;
            }

            var iconSprite = NativeUIStyles.GetDividerIcon();

            // Prefer cloning Paralives' native ButtonBulldoze so we inherit the exact native hover gray backdrop,
            // smooth icon scale-up animation (ParaButtonAnimationScale), click/hover audio, and active blue highlight!
            if (gameBar.ButtonBulldoze != null && iconSprite != null)
            {
                var clone = Instantiate(gameBar.ButtonBulldoze, parent, false);
                clone.name = TopBarButtonName;

                if (gameBar.ButtonBulldozeLot != null && gameBar.ButtonBulldozeLot.transform.parent == parent)
                    clone.transform.SetSiblingIndex(gameBar.ButtonBulldozeLot.transform.GetSiblingIndex() + 1);
                else if (gameBar.SpacingBuildMode != null && gameBar.SpacingBuildMode.transform.parent == parent)
                    clone.transform.SetSiblingIndex(gameBar.SpacingBuildMode.transform.GetSiblingIndex() + 1);

                // Remove ALL cloned tooltip openers (e.g. TooltipOpenerWithVideo for Demolition)
                // and attach a clean native TooltipOpenerSimple showing "Mod".
                foreach (var tt in clone.GetComponentsInChildren<TooltipOpenerBase>(true))
                    DestroyImmediate(tt);

                var tooltipHost = (clone.GetComponent<ParaButton>() ?? clone.GetComponentInChildren<ParaButton>(true))?.gameObject ?? clone;
                var simpleTooltip = tooltipHost.AddComponent<TooltipOpenerSimple>();
                simpleTooltip.TranslationKeyOfTextToShow = string.Empty;
                simpleTooltip.TextToShow = "Mod";

                // Find the cloned active-state blue highlight object (matching BulldozeIsOn).
                if (gameBar.BulldozeIsOn != null)
                {
                    _topBarButtonIsOnGo = FindDescendantByName(clone.transform, gameBar.BulldozeIsOn.name);
                    if (_topBarButtonIsOnGo != null)
                        _topBarButtonIsOnGo.SetActive(false);
                }

                // Swap the Hammer icon sprite with our custom ParaEstate_icon.png sprite.
                Sprite? hammerSprite = FindPrimaryIconSprite(gameBar.ButtonBulldoze.transform, gameBar.BulldozeIsOn);
                var images = clone.GetComponentsInChildren<Image>(true);
                bool swappedIcon = false;
                for (int i = 0; i < images.Length; i++)
                {
                    var imgComp = images[i];
                    if (imgComp == null)
                        continue;
                    if (_topBarButtonIsOnGo != null && imgComp.transform.IsChildOf(_topBarButtonIsOnGo.transform))
                        continue;

                    if (hammerSprite != null && imgComp.sprite == hammerSprite)
                    {
                        imgComp.sprite = iconSprite;
                        imgComp.preserveAspect = true;
                        swappedIcon = true;
                        break;
                    }
                }

                if (!swappedIcon)
                {
                    // Fallback: swap the first non-sliced child Image that has a sprite.
                    for (int i = 0; i < images.Length; i++)
                    {
                        var imgComp = images[i];
                        if (imgComp == null || imgComp.gameObject == clone || imgComp.sprite == null || imgComp.type == Image.Type.Sliced)
                            continue;
                        if (_topBarButtonIsOnGo != null && imgComp.transform.IsChildOf(_topBarButtonIsOnGo.transform))
                            continue;

                        imgComp.sprite = iconSprite;
                        imgComp.preserveAspect = true;
                        break;
                    }
                }

                // Strip ALL native actions (ButtonOpenUIWindow, ButtonCreateMessageEntity, tooltips, shortcuts, UnityEvents)
                // and bind only ToggleForActiveLot.
                NativeUIStyles.StripClonedButtonActionsAndBind(clone, ToggleForActiveLot);

                _topBarButtonGo = clone;
                _topBarButtonIsClonedNative = true;
                _topBarButtonGo.SetActive(false);
                return;
            }

            // Fallback procedural button if ButtonBulldoze was unavailable
            var btnGo = new GameObject(
                TopBarButtonName,
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(Image),
                typeof(Button),
                typeof(HorizontalLayoutGroup),
                typeof(LayoutElement));
            btnGo.transform.SetParent(parent, false);

            if (gameBar.ButtonBulldozeLot != null && gameBar.ButtonBulldozeLot.transform.parent == parent)
                btnGo.transform.SetSiblingIndex(gameBar.ButtonBulldozeLot.transform.GetSiblingIndex() + 1);
            else if (gameBar.SpacingBuildMode != null && gameBar.SpacingBuildMode.transform.parent == parent)
                btnGo.transform.SetSiblingIndex(gameBar.SpacingBuildMode.transform.GetSiblingIndex() + 1);

            bool hasCustomIcon = NativeUIStyles.HasCustomDividerIcon();
            var img = btnGo.GetComponent<Image>();
            NativeUIStyles.ApplyRoundedBackground(img, hasCustomIcon ? new Color(0f, 0f, 0f, 0.01f) : NativeUIStyles.HeaderBgColor);

            float nativeSquareSize = 36f;
            if (gameBar.DefaultCursorIsOn != null && gameBar.DefaultCursorIsOn.transform is RectTransform cursorRt &&
                cursorRt.rect.width >= 24f && cursorRt.rect.width <= 48f)
            {
                nativeSquareSize = Mathf.Round(cursorRt.rect.width);
            }

            var hl = btnGo.GetComponent<HorizontalLayoutGroup>();
            hl.padding = hasCustomIcon ? new RectOffset(2, 2, 2, 2) : new RectOffset(10, 10, 4, 4);
            hl.spacing = 6f;
            hl.childAlignment = TextAnchor.MiddleCenter;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = false;
            hl.childForceExpandHeight = false;

            var le = btnGo.GetComponent<LayoutElement>();
            if (hasCustomIcon)
            {
                le.minWidth = nativeSquareSize;
                le.preferredWidth = nativeSquareSize;
                le.minHeight = nativeSquareSize;
                le.preferredHeight = nativeSquareSize;
            }
            else
            {
                le.minHeight = 36f;
                le.preferredHeight = 36f;
            }

            if (iconSprite != null)
            {
                var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(LayoutElement));
                iconGo.transform.SetParent(btnGo.transform, false);
                var iconImg = iconGo.GetComponent<Image>();
                iconImg.sprite = iconSprite;
                iconImg.preserveAspect = true;
                iconImg.color = Color.white;
                iconImg.raycastTarget = false;

                var iconLe = iconGo.GetComponent<LayoutElement>();
                float iconSize = hasCustomIcon ? Mathf.Max(28f, nativeSquareSize - 4f) : 20f;
                iconLe.minWidth = iconSize;
                iconLe.preferredWidth = iconSize;
                iconLe.minHeight = iconSize;
                iconLe.preferredHeight = iconSize;
            }

            if (!hasCustomIcon)
            {
                NativeUIStyles.CreateText(
                    btnGo.transform,
                    "Label",
                    Loc.T("divider.topbar_button"),
                    12.5f,
                    FontStyles.Bold,
                    Color.white,
                    TextAlignmentOptions.Center,
                    wordWrap: false);
            }

            var btn = btnGo.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            btn.onClick.AddListener(() =>
            {
                if (EventSystem.current != null)
                    EventSystem.current.SetSelectedGameObject(null);
                ToggleForActiveLot();
            });

            _topBarButtonGo = btnGo;
            _topBarButtonIsClonedNative = false;
            _topBarButtonGo.SetActive(false);
        }

        private static GameObject? FindDescendantByName(Transform root, string targetName)
        {
            if (string.IsNullOrEmpty(targetName))
                return null;

            for (int i = 0; i < root.childCount; i++)
            {
                var child = root.GetChild(i);
                if (child.name == targetName)
                    return child.gameObject;

                var nested = FindDescendantByName(child, targetName);
                if (nested != null)
                    return nested;
            }

            return null;
        }

        private static Sprite? FindPrimaryIconSprite(Transform buttonRoot, GameObject? isOnObject)
        {
            var images = buttonRoot.GetComponentsInChildren<Image>(true);
            for (int i = 0; i < images.Length; i++)
            {
                var img = images[i];
                if (img == null || img.transform == buttonRoot || img.sprite == null || img.type == Image.Type.Sliced)
                    continue;
                if (isOnObject != null && img.transform.IsChildOf(isOnObject.transform))
                    continue;

                return img.sprite;
            }

            return null;
        }

        private static bool IsInTownMapView(Player? player)
        {
            if (player == null || PlayerManager.Instance == null)
                return false;

            try
            {
                var hybrid = PlayerManager.Instance.GetHybridPlayer(player.PlayerIndex);
                return hybrid != null && hybrid.IsInTownMap(false);
            }
            catch
            {
                return false;
            }
        }

        private static bool CanCurrentPlayerUseDividerOnLot(ulong lotGuid, ulong currentHh)
        {
            if (lotGuid == 0 || currentHh == 0)
                return false;

            return Plugin.Ownership.DoesHouseholdOwnVanillaLot(lotGuid, currentHh) ||
                   Plugin.Ownership.CanHouseholdManageFullLot(lotGuid, currentHh) ||
                   Plugin.Ownership.DoesHouseholdOwnAnyUnitOnLot(lotGuid, currentHh);
        }

        private void CreateCanvasAndContainers()
        {
            _canvasGo = new GameObject("ParaEstate_BuildDividerCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            DontDestroyOnLoad(_canvasGo);

            var canvas = _canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 25500;

            var scaler = _canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            // 3D floating room badges container (behind panel)
            var badgesGo = new GameObject("WorldRoomBadges", typeof(RectTransform));
            badgesGo.transform.SetParent(_canvasGo.transform, false);
            NativeUIStyles.StretchFull(badgesGo.GetComponent<RectTransform>());
            _worldBadgesRoot = badgesGo.transform;

            // Right-side docked Build Mode Property Divider card
            var panelGo = new GameObject(
                "DividerCard",
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(Image),
                typeof(VerticalLayoutGroup),
                typeof(ContentSizeFitter));
            panelGo.transform.SetParent(_canvasGo.transform, false);
            NativeUIStyles.ApplyRoundedBackground(panelGo.GetComponent<Image>(), NativeUIStyles.PanelBgColor, largeRadius: true);

            _panelRect = panelGo.GetComponent<RectTransform>();
            _panelRect.anchorMin = new Vector2(1f, 1f);
            _panelRect.anchorMax = new Vector2(1f, 1f);
            _panelRect.pivot = new Vector2(1f, 1f);
            _panelRect.anchoredPosition = new Vector2(-42f, -104f);
            _panelRect.sizeDelta = new Vector2(440f, 0f);

            var vl = panelGo.GetComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(14, 14, 14, 14);
            vl.spacing = 8f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;
            vl.childForceExpandWidth = true;
            vl.childForceExpandHeight = false;

            var fitter = panelGo.GetComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _panelContentRoot = panelGo.transform;
            _canvasGo.SetActive(false);
        }
    }
}
