using System;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ParaEstate.Core
{
    /// <summary>
    /// Controls how inaccessible closed indoor rooms on multi-property lots are visually darkened.
    /// </summary>
    public enum RoomDarkeningMode
    {
        /// <summary>Disable room darkening completely.</summary>
        Off = 0,
        /// <summary>Darken room surfaces and furniture to near-black silhouettes while keeping outlines visible, and suppress lights/sunbeams/NPCs.</summary>
        Silhouette = 1,
        /// <summary>Pitch-black room interior with interior furniture renderers disabled for maximum clarity and FPS.</summary>
        FullBlackout = 2
    }

    /// <summary>
    /// Native BepInEx configuration bound via Config.Bind(...), compatible with ConfigurationManager.
    /// Saved to BepInEx/config/com.paraestate.mod.cfg.
    /// </summary>
    public class ModConfig
    {
        public ConfigEntry<bool> Enabled { get; }
        public ConfigEntry<RoomDarkeningMode> RoomDarkening { get; }
        public ConfigEntry<float> SilhouetteDarkness { get; }
        public ConfigEntry<bool> EnableDebugEditor { get; }
        public ConfigEntry<KeyboardShortcut> DebugEditorHotkey { get; }
        public ConfigEntry<bool> VerboseLogging { get; }
        public ConfigEntry<bool> EnableNewGamePresets { get; }
        public ConfigEntry<int> DefaultLeasePeriodDays { get; }
        public ConfigEntry<float> SuggestedRentWeeklyPercent { get; }
        public ConfigEntry<int> MaxMissedPaymentsBeforeEviction { get; }
        public ConfigEntry<bool> CheckForUpdates { get; }
        public ConfigEntry<bool> ShowMainMenuStatus { get; }

        private Key _cachedMainKey = Key.None;
        private Key[] _cachedModKeys = Array.Empty<Key>();
        private bool _cachedShortcutValid;

        public ModConfig(ConfigFile config)
        {
            Enabled = config.Bind(
                section: "General",
                key: "Enabled",
                defaultValue: true,
                configDescription: new ConfigDescription(
                    "Enable or disable the entire ParaEstate mod. Requires a game restart to take effect."));

            RoomDarkening = config.Bind(
                section: "Visuals",
                key: "RoomDarkeningMode",
                defaultValue: RoomDarkeningMode.FullBlackout,
                configDescription: new ConfigDescription(
                    "How inaccessible closed indoor rooms on multi-property lots are obscured: FullBlackout (default, pitch-black + hides interior furniture for best FPS), Silhouette (dark room with faint furniture outlines), or Off."));

            SilhouetteDarkness = config.Bind(
                section: "Visuals",
                key: "SilhouetteDarkness",
                defaultValue: 0.93f,
                configDescription: new ConfigDescription(
                    "Darkness intensity (0.50 - 0.99) used in Silhouette mode. Higher values make inaccessible rooms darker while keeping faint outlines.",
                    new AcceptableValueRange<float>(0.50f, 0.99f)));

            EnableDebugEditor = config.Bind(
                section: "Debug & Sandbox",
                key: "EnableDebugEditor",
                defaultValue: true,
                configDescription: new ConfigDescription(
                    "Enable the in-game Debug/Sandbox Unit Editor overlay (toggled with DebugEditorHotkey)."));

            DebugEditorHotkey = config.Bind(
                section: "Debug & Sandbox",
                key: "DebugEditorHotkey",
                defaultValue: new KeyboardShortcut(KeyCode.F8),
                configDescription: new ConfigDescription(
                    "Hotkey to open/close the Debug/Sandbox Unit Editor overlay."));

            VerboseLogging = config.Bind(
                section: "Debug & Sandbox",
                key: "VerboseLogging",
                defaultValue: false,
                configDescription: new ConfigDescription(
                    "Log normally-suppressed defensive exceptions to BepInEx debug output for troubleshooting."));

            EnableNewGamePresets = config.Bind(
                section: "New Game",
                key: "EnableNewGamePresets",
                defaultValue: true,
                configDescription: new ConfigDescription(
                    "Automatically apply bundled and user JSON lot presets from Presets/ when starting a New Game. Never affects existing saves."));

            DefaultLeasePeriodDays = config.Bind(
                section: "Economy & Leases",
                key: "DefaultLeasePeriodDays",
                defaultValue: 7,
                configDescription: new ConfigDescription(
                    "Default rent billing cycle length in in-game days.",
                    new AcceptableValueRange<int>(1, 30)));

            SuggestedRentWeeklyPercent = config.Bind(
                section: "Economy & Leases",
                key: "SuggestedRentWeeklyPercent",
                defaultValue: 5.0f,
                configDescription: new ConfigDescription(
                    "Base suggested weekly rent as a percentage of the unit's estimated value.",
                    new AcceptableValueRange<float>(0.5f, 50.0f)));

            MaxMissedPaymentsBeforeEviction = config.Bind(
                section: "Economy & Leases",
                key: "MaxMissedPaymentsBeforeEviction",
                defaultValue: 2,
                configDescription: new ConfigDescription(
                    "Number of consecutive missed rent payments before an automatic eviction is triggered.",
                    new AcceptableValueRange<int>(1, 10)));

            CheckForUpdates = config.Bind(
                section: "Updates",
                key: "CheckForUpdates",
                defaultValue: true,
                configDescription: new ConfigDescription(
                    "Check GitHub Releases asynchronously on startup to notify when a newer ParaEstate version is available."));

            ShowMainMenuStatus = config.Bind(
                section: "Updates",
                key: "ShowMainMenuStatus",
                defaultValue: true,
                configDescription: new ConfigDescription(
                    "Show a compact ParaEstate status and update recap card in the corner of the main menu."));

            RebuildHotkeyCache();
            DebugEditorHotkey.SettingChanged += (_, _) => RebuildHotkeyCache();
        }

        private void RebuildHotkeyCache()
        {
            _cachedShortcutValid = false;
            _cachedMainKey = Key.None;
            _cachedModKeys = Array.Empty<Key>();

            var shortcut = DebugEditorHotkey.Value;
            if (shortcut.MainKey == KeyCode.None || !TryMapKeyCode(shortcut.MainKey, out Key mainKey))
                return;

            var modsList = new System.Collections.Generic.List<Key>();
            foreach (var mod in shortcut.Modifiers)
            {
                if (!TryMapKeyCode(mod, out Key modKey))
                    return;
                modsList.Add(modKey);
            }

            _cachedMainKey = mainKey;
            _cachedModKeys = modsList.Count > 0 ? modsList.ToArray() : Array.Empty<Key>();
            _cachedShortcutValid = true;
        }

        /// <summary>
        /// Evaluates a BepInEx KeyboardShortcut against Unity's New Input System (Keyboard.current),
        /// avoiding legacy UnityEngine.Input calls that throw when Legacy Input is disabled.
        /// Uses a pre-mapped key cache refreshed on SettingChanged for zero per-frame allocations.
        /// </summary>
        public bool IsDebugEditorHotkeyPressed()
        {
            if (!EnableDebugEditor.Value || !_cachedShortcutValid)
                return false;

            var keyboard = Keyboard.current;
            if (keyboard == null)
                return false;

            var mainControl = keyboard[_cachedMainKey];
            if (mainControl == null || !mainControl.wasPressedThisFrame)
                return false;

            for (int i = 0; i < _cachedModKeys.Length; i++)
            {
                var modControl = keyboard[_cachedModKeys[i]];
                if (modControl == null || !modControl.isPressed)
                    return false;
            }

            return true;
        }

        private static bool TryMapKeyCode(KeyCode keyCode, out Key key)
        {
            // Fast path for function keys, letters, digits, and common modifiers.
            switch (keyCode)
            {
                case KeyCode.F1: key = Key.F1; return true;
                case KeyCode.F2: key = Key.F2; return true;
                case KeyCode.F3: key = Key.F3; return true;
                case KeyCode.F4: key = Key.F4; return true;
                case KeyCode.F5: key = Key.F5; return true;
                case KeyCode.F6: key = Key.F6; return true;
                case KeyCode.F7: key = Key.F7; return true;
                case KeyCode.F8: key = Key.F8; return true;
                case KeyCode.F9: key = Key.F9; return true;
                case KeyCode.F10: key = Key.F10; return true;
                case KeyCode.F11: key = Key.F11; return true;
                case KeyCode.F12: key = Key.F12; return true;
                case KeyCode.LeftControl: key = Key.LeftCtrl; return true;
                case KeyCode.RightControl: key = Key.RightCtrl; return true;
                case KeyCode.LeftShift: key = Key.LeftShift; return true;
                case KeyCode.RightShift: key = Key.RightShift; return true;
                case KeyCode.LeftAlt: key = Key.LeftAlt; return true;
                case KeyCode.RightAlt: key = Key.RightAlt; return true;
                case KeyCode.Space: key = Key.Space; return true;
                case KeyCode.Tab: key = Key.Tab; return true;
                case KeyCode.BackQuote: key = Key.Backquote; return true;
                case KeyCode.Return: key = Key.Enter; return true;
                case KeyCode.Escape: key = Key.Escape; return true;
                case KeyCode.Insert: key = Key.Insert; return true;
                case KeyCode.Delete: key = Key.Delete; return true;
                case KeyCode.Home: key = Key.Home; return true;
                case KeyCode.End: key = Key.End; return true;
                case KeyCode.PageUp: key = Key.PageUp; return true;
                case KeyCode.PageDown: key = Key.PageDown; return true;
                case KeyCode.Alpha0: key = Key.Digit0; return true;
                case KeyCode.Alpha1: key = Key.Digit1; return true;
                case KeyCode.Alpha2: key = Key.Digit2; return true;
                case KeyCode.Alpha3: key = Key.Digit3; return true;
                case KeyCode.Alpha4: key = Key.Digit4; return true;
                case KeyCode.Alpha5: key = Key.Digit5; return true;
                case KeyCode.Alpha6: key = Key.Digit6; return true;
                case KeyCode.Alpha7: key = Key.Digit7; return true;
                case KeyCode.Alpha8: key = Key.Digit8; return true;
                case KeyCode.Alpha9: key = Key.Digit9; return true;
            }

            if (keyCode >= KeyCode.A && keyCode <= KeyCode.Z)
            {
                key = Key.A + (keyCode - KeyCode.A);
                return true;
            }

            if (Enum.TryParse(keyCode.ToString(), ignoreCase: true, out Key parsed) && parsed != Key.None)
            {
                key = parsed;
                return true;
            }

            key = Key.None;
            return false;
        }
    }
}
