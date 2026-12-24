using System;
using ParaEstate.Services;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ParaEstate.UI
{
    /// <summary>
    /// Native uGUI (Paralives-styled) collapsible status card shown in the top-left corner
    /// of the Main Menu, displaying ParaEstate version, game build compatibility, and
    /// GitHub Releases update status. Automatically hidden once a save is loaded.
    /// </summary>
    public class MainMenuStatusWidget : MonoBehaviour
    {
        private GameObject? _canvasGo;
        private GameObject? _cardGo;
        private GameObject? _bodyGo;
        private GameObject? _detailsButtonGo;
        private GameObject? _detailsBoxGo;
        private GameObject? _actionButtonGo;
        private TextMeshProUGUI? _titleText;
        private TextMeshProUGUI? _toggleText;
        private TextMeshProUGUI? _compatText;
        private TextMeshProUGUI? _updateText;
        private TextMeshProUGUI? _detailsButtonText;
        private TextMeshProUGUI? _detailsText;
        private TextMeshProUGUI? _actionButtonText;
        private Image? _statusDotImg;

        private bool _collapsed;
        private bool _showDetails;
        private float _nextRefreshTime;
        private UIMainMenu? _cachedMainMenu;

        private void OnDestroy()
        {
            if (_canvasGo != null)
            {
                Destroy(_canvasGo);
                _canvasGo = null;
            }
        }

        private void Update()
        {
            if (Time.unscaledTime < _nextRefreshTime)
                return;
            _nextRefreshTime = Time.unscaledTime + 0.4f;

            Plugin.UpdateChecker?.FlushPendingLogsOnMainThread();

            bool shouldShow = ShouldShow();
            if (!shouldShow)
            {
                if (_canvasGo != null && _canvasGo.activeSelf)
                    _canvasGo.SetActive(false);
                return;
            }

            EnsureBuilt();
            if (_canvasGo != null && !_canvasGo.activeSelf)
                _canvasGo.SetActive(true);

            RefreshContent();
        }

        private void EnsureBuilt()
        {
            if (_canvasGo != null)
                return;

            _canvasGo = new GameObject("ParaEstate_MainMenuStatusCanvas",
                typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            DontDestroyOnLoad(_canvasGo);

            var canvas = _canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;

            var scaler = _canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            // Card container anchored top-left
            _cardGo = new GameObject("StatusCard", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            _cardGo.transform.SetParent(_canvasGo.transform, false);

            var cardRt = _cardGo.GetComponent<RectTransform>();
            cardRt.anchorMin = new Vector2(0f, 1f);
            cardRt.anchorMax = new Vector2(0f, 1f);
            cardRt.pivot = new Vector2(0f, 1f);
            cardRt.anchoredPosition = new Vector2(20f, -20f);
            cardRt.sizeDelta = new Vector2(320f, 0f);

            var cardImg = _cardGo.GetComponent<Image>();
            NativeUIStyles.ApplyRoundedBackground(cardImg, NativeUIStyles.PanelBgColor, largeRadius: true);

            var cardLayout = _cardGo.GetComponent<VerticalLayoutGroup>();
            cardLayout.padding = new RectOffset(0, 0, 0, 0);
            cardLayout.spacing = 0f;
            cardLayout.childControlWidth = true;
            cardLayout.childControlHeight = true;
            cardLayout.childForceExpandWidth = true;
            cardLayout.childForceExpandHeight = false;

            var cardFitter = _cardGo.GetComponent<ContentSizeFitter>();
            cardFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            cardFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Header bar (deep navy Paralives header)
            var headerGo = new GameObject("Header", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup));
            headerGo.transform.SetParent(_cardGo.transform, false);
            NativeUIStyles.ApplyRoundedBackground(headerGo.GetComponent<Image>(), NativeUIStyles.HeaderBgColor, largeRadius: false);

            var headerLayout = headerGo.GetComponent<HorizontalLayoutGroup>();
            headerLayout.padding = new RectOffset(12, 8, 8, 8);
            headerLayout.spacing = 8f;
            headerLayout.childAlignment = TextAnchor.MiddleLeft;
            headerLayout.childControlWidth = true;
            headerLayout.childControlHeight = true;
            headerLayout.childForceExpandWidth = false;
            headerLayout.childForceExpandHeight = false;

            // Optional ParaEstate icon
            var iconSprite = NativeUIStyles.GetDividerIcon();
            if (iconSprite != null)
            {
                var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                iconGo.transform.SetParent(headerGo.transform, false);
                var iconImg = iconGo.GetComponent<Image>();
                iconImg.sprite = iconSprite;
                iconImg.preserveAspect = true;
                var iconLe = iconGo.GetComponent<LayoutElement>();
                iconLe.minWidth = 20f;
                iconLe.preferredWidth = 20f;
                iconLe.minHeight = 20f;
                iconLe.preferredHeight = 20f;
            }

            // Status dot
            var dotGo = new GameObject("StatusDot", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            dotGo.transform.SetParent(headerGo.transform, false);
            _statusDotImg = dotGo.GetComponent<Image>();
            NativeUIStyles.ApplyRoundedBackground(_statusDotImg, NativeUIStyles.PositiveGreenColor, largeRadius: true);
            var dotLe = dotGo.GetComponent<LayoutElement>();
            dotLe.minWidth = 10f;
            dotLe.preferredWidth = 10f;
            dotLe.minHeight = 10f;
            dotLe.preferredHeight = 10f;

            // Title
            _titleText = NativeUIStyles.CreateText(
                headerGo.transform,
                "Title",
                $"{Plugin.PluginName} v{Plugin.PluginVersion}",
                fontSize: 15f,
                style: FontStyles.Bold,
                color: Color.white,
                wordWrap: false);
            var titleLe = _titleText.gameObject.AddComponent<LayoutElement>();
            titleLe.flexibleWidth = 1f;

            // Collapse/Expand button
            var toggleBtnGo = NativeUIStyles.CreateButton(
                headerGo.transform,
                "ToggleBtn",
                "–",
                NativeUIStyles.NeutralButtonColor,
                height: 24f,
                onClick: OnToggleCollapsed,
                width: 26f,
                fontSize: 15f);
            _toggleText = toggleBtnGo.GetComponentInChildren<TextMeshProUGUI>();

            // Body container
            _bodyGo = new GameObject("Body", typeof(RectTransform), typeof(VerticalLayoutGroup));
            _bodyGo.transform.SetParent(_cardGo.transform, false);

            var bodyLayout = _bodyGo.GetComponent<VerticalLayoutGroup>();
            bodyLayout.padding = new RectOffset(12, 12, 10, 12);
            bodyLayout.spacing = 6f;
            bodyLayout.childControlWidth = true;
            bodyLayout.childControlHeight = true;
            bodyLayout.childForceExpandWidth = true;
            bodyLayout.childForceExpandHeight = false;

            _compatText = NativeUIStyles.CreateText(
                _bodyGo.transform,
                "CompatText",
                string.Empty,
                fontSize: 13f,
                style: FontStyles.Normal,
                color: NativeUIStyles.MutedTextColor,
                wordWrap: true);

            _updateText = NativeUIStyles.CreateText(
                _bodyGo.transform,
                "UpdateText",
                string.Empty,
                fontSize: 13f,
                style: FontStyles.Normal,
                color: NativeUIStyles.SubtleTextColor,
                wordWrap: true);

            // Optional patch-failure details toggle & inset box (only shown if Safe Mode or optional failures)
            _detailsButtonGo = NativeUIStyles.CreateButton(
                _bodyGo.transform,
                "DetailsBtn",
                L("menu_status.btn_details", "Show Details"),
                NativeUIStyles.NeutralButtonColor,
                height: 26f,
                onClick: OnToggleDetails,
                width: 0f,
                fontSize: 12f);
            _detailsButtonText = _detailsButtonGo.GetComponentInChildren<TextMeshProUGUI>();
            _detailsButtonGo.SetActive(false);

            _detailsBoxGo = new GameObject("DetailsBox", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
            _detailsBoxGo.transform.SetParent(_bodyGo.transform, false);
            NativeUIStyles.ApplyRoundedBackground(_detailsBoxGo.GetComponent<Image>(), NativeUIStyles.SectionBgColor, largeRadius: false);

            var detailsLayout = _detailsBoxGo.GetComponent<VerticalLayoutGroup>();
            detailsLayout.padding = new RectOffset(8, 8, 6, 6);
            detailsLayout.spacing = 2f;
            detailsLayout.childControlWidth = true;
            detailsLayout.childControlHeight = true;
            detailsLayout.childForceExpandWidth = true;
            detailsLayout.childForceExpandHeight = false;

            _detailsText = NativeUIStyles.CreateText(
                _detailsBoxGo.transform,
                "DetailsText",
                string.Empty,
                fontSize: 11f,
                style: FontStyles.Normal,
                color: NativeUIStyles.MutedTextColor,
                wordWrap: true);
            _detailsBoxGo.SetActive(false);

            _actionButtonGo = NativeUIStyles.CreateButton(
                _bodyGo.transform,
                "ActionBtn",
                L("menu_status.btn_download", "Open Update Page"),
                NativeUIStyles.PrimaryBlueColor,
                height: 30f,
                onClick: OnActionButtonClicked,
                width: 0f,
                fontSize: 13f);
            _actionButtonText = _actionButtonGo.GetComponentInChildren<TextMeshProUGUI>();
            _actionButtonGo.SetActive(false);
        }

        private void RefreshContent()
        {
            var checker = Plugin.UpdateChecker;
            if (checker == null)
                return;

            var compat = checker.GetCompatibilityStatus();
            var updateStatus = checker.Status;

            if (_statusDotImg != null)
                _statusDotImg.color = GetStatusDotColor(compat, updateStatus);

            if (_bodyGo != null)
                _bodyGo.SetActive(!_collapsed);

            if (_toggleText != null)
                _toggleText.text = _collapsed ? "+" : "–";

            if (_collapsed)
                return;

            if (_compatText != null)
            {
                string gameVer = checker.CurrentGameVersion;
                switch (compat)
                {
                    case GameCompatibilityStatus.Compatible:
                        _compatText.color = NativeUIStyles.PositiveGreenColor;
                        _compatText.text = L("menu_status.compat_ok", "Compatible with game build") +
                                           (string.IsNullOrWhiteSpace(gameVer) ? "" : $" ({gameVer})");
                        break;

                    case GameCompatibilityStatus.UnverifiedGameVersion:
                        _compatText.color = NativeUIStyles.GoldAccentColor;
                        _compatText.text = string.Format(L("menu_status.compat_unverified", "Game v{0} (unverified build)"), gameVer);
                        break;

                    case GameCompatibilityStatus.PartialCompatibility:
                        _compatText.color = NativeUIStyles.WarningOrangeColor;
                        _compatText.text = L("menu_status.compat_partial", "Partial compatibility (optional patches skipped)");
                        break;

                    case GameCompatibilityStatus.SafeMode:
                        _compatText.color = NativeUIStyles.DangerCoralColor;
                        _compatText.text = L("menu_status.compat_safemode", "Safe Mode — incompatible with game build");
                        break;
                }
            }

            if (_updateText != null)
            {
                switch (updateStatus)
                {
                    case UpdateCheckStatus.Checking:
                        _updateText.color = NativeUIStyles.SubtleTextColor;
                        _updateText.text = L("menu_status.update_checking", "Checking for updates...");
                        break;

                    case UpdateCheckStatus.UpToDate:
                    case UpdateCheckStatus.NoReleasesYet:
                        _updateText.color = NativeUIStyles.MutedTextColor;
                        _updateText.text = L("menu_status.update_latest", "Up to date");
                        break;

                    case UpdateCheckStatus.UpdateAvailable:
                        _updateText.color = NativeUIStyles.PrimaryBlueColor;
                        string suffix = string.IsNullOrWhiteSpace(checker.LatestTargetGameVersion)
                            ? ""
                            : $" (Paralives {checker.LatestTargetGameVersion})";
                        _updateText.text = string.Format(
                            L("menu_status.update_available", "Update available: v{0}"),
                            checker.LatestVersion) + suffix;
                        break;

                    case UpdateCheckStatus.Disabled:
                        _updateText.color = NativeUIStyles.SubtleTextColor;
                        _updateText.text = L("menu_status.update_disabled", "Update check disabled");
                        break;

                    case UpdateCheckStatus.Error:
                        _updateText.color = NativeUIStyles.SubtleTextColor;
                        _updateText.text = L("menu_status.update_offline", "Update check unavailable (offline)");
                        break;
                }
            }

            if (_actionButtonGo != null)
            {
                bool showBtn = updateStatus == UpdateCheckStatus.UpdateAvailable ||
                               compat == GameCompatibilityStatus.SafeMode;
                _actionButtonGo.SetActive(showBtn);

                if (showBtn && _actionButtonText != null)
                {
                    _actionButtonText.text = updateStatus == UpdateCheckStatus.UpdateAvailable
                        ? L("menu_status.btn_download", "Open Update Page")
                        : L("menu_status.btn_releases", "Check Releases");
                }
            }

            // Patch failure details (only when Safe Mode or Optional patch failures occur)
            var report = Plugin.PatchHealth;
            bool hasPatchIssues = report != null && (report.IsSafeModeActive || report.HasOptionalFailures);
            if (_detailsButtonGo != null)
            {
                _detailsButtonGo.SetActive(hasPatchIssues);
                if (hasPatchIssues && _detailsButtonText != null)
                {
                    _detailsButtonText.text = _showDetails
                        ? L("menu_status.btn_hide_details", "Hide Details")
                        : L("menu_status.btn_details", "Show Details");
                }
            }

            if (_detailsBoxGo != null)
            {
                bool showBox = hasPatchIssues && _showDetails;
                _detailsBoxGo.SetActive(showBox);

                if (showBox && _detailsText != null && report != null)
                {
                    var list = report.IsSafeModeActive ? report.FailedCorePatches : report.FailedOptionalPatches;
                    var sb = new System.Text.StringBuilder();
                    int shown = Math.Min(list.Count, 6);
                    for (int i = 0; i < shown; i++)
                    {
                        if (i > 0) sb.Append('\n');
                        sb.Append("• ").Append(list[i]);
                    }
                    if (list.Count > shown)
                        sb.Append($"\n... (+{list.Count - shown})");
                    _detailsText.text = sb.ToString();
                }
            }
        }

        private void OnToggleCollapsed()
        {
            _collapsed = !_collapsed;
            RefreshContent();
        }

        private void OnToggleDetails()
        {
            _showDetails = !_showDetails;
            RefreshContent();
        }

        private void OnActionButtonClicked()
        {
            try
            {
                var checker = Plugin.UpdateChecker;
                if (checker != null)
                    Application.OpenURL(checker.ReleaseUrl);
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("MainMenuStatusWidget.OpenURL", ex);
            }
        }

        private static Color GetStatusDotColor(GameCompatibilityStatus compat, UpdateCheckStatus updateStatus)
        {
            if (compat == GameCompatibilityStatus.SafeMode)
                return NativeUIStyles.DangerCoralColor;
            if (compat == GameCompatibilityStatus.PartialCompatibility)
                return NativeUIStyles.WarningOrangeColor;
            if (compat == GameCompatibilityStatus.UnverifiedGameVersion)
                return NativeUIStyles.GoldAccentColor;
            if (updateStatus == UpdateCheckStatus.UpdateAvailable)
                return NativeUIStyles.PrimaryBlueColor;
            return NativeUIStyles.PositiveGreenColor;
        }

        private bool ShouldShow()
        {
            bool isSafeMode = Plugin.PatchHealth?.IsSafeModeActive == true;
            if (!isSafeMode && Plugin.Settings?.ShowMainMenuStatus?.Value != true)
                return false;

            try
            {
                if (SavedGameManager.Instance != null && SavedGameManager.Instance.CurrentSavedGame != null)
                    return false;
            }
            catch
            {
                // SavedGameManager may not be initialized yet on early startup.
            }

            try
            {
                if (_cachedMainMenu == null)
                    _cachedMainMenu = FindFirstObjectByType<UIMainMenu>();

                if (_cachedMainMenu == null ||
                    !_cachedMainMenu.isActiveAndEnabled ||
                    !_cachedMainMenu.gameObject.activeInHierarchy)
                {
                    return false;
                }

                // Hide when UIMainMenu is faded/hidden behind a sub-screen (Load Game, Settings, Mods, Credits).
                var cg = _cachedMainMenu.GetComponent<CanvasGroup>();
                if (cg != null && (cg.alpha < 0.5f || !cg.interactable))
                    return false;

                // Hide when any Main Menu sub-screen (Load Game, Settings/Options, Credits, Mods, Mod Editor) is open.
                if (IsSubScreenOpen<UILoadGame>() ||
                    IsSubScreenOpen<UIOptions>() ||
                    IsSubScreenOpen<UICredits>() ||
                    IsSubScreenOpen<UIMods>() ||
                    IsSubScreenOpen<UIModEditor>())
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }

            return true;
        }

        private static bool IsSubScreenOpen<T>() where T : MonoBehaviour
        {
            var panel = FindFirstObjectByType<T>();
            if (panel == null || !panel.isActiveAndEnabled || !panel.gameObject.activeInHierarchy)
                return false;

            if (panel is UIContainer container)
                return container.IsVisible;

            var cg = panel.GetComponent<CanvasGroup>();
            if (cg != null && (cg.alpha < 0.1f || !cg.blocksRaycasts))
                return false;

            return true;
        }

        private static string L(string key, string fallback)
        {
            if (Plugin.Localization == null)
                return fallback;

            string value = Plugin.Localization.Get(key);
            return string.IsNullOrEmpty(value) || value == key ? fallback : value;
        }
    }
}
