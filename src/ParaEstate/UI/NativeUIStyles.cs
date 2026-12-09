using System;
using System.IO;
using ParaEstate.Models;
using ParaEstate.Services;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ParaEstate.UI
{
    /// <summary>
    /// Shared uGUI styling, native Paralives asset harvesting (fonts, rounded 9-slice sprites, bed/bath icons),
    /// scrollable list builders, input fields, and confirmation dialogs for all user-facing panels.
    /// </summary>
    public static class NativeUIStyles
    {
        // Exact Paralives native UI palette sampled from in-game windows (UILotInfo, UIOccupations, UIInventory, UICharacterProfile)
        public static readonly Color PanelBgColor = new(0.259f, 0.384f, 0.494f, 0.98f);       // #42627E main window slate-blue
        public static readonly Color HeaderBgColor = new(0.141f, 0.239f, 0.322f, 1.00f);      // #243D52 deep navy header
        public static readonly Color SectionBgColor = new(0.200f, 0.314f, 0.412f, 0.98f);     // #335069 inset section box
        public static readonly Color RowBgColor = new(0.294f, 0.427f, 0.541f, 0.98f);         // #4B6D8A list item card
        public static readonly Color RowSelectedColor = new(0.200f, 0.580f, 0.855f, 1.00f);   // #3394DA active highlight
        public static readonly Color RowLockedColor = new(0.180f, 0.270f, 0.350f, 0.88f);     // #2E4559 locked / read-only
        public static readonly Color InputBgColor = new(0.141f, 0.235f, 0.318f, 1.00f);       // #243C51 input / dropdown fill
        public static readonly Color ScrollTrackColor = new(0.141f, 0.239f, 0.322f, 0.45f);   // subtle navy track
        public static readonly Color ScrollHandleColor = new(0.960f, 0.980f, 1.000f, 0.95f);  // crisp white Paralives scrollbar

        public static readonly Color BuyTealColor = new(0.255f, 0.700f, 0.450f, 1.00f);       // #41B373 Paralives money green
        public static readonly Color PrimaryBlueColor = new(0.200f, 0.651f, 0.949f, 1.00f);   // #33A6F2 Paralives bright sky-blue
        public static readonly Color RentAmberColor = new(0.865f, 0.590f, 0.205f, 1.00f);     // #DD9634 warm amber
        public static readonly Color DangerCoralColor = new(0.788f, 0.314f, 0.361f, 1.00f);   // #C9505C Paralives coral-red pill
        public static readonly Color NeutralButtonColor = new(0.173f, 0.275f, 0.361f, 1.00f); // #2C465C native dark slate button

        public static readonly Color MutedTextColor = new(0.820f, 0.890f, 0.950f, 1.00f);
        public static readonly Color SubtleTextColor = new(0.650f, 0.750f, 0.840f, 1.00f);
        public static readonly Color GoldAccentColor = new(0.990f, 0.840f, 0.410f, 1.00f);
        public static readonly Color PositiveGreenColor = new(0.420f, 0.900f, 0.580f, 1.00f);
        public static readonly Color WarningOrangeColor = new(0.980f, 0.690f, 0.320f, 1.00f);

        public static readonly Color[] UnitAccentPalette =
        {
            new(0.240f, 0.840f, 0.520f, 1.00f), // Emerald Green
            new(0.230f, 0.690f, 0.980f, 1.00f), // Sky Blue
            new(0.960f, 0.670f, 0.220f, 1.00f), // Warm Amber
            new(0.760f, 0.480f, 0.960f, 1.00f), // Soft Violet
            new(0.940f, 0.420f, 0.480f, 1.00f), // Coral Rose
            new(0.320f, 0.880f, 0.840f, 1.00f), // Turquoise
            new(0.920f, 0.860f, 0.280f, 1.00f), // Sunny Gold
            new(0.620f, 0.860f, 0.320f, 1.00f), // Lime Mint
        };

        /// <summary>
        /// Returns a consistent visual accent color for a PropertyUnit shared across
        /// Build Mode 3D floor outlines, the Build Property Divider list, and UILotInfo cards.
        /// </summary>
        public static Color GetUnitAccentColor(LotMultiPropertyData lotData, PropertyUnit unit)
        {
            if (unit.IsTownOperated())
                return new Color(0.55f, 0.62f, 0.70f, 0.90f);

            if (unit.Category == UnitCategory.Common)
                return new Color(0.68f, 0.78f, 0.45f, 0.95f);

            int idx = lotData.Units.FindIndex(u => u.UnitId == unit.UnitId);
            if (idx < 0)
                idx = 0;

            return UnitAccentPalette[idx % UnitAccentPalette.Length];
        }

        /// <summary>
        /// Generates a category-appropriate sequential default name (e.g. "Abitazione 1", "Locale 1", "Ufficio 1", "Area Comune 1")
        /// finding the first unused index on the lot for that category.
        /// </summary>
        public static string GetDefaultUnitName(LotMultiPropertyData? lotData, UnitCategory category, bool isOffice = false)
        {
            string key = category switch
            {
                UnitCategory.Common => "editor.default_name_common",
                UnitCategory.Commercial => isOffice ? "editor.default_name_office" : "editor.default_name_commercial",
                _ => "editor.default_name_residential"
            };

            int idx = 1;
            if (lotData?.Units != null)
            {
                while (lotData.Units.Exists(u => string.Equals(u.DisplayName, Loc.T(key, idx), StringComparison.OrdinalIgnoreCase)))
                {
                    idx++;
                }
            }

            return Loc.T(key, idx);
        }

        /// <summary>
        /// Returns true if the given draft name is empty or matches any auto-generated default unit name pattern.
        /// </summary>
        public static bool IsAutoDefaultUnitName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return true;

            string trimmed = name.Trim();
            string[] keys =
            {
                "editor.default_unit_name",
                "editor.default_name_residential",
                "editor.default_name_commercial",
                "editor.default_name_office",
                "editor.default_name_common"
            };

            foreach (string key in keys)
            {
                string prefix = Loc.T(key, string.Empty).Trim();
                if (!string.IsNullOrEmpty(prefix) &&
                    trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    string suffix = trimmed.Substring(prefix.Length).Trim();
                    if (int.TryParse(suffix, out _))
                        return true;
                }
            }

            return false;
        }

        private static TMP_FontAsset? _cachedFont;
        private static Sprite? _roundedPanelSprite;
        private static Sprite? _roundedPillSprite;
        private static Sprite? _circleSprite;
        private static Sprite? _cachedBedIcon;
        private static Sprite? _cachedBathIcon;
        private static Sprite? _cachedDividerIcon;
        private static bool _customDividerIconTried;

        private static GameObject? _confirmCanvasGo;

        public static bool IsAnyNativeInputFocused()
        {
            var current = EventSystem.current?.currentSelectedGameObject;
            if (current == null)
                return false;

            var input = current.GetComponent<TMP_InputField>() ?? current.GetComponentInParent<TMP_InputField>();
            return input != null && input.isFocused;
        }

        public static void HarvestFromLotInfo(UILotInfo? lotInfo)
        {
            if (lotInfo == null)
                return;

            if (_cachedFont == null && lotInfo.LotTypeLabel != null && lotInfo.LotTypeLabel.font != null)
            {
                _cachedFont = lotInfo.LotTypeLabel.font;
            }

            if (_cachedBedIcon == null && lotInfo.BedroomsLabel != null)
            {
                _cachedBedIcon = FindSiblingIconSprite(lotInfo.BedroomsLabel.transform);
            }

            if (_cachedBathIcon == null && lotInfo.BathroomsLabel != null)
            {
                _cachedBathIcon = FindSiblingIconSprite(lotInfo.BathroomsLabel.transform);
            }
        }

        public static void HarvestFromGameBar(UIGameBar? gameBar)
        {
            if (gameBar == null)
                return;

            if (_cachedFont == null && gameBar.LabelMoney != null && gameBar.LabelMoney.font != null)
            {
                _cachedFont = gameBar.LabelMoney.font;
            }

            if (_cachedDividerIcon == null)
            {
                if (gameBar.SpriteWallViewOutline != null)
                    _cachedDividerIcon = gameBar.SpriteWallViewOutline;
                else if (gameBar.SpriteWallViewFull != null)
                    _cachedDividerIcon = gameBar.SpriteWallViewFull;
            }
        }

        public static TMP_FontAsset? GetFont()
        {
            if (_cachedFont != null)
                return _cachedFont;

            try
            {
                var lotInfo = global::UI.Instance != null ? global::UI.GetOrNull<UILotInfo>(0, false) : null;
                HarvestFromLotInfo(lotInfo);

                if (_cachedFont == null)
                {
                    var gameBar = global::UI.Instance != null ? global::UI.GetOrNull<UIGameBar>(0, false) : null;
                    HarvestFromGameBar(gameBar);
                }

                if (_cachedFont == null)
                {
                    var anyTmp = UnityEngine.Object.FindFirstObjectByType<TextMeshProUGUI>();
                    if (anyTmp != null && anyTmp.font != null)
                        _cachedFont = anyTmp.font;
                }
            }
            catch (Exception ex)
            {
                // Ignore if UI singleton is not ready yet.
                Plugin.LogVerbose("NativeUIStyles", ex);
            }

            return _cachedFont;
        }

        public static Sprite? GetBedIcon() => _cachedBedIcon;
        public static Sprite? GetBathIcon() => _cachedBathIcon;

        public static Sprite? GetDividerIcon()
        {
            if (!_customDividerIconTried)
            {
                _customDividerIconTried = true;
                var custom = TryLoadPluginAssetSprite("ParaEstate_icon.png");
                if (custom != null)
                {
                    _cachedDividerIcon = custom;
                    return _cachedDividerIcon;
                }
            }

            return _cachedDividerIcon;
        }

        public static bool HasCustomDividerIcon() => _customDividerIconTried && _cachedDividerIcon != null && _cachedDividerIcon.name == "ParaEstate_icon.png";

        private static Sprite? TryLoadPluginAssetSprite(string fileName)
        {
            try
            {
                string? pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
                if (string.IsNullOrEmpty(pluginDir))
                    return null;

                string fullPath = Path.Combine(pluginDir, "Assets", fileName);
                if (!File.Exists(fullPath))
                    return null;

                byte[] bytes = File.ReadAllBytes(fullPath);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };

                if (!ImageConversion.LoadImage(tex, bytes))
                {
                    UnityEngine.Object.Destroy(tex);
                    return null;
                }

                var sprite = Sprite.Create(
                    tex,
                    new Rect(0f, 0f, tex.width, tex.height),
                    new Vector2(0.5f, 0.5f),
                    100f);
                sprite.name = fileName;
                Plugin.Log.LogInfo($"[NativeUI] Loaded custom icon '{fileName}' ({tex.width}x{tex.height}).");
                return sprite;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[NativeUI] Failed to load custom icon '{fileName}': {ex.Message}");
                return null;
            }
        }

        public static void ApplyRoundedBackground(Image img, Color color, bool largeRadius = false)
        {
            img.color = color;
            var sprite = largeRadius ? GetRoundedPanelSprite() : GetRoundedPillSprite();
            if (sprite != null)
            {
                img.sprite = sprite;
                img.type = Image.Type.Sliced;
                img.pixelsPerUnitMultiplier = 1f;
            }
        }

        /// <summary>
        /// Creates Paralives' signature floating circular dark-navy "X" close button straddling the top-right corner
        /// of a window card (matching UILotInfo, UIOccupations, UIInventory, UICharacterProfile).
        /// </summary>
        public static GameObject CreateFloatingCornerCloseButton(Transform cardTransform, UnityAction onClick)
        {
            var go = new GameObject("BtnCornerClose", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(cardTransform, false);
            go.transform.SetAsLastSibling();

            var le = go.GetComponent<LayoutElement>();
            le.ignoreLayout = true;

            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(1f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(-4f, -4f);
            rt.sizeDelta = new Vector2(32f, 32f);

            var img = go.GetComponent<Image>();
            img.color = HeaderBgColor;
            img.sprite = GetCircleSprite();
            img.type = Image.Type.Simple;

            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            var colors = btn.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.22f, 1.22f, 1.22f, 1f);
            colors.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            btn.colors = colors;
            btn.onClick.AddListener(onClick);

            var txt = CreateText(go.transform, "X", "X", 14f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center, wordWrap: false);
            StretchFull(txt.GetComponent<RectTransform>());
            return go;
        }

        public static GameObject CreateCloseButton(Transform parent, UnityAction onClick)
        {
            var go = new GameObject("BtnClose", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            var img = go.GetComponent<Image>();
            img.color = new Color(0.11f, 0.19f, 0.26f, 0.95f);
            img.sprite = GetCircleSprite();
            img.type = Image.Type.Simple;

            var le = go.GetComponent<LayoutElement>();
            le.minWidth = 28f;
            le.preferredWidth = 28f;
            le.minHeight = 28f;
            le.preferredHeight = 28f;

            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            var colors = btn.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.2f, 1.2f, 1.2f, 1f);
            colors.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            btn.colors = colors;
            btn.onClick.AddListener(onClick);

            var txt = CreateText(go.transform, "X", "X", 13f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center, wordWrap: false);
            StretchFull(txt.GetComponent<RectTransform>());
            return go;
        }

        private static Sprite GetRoundedPanelSprite()
        {
            if (_roundedPanelSprite != null)
                return _roundedPanelSprite;

            _roundedPanelSprite = CreateProceduralRoundedSprite(64, 12, 16);
            return _roundedPanelSprite;
        }

        private static Sprite GetRoundedPillSprite()
        {
            if (_roundedPillSprite != null)
                return _roundedPillSprite;

            _roundedPillSprite = CreateProceduralRoundedSprite(48, 7, 12);
            return _roundedPillSprite;
        }

        private static Sprite GetCircleSprite()
        {
            if (_circleSprite != null)
                return _circleSprite;

            _circleSprite = CreateProceduralRoundedSprite(48, 23, 0);
            return _circleSprite;
        }

        /// <summary>
        /// Generates a pure-white anti-aliased rounded rectangle 9-slice sprite so Image.color tints
        /// cleanly to exact Paralives colors with zero dark shadow artifacts.
        /// </summary>
        private static Sprite CreateProceduralRoundedSprite(int size, int radius, int border)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            float r = radius;
            float maxCoord = size - 1f;
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = 0f;
                    float dy = 0f;

                    if (x < r)
                        dx = r - x;
                    else if (x > maxCoord - r)
                        dx = x - (maxCoord - r);

                    if (y < r)
                        dy = r - y;
                    else if (y > maxCoord - r)
                        dy = y - (maxCoord - r);

                    float alpha = 1f;
                    if (dx > 0f && dy > 0f)
                    {
                        float dist = Mathf.Sqrt(dx * dx + dy * dy);
                        alpha = Mathf.Clamp01(r + 0.5f - dist);
                    }

                    byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, a);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);

            return Sprite.Create(
                tex,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(border, border, border, border));
        }

        public static GameObject CreateBox(Transform parent, string name, Color color, float minHeight = 0f, float preferredWidth = 0f)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            var img = go.GetComponent<Image>();
            ApplyRoundedBackground(img, color);

            var le = go.GetComponent<LayoutElement>();
            if (minHeight > 0f)
            {
                le.minHeight = minHeight;
                le.preferredHeight = minHeight;
            }
            if (preferredWidth > 0f)
            {
                le.minWidth = preferredWidth;
                le.preferredWidth = preferredWidth;
            }

            return go;
        }

        public static TextMeshProUGUI CreateText(
            Transform parent,
            string name,
            string text,
            float fontSize,
            FontStyles style,
            Color color,
            TextAlignmentOptions alignment = TextAlignmentOptions.Left,
            bool wordWrap = true)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);

            var tmp = go.GetComponent<TextMeshProUGUI>();
            var font = GetFont();
            if (font != null)
                tmp.font = font;

            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = alignment;
            tmp.textWrappingMode = wordWrap ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
            tmp.overflowMode = wordWrap ? TextOverflowModes.Overflow : TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;

            return tmp;
        }

        public static GameObject CreateButton(
            Transform parent,
            string name,
            string label,
            Color bgColor,
            float height,
            UnityAction onClick,
            float width = 0f,
            float fontSize = 13f,
            bool interactable = true)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            var img = go.GetComponent<Image>();
            ApplyRoundedBackground(img, interactable ? bgColor : new Color(bgColor.r * 0.55f, bgColor.g * 0.55f, bgColor.b * 0.55f, 0.65f));

            var le = go.GetComponent<LayoutElement>();
            if (height > 0f)
            {
                le.minHeight = height;
                le.preferredHeight = height;
            }
            if (width > 0f)
            {
                le.minWidth = width;
                le.preferredWidth = width;
            }

            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.interactable = interactable;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };

            var colors = btn.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.12f, 1.12f, 1.12f, 1f);
            colors.pressedColor = new Color(0.84f, 0.84f, 0.84f, 1f);
            colors.selectedColor = Color.white;
            colors.disabledColor = new Color(0.75f, 0.75f, 0.75f, 0.65f);
            colors.fadeDuration = 0.08f;
            btn.colors = colors;

            if (interactable)
            {
                btn.onClick.AddListener(() =>
                {
                    if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject == go)
                        EventSystem.current.SetSelectedGameObject(null);
                    onClick();
                });
            }

            var txt = CreateText(
                go.transform,
                "Label",
                label,
                fontSize,
                FontStyles.Bold,
                interactable ? Color.white : MutedTextColor,
                TextAlignmentOptions.Center,
                wordWrap: true);

            var txtRt = txt.GetComponent<RectTransform>();
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = new Vector2(8f, 2f);
            txtRt.offsetMax = new Vector2(-8f, -2f);

            return go;
        }

        /// <summary>
        /// Strips ALL native click/window/message/tooltip actions from a cloned Paralives HUD button
        /// (preserving only visuals, layout, hover animations, and optional ButtonAudio), then binds
        /// exclusively the provided onClick callback.
        /// </summary>
        public static void StripClonedButtonActionsAndBind(GameObject clone, Action onClick)
        {
            if (clone == null)
                return;

            // 1. Destroy native ButtonAction components (ButtonOpenUIWindow, ButtonCreateMessageEntity, etc.),
            //    keeping only ButtonAudio for native click/hover sound.
            var actions = clone.GetComponentsInChildren<ButtonAction>(true);
            for (int i = 0; i < actions.Length; i++)
            {
                if (actions[i] != null && actions[i] is not ButtonAudio)
                    UnityEngine.Object.Destroy(actions[i]);
            }

            // 2. Remove native tooltips and EventTriggers so cloned buttons never show the original tooltip or trigger extras.
            var tooltips = clone.GetComponentsInChildren<TooltipOpenerBase>(true);
            for (int i = 0; i < tooltips.Length; i++)
            {
                if (tooltips[i] != null)
                    UnityEngine.Object.Destroy(tooltips[i]);
            }

            var triggers = clone.GetComponentsInChildren<UnityEngine.EventSystems.EventTrigger>(true);
            for (int i = 0; i < triggers.Length; i++)
            {
                if (triggers[i] != null)
                    UnityEngine.Object.Destroy(triggers[i]);
            }

            // 3. Clear ALL ParaButton events and keyboard FocusShortcuts on the clone and its children.
            var paraButtons = clone.GetComponentsInChildren<ParaButton>(true);
            for (int i = 0; i < paraButtons.Length; i++)
            {
                var pb = paraButtons[i];
                if (pb == null)
                    continue;
                pb.ButtonClick = new UnityEvent();
                pb.ButtonFocused = new UnityEvent();
                pb.FocusShortcut = default;
            }

            // 4. Clear ALL UnityEngine.UI.Button onClick listeners on the clone and its children.
            var uiButtons = clone.GetComponentsInChildren<Button>(true);
            for (int i = 0; i < uiButtons.Length; i++)
            {
                var ub = uiButtons[i];
                if (ub == null)
                    continue;
                ub.onClick = new Button.ButtonClickedEvent();
                ub.navigation = new Navigation { mode = Navigation.Mode.None };
            }

            // 5. Bind ONLY our callback to the primary ParaButton (or fallback Unity Button).
            Action safeClick = () =>
            {
                if (UnityEngine.EventSystems.EventSystem.current != null)
                    UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
                onClick();
            };

            if (paraButtons.Length > 0 && paraButtons[0] != null)
            {
                paraButtons[0].ButtonClick.AddListener(() => safeClick());
            }
            else if (uiButtons.Length > 0 && uiButtons[0] != null)
            {
                uiButtons[0].onClick.AddListener(() => safeClick());
            }
        }

        public static TMP_InputField CreateInputField(
            Transform parent,
            string name,
            string initialValue,
            string placeholderText,
            float width,
            float height = 30f,
            TMP_InputField.ContentType contentType = TMP_InputField.ContentType.Standard,
            UnityAction<string>? onEndEdit = null)
        {
            // Keep root inactive until textViewport, textComponent, and placeholder are wired up
            // so TMP_InputField.OnEnable() initializes caret & keyboard input properly on SetActive(true).
            var rootGo = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(LayoutElement));
            rootGo.SetActive(false);
            rootGo.transform.SetParent(parent, false);

            var bg = rootGo.GetComponent<Image>();
            ApplyRoundedBackground(bg, InputBgColor);
            bg.raycastTarget = true;

            var le = rootGo.GetComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            if (width > 0f)
            {
                le.minWidth = width;
                le.preferredWidth = width;
            }
            else
            {
                le.flexibleWidth = 1f;
            }

            var textAreaGo = new GameObject("TextArea", typeof(RectTransform), typeof(RectMask2D));
            textAreaGo.transform.SetParent(rootGo.transform, false);
            var areaRt = textAreaGo.GetComponent<RectTransform>();
            areaRt.anchorMin = Vector2.zero;
            areaRt.anchorMax = Vector2.one;
            areaRt.offsetMin = new Vector2(8f, 3f);
            areaRt.offsetMax = new Vector2(-8f, -3f);

            var placeholder = CreateText(textAreaGo.transform, "Placeholder", placeholderText, 12.5f, FontStyles.Italic, SubtleTextColor, TextAlignmentOptions.Left, wordWrap: false);
            StretchFull(placeholder.GetComponent<RectTransform>());

            var textComp = CreateText(textAreaGo.transform, "Text", string.Empty, 13f, FontStyles.Normal, Color.white, TextAlignmentOptions.Left, wordWrap: false);
            StretchFull(textComp.GetComponent<RectTransform>());

            var input = rootGo.AddComponent<TMP_InputField>();
            input.targetGraphic = bg;
            input.navigation = new Navigation { mode = Navigation.Mode.None };
            input.textViewport = areaRt;
            input.textComponent = textComp;
            input.placeholder = placeholder;
            var font = GetFont();
            if (font != null)
                input.fontAsset = font;
            input.pointSize = 13f;
            input.contentType = contentType;
            input.lineType = TMP_InputField.LineType.SingleLine;
            input.selectionColor = new Color(0.25f, 0.58f, 0.86f, 0.45f);
            input.caretColor = Color.white;
            input.customCaretColor = true;
            input.restoreOriginalTextOnEscape = false;

            rootGo.SetActive(true);
            input.SetTextWithoutNotify(initialValue ?? string.Empty);

            if (onEndEdit != null)
                input.onEndEdit.AddListener(onEndEdit);

            return input;
        }

        /// <summary>
        /// Creates a responsive vertical ScrollRect with RectMask2D, auto-hiding vertical scrollbar,
        /// and smooth mouse-wheel scrolling for lists with many units or rooms.
        /// </summary>
        public static ScrollRect CreateVerticalScrollView(
            Transform parent,
            string name,
            float minHeight,
            float preferredHeight,
            float flexibleHeight,
            float spacing,
            out RectTransform contentRt)
        {
            var scrollGo = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(ScrollRect), typeof(LayoutElement));
            scrollGo.transform.SetParent(parent, false);

            var bgImg = scrollGo.GetComponent<Image>();
            ApplyRoundedBackground(bgImg, new Color(0.155f, 0.250f, 0.335f, 0.72f));

            var le = scrollGo.GetComponent<LayoutElement>();
            if (minHeight > 0f)
                le.minHeight = minHeight;
            if (preferredHeight > 0f)
                le.preferredHeight = preferredHeight;
            if (flexibleHeight > 0f)
                le.flexibleHeight = flexibleHeight;

            // Viewport
            var viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(RectMask2D));
            viewportGo.transform.SetParent(scrollGo.transform, false);
            var vpImg = viewportGo.GetComponent<Image>();
            vpImg.color = new Color(0f, 0f, 0f, 0.005f); // Near-zero alpha but raycastable so wheel scrolling works everywhere
            vpImg.raycastTarget = true;

            var vpRt = viewportGo.GetComponent<RectTransform>();
            vpRt.anchorMin = Vector2.zero;
            vpRt.anchorMax = Vector2.one;
            vpRt.pivot = new Vector2(0f, 1f);
            vpRt.offsetMin = new Vector2(4f, 4f);
            vpRt.offsetMax = new Vector2(-14f, -4f);

            // Content
            var contentGo = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            contentGo.transform.SetParent(viewportGo.transform, false);
            contentRt = contentGo.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0f, 1f);
            contentRt.anchorMax = new Vector2(1f, 1f);
            contentRt.pivot = new Vector2(0.5f, 1f);
            contentRt.anchoredPosition = Vector2.zero;
            contentRt.sizeDelta = Vector2.zero;

            var vLayout = contentGo.GetComponent<VerticalLayoutGroup>();
            vLayout.padding = new RectOffset(4, 4, 4, 4);
            vLayout.spacing = spacing;
            vLayout.childControlWidth = true;
            vLayout.childControlHeight = true;
            vLayout.childForceExpandWidth = true;
            vLayout.childForceExpandHeight = false;

            var fitter = contentGo.GetComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Vertical Scrollbar
            var scrollbarGo = new GameObject("ScrollbarVertical", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Scrollbar));
            scrollbarGo.transform.SetParent(scrollGo.transform, false);
            var sbTrackImg = scrollbarGo.GetComponent<Image>();
            ApplyRoundedBackground(sbTrackImg, ScrollTrackColor);

            var sbRt = scrollbarGo.GetComponent<RectTransform>();
            sbRt.anchorMin = new Vector2(1f, 0f);
            sbRt.anchorMax = new Vector2(1f, 1f);
            sbRt.pivot = new Vector2(1f, 1f);
            sbRt.offsetMin = new Vector2(-10f, 4f);
            sbRt.offsetMax = new Vector2(-3f, -4f);

            var slidingAreaGo = new GameObject("SlidingArea", typeof(RectTransform));
            slidingAreaGo.transform.SetParent(scrollbarGo.transform, false);
            var slideRt = slidingAreaGo.GetComponent<RectTransform>();
            StretchFull(slideRt);

            var handleGo = new GameObject("Handle", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            handleGo.transform.SetParent(slidingAreaGo.transform, false);
            var handleImg = handleGo.GetComponent<Image>();
            ApplyRoundedBackground(handleImg, ScrollHandleColor);
            var handleRt = handleGo.GetComponent<RectTransform>();
            StretchFull(handleRt);

            var scrollbar = scrollbarGo.GetComponent<Scrollbar>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.targetGraphic = handleImg;
            scrollbar.handleRect = handleRt;

            var scrollRect = scrollGo.GetComponent<ScrollRect>();
            scrollRect.viewport = vpRt;
            scrollRect.content = contentRt;
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.scrollSensitivity = 32f;
            scrollRect.verticalScrollbar = scrollbar;
            scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
            scrollRect.verticalScrollbarSpacing = 4f;

            return scrollRect;
        }

        /// <summary>
        /// Appends a compact native icon + counter badge (e.g. Bed icon + "2", Bath icon + "1").
        /// Falls back to clean text label if sprite has not been harvested yet.
        /// </summary>
        public static void CreateMetricBadge(
            Transform parent,
            Sprite? iconSprite,
            string fallbackPrefix,
            string valueText,
            Color tintColor)
        {
            var badgeGo = new GameObject("MetricBadge", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            badgeGo.transform.SetParent(parent, false);

            var hl = badgeGo.GetComponent<HorizontalLayoutGroup>();
            hl.spacing = 3f;
            hl.childAlignment = TextAnchor.MiddleLeft;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = false;
            hl.childForceExpandHeight = false;

            if (iconSprite != null)
            {
                var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(LayoutElement));
                iconGo.transform.SetParent(badgeGo.transform, false);
                var img = iconGo.GetComponent<Image>();
                img.sprite = iconSprite;
                img.preserveAspect = true;
                img.color = tintColor;
                img.raycastTarget = false;

                var le = iconGo.GetComponent<LayoutElement>();
                le.minWidth = 14f;
                le.preferredWidth = 14f;
                le.minHeight = 14f;
                le.preferredHeight = 14f;

                CreateText(badgeGo.transform, "Val", valueText, 11.5f, FontStyles.Bold, tintColor, TextAlignmentOptions.Left, wordWrap: false);
            }
            else
            {
                CreateText(badgeGo.transform, "Val", $"{fallbackPrefix} {valueText}", 11.5f, FontStyles.Normal, tintColor, TextAlignmentOptions.Left, wordWrap: false);
            }
        }

        /// <summary>
        /// Displays a clean native-styled modal confirmation dialog on top of all UI panels
        /// without disturbing UIManager's active window group (so UILotInfo stays open behind it).
        /// </summary>
        public static void ShowConfirmation(
            string title,
            string message,
            string confirmLabel,
            Color confirmColor,
            Action onConfirm,
            string? secondaryLabel = null,
            Color? secondaryColor = null,
            Action? onSecondary = null)
        {
            CloseConfirmation();

            _confirmCanvasGo = new GameObject("ParaEstate_ConfirmModal", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            UnityEngine.Object.DontDestroyOnLoad(_confirmCanvasGo);

            var canvas = _confirmCanvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 29500;

            var scaler = _confirmCanvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            // Dimmed backdrop
            var backdropGo = new GameObject("Backdrop", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
            backdropGo.transform.SetParent(_confirmCanvasGo.transform, false);
            StretchFull(backdropGo.GetComponent<RectTransform>());
            backdropGo.GetComponent<Image>().color = new Color(0.03f, 0.06f, 0.10f, 0.62f);
            backdropGo.GetComponent<Button>().onClick.AddListener(CloseConfirmation);

            // Dialog card
            var cardGo = new GameObject("DialogCard", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            cardGo.transform.SetParent(_confirmCanvasGo.transform, false);
            ApplyRoundedBackground(cardGo.GetComponent<Image>(), PanelBgColor, largeRadius: true);

            var cardRt = cardGo.GetComponent<RectTransform>();
            cardRt.anchorMin = new Vector2(0.5f, 0.5f);
            cardRt.anchorMax = new Vector2(0.5f, 0.5f);
            cardRt.pivot = new Vector2(0.5f, 0.5f);
            cardRt.sizeDelta = new Vector2(460f, 0f);

            var vl = cardGo.GetComponent<VerticalLayoutGroup>();
            vl.padding = new RectOffset(20, 20, 18, 18);
            vl.spacing = 12f;
            vl.childControlWidth = true;
            vl.childControlHeight = true;
            vl.childForceExpandWidth = true;
            vl.childForceExpandHeight = false;

            var fitter = cardGo.GetComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            CreateText(cardGo.transform, "Title", title, 18f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
            CreateText(cardGo.transform, "Message", message, 13.5f, FontStyles.Normal, MutedTextColor, TextAlignmentOptions.Center);

            var btnRow = new GameObject("Buttons", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            btnRow.transform.SetParent(cardGo.transform, false);
            var hl = btnRow.GetComponent<HorizontalLayoutGroup>();
            hl.spacing = 10f;
            hl.childAlignment = TextAnchor.MiddleCenter;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = true;
            hl.childForceExpandHeight = false;

            CreateButton(btnRow.transform, "BtnCancel", Loc.T("ui.btn_cancel"), NeutralButtonColor, 36f, CloseConfirmation);

            if (!string.IsNullOrEmpty(secondaryLabel) && onSecondary != null)
            {
                CreateButton(btnRow.transform, "BtnSecondary", secondaryLabel!, secondaryColor ?? RentAmberColor, 36f, () =>
                {
                    CloseConfirmation();
                    onSecondary();
                });
            }

            CreateButton(btnRow.transform, "BtnConfirm", confirmLabel, confirmColor, 36f, () =>
            {
                CloseConfirmation();
                onConfirm();
            });

            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(cardRt);
        }

        public static void CloseConfirmation()
        {
            if (_confirmCanvasGo != null)
            {
                _confirmCanvasGo.SetActive(false);
                UnityEngine.Object.Destroy(_confirmCanvasGo);
                _confirmCanvasGo = null;
            }
        }

        /// <summary>
        /// Transitions the player into Build Mode (if not already in Build Mode) and optionally opens
        /// the Build Mode Property Divider focused on the specified lot.
        /// </summary>
        public static void EnterBuildModeAndOpenDivider(ulong lotGuid)
        {
            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            BuildPropertyDividerUI.Instance?.QueueOpenOnBuildMode(canonical);

            var player = BuildPermissionService.ResolvePlayer(0);
            if (player != null && !IsInAnyBuildState(player.State))
            {
                try
                {
                    var lotInfo = global::UI.Instance != null ? global::UI.GetOrNull<UILotInfo>(0, false) : null;
                    if (lotInfo != null && lotInfo.IsVisible)
                        lotInfo.Hide();

                    var townMap = global::UI.Instance != null ? global::UI.GetOrNull<UITownMap>(0, false) : null;
                    if (townMap != null && townMap.IsVisible)
                        townMap.Hide();

                    MoveCameraNearLotIfNeeded(canonical);

                    new SetPlayerBuildModeEvent().UpdateMessage(new MessageSetPlayerBuildMode
                    {
                        PlayerIndex = 0,
                        CharacterGUID = 0
                    });
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"[NativeUI] Failed to dispatch SetPlayerBuildModeEvent: {ex.Message}");
                }
            }
            else
            {
                BuildPropertyDividerUI.Instance?.OpenForLot(canonical);
            }
        }

        public static bool IsInAnyBuildState(GameStates state)
        {
            return state == GameStates.BuildMode ||
                   state == GameStates.PlaceSegment ||
                   state == GameStates.Painting ||
                   state == GameStates.Bulldozer ||
                   state == GameStates.Pipette ||
                   state == GameStates.Terrain ||
                   state == GameStates.Molding ||
                   state == GameStates.ReplaceWallWithFence;
        }

        public static string FormatUnitCategoryBadge(PropertyUnit unit)
        {
            if (unit.Category == UnitCategory.Common)
            {
                return Loc.T(unit.CommonAccess == CommonAccessScope.Public
                    ? "category.common_public"
                    : "category.common_residents");
            }

            if (unit.Category == UnitCategory.Commercial)
            {
                string typeName = Plugin.MixedUse.GetCommercialTypeLabel(unit);
                if (unit.IsOfficeOrCompany)
                    return Loc.T("category.commercial_office");
                return typeName;
            }

            return Loc.T("category.residential");
        }

        public static void StretchFull(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        public static void ClearChildren(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                var child = parent.GetChild(i).gameObject;
                child.SetActive(false);
                UnityEngine.Object.Destroy(child);
            }
        }

        private static Sprite? FindSiblingIconSprite(Transform labelTransform)
        {
            var parent = labelTransform.parent;
            if (parent == null)
                return null;

            var images = parent.GetComponentsInChildren<Image>(true);
            for (int i = 0; i < images.Length; i++)
            {
                var img = images[i];
                if (img != null && img.sprite != null && img.transform != labelTransform)
                {
                    // Prefer small icon-sized images rather than wide background panels.
                    if (img.transform is RectTransform rt && rt.rect.width > 80f)
                        continue;
                    return img.sprite;
                }
            }

            return null;
        }

        public static bool FocusCameraOnLot(ulong lotGuid)
        {
            if (lotGuid == 0 || LotManager.Instance == null)
                return false;

            try
            {
                ulong liveGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(lotGuid);
                ulong targetGuid = liveGuid != 0 ? liveGuid : lotGuid;

                Vector3 lotPos = Vector3.zero;
                if (ZoneManager.Instance != null)
                {
                    var perim = ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(targetGuid)
                        ?? ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(lotGuid);
                    if (perim != null)
                        lotPos = perim.AveragePosition;
                }

                if (lotPos == Vector3.zero)
                {
                    lotPos = LotManager.Instance.GetLotPosition(targetGuid);
                }

                var player = BuildPermissionService.ResolvePlayer(0);
                if (player != null)
                {
                    player.CameraLookingAtLotGUID = targetGuid;
                }

                var freeCam = PlayerManager.Instance?.HybridPlayer1?.HybridCamera?.FreeCamera;
                if (freeCam != null && lotPos != Vector3.zero)
                {
                    freeCam.ZoomTo(lotPos, 0.35f);
                    return true;
                }

                return lotPos != Vector3.zero;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("NativeUIStyles", ex);
                return false;
            }
        }

        private static void MoveCameraNearLotIfNeeded(ulong lotGuid)
        {
            FocusCameraOnLot(lotGuid);
        }
    }
}
