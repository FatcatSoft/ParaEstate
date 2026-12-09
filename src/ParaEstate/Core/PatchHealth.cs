using System;
using System.Collections.Generic;
using UnityEngine;

namespace ParaEstate.Core
{
    public enum PatchTier
    {
        Core,
        Optional
    }

    /// <summary>
    /// Tracks the health of all Harmony patches applied on startup, separating
    /// Core patches (save lifecycle, zone sync, multi-household ownership) from
    /// Optional patches (UI overlays, secondary features).
    /// </summary>
    public class PatchHealthReport
    {
        public int CoreApplied { get; set; }
        public int OptionalApplied { get; set; }
        public List<string> FailedCorePatches { get; } = new();
        public List<string> FailedOptionalPatches { get; } = new();

        public int TotalApplied => CoreApplied + OptionalApplied;
        public int TotalFailed => FailedCorePatches.Count + FailedOptionalPatches.Count;
        public bool IsSafeModeActive => FailedCorePatches.Count > 0;
        public bool HasOptionalFailures => FailedOptionalPatches.Count > 0;
    }

    /// <summary>
    /// Lightweight dismissible IMGUI notice shown only when a Paralives update
    /// causes one or more Core or Optional Harmony patches to fail.
    /// Never attached when all patches succeed (zero overhead in normal play).
    /// </summary>
    public class CompatibilityNoticeOverlay : MonoBehaviour
    {
        private bool _dismissed;
        private bool _showDetails;
        private GUIStyle? _boxStyle;
        private GUIStyle? _titleStyle;
        private GUIStyle? _bodyStyle;
        private Texture2D? _bgTex;

        private void OnDestroy()
        {
            if (_bgTex != null)
            {
                Destroy(_bgTex);
                _bgTex = null;
            }
        }

        private void OnGUI()
        {
            var report = Plugin.PatchHealth;
            if (_dismissed || report == null || (!report.IsSafeModeActive && !report.HasOptionalFailures))
                return;

            EnsureStyles(report.IsSafeModeActive);

            float width = Mathf.Min(680f, Screen.width - 40f);
            float height = _showDetails ? 250f : 112f;
            var rect = new Rect((Screen.width - width) * 0.5f, 18f, width, height);

            GUI.Box(rect, GUIContent.none, _boxStyle);
            GUILayout.BeginArea(new Rect(rect.x + 14f, rect.y + 10f, rect.width - 28f, rect.height - 20f));

            if (report.IsSafeModeActive)
            {
                GUILayout.Label(
                    $"ParaEstate v{Plugin.PluginVersion} — Safe Mode Active (Game Update Detected)",
                    _titleStyle);
                GUILayout.Label(
                    $"{report.FailedCorePatches.Count} core patch(es) failed to bind. ParaEstate disabled its patches to protect your saves. " +
                    "Your save files are untouched; please check for a ParaEstate update.",
                    _bodyStyle);
            }
            else
            {
                GUILayout.Label(
                    $"ParaEstate v{Plugin.PluginVersion} — Partial Compatibility Notice",
                    _titleStyle);
                GUILayout.Label(
                    $"{report.FailedOptionalPatches.Count} optional patch(es) were skipped (game update). " +
                    "Core multi-property features remain active and safe to use.",
                    _bodyStyle);
            }

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_showDetails ? "Hide Details" : "Show Details", GUILayout.Width(110f)))
                _showDetails = !_showDetails;
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Dismiss", GUILayout.Width(90f)))
                _dismissed = true;
            GUILayout.EndHorizontal();

            if (_showDetails)
            {
                GUILayout.Space(6f);
                var list = report.IsSafeModeActive ? report.FailedCorePatches : report.FailedOptionalPatches;
                int shown = Math.Min(list.Count, 6);
                for (int i = 0; i < shown; i++)
                    GUILayout.Label($"• {list[i]}", _bodyStyle);
                if (list.Count > shown)
                    GUILayout.Label($"... and {list.Count - shown} more (see BepInEx/LogOutput.log).", _bodyStyle);
            }

            GUILayout.EndArea();
        }

        private void EnsureStyles(bool isSafeMode)
        {
            if (_bgTex == null)
            {
                _bgTex = new Texture2D(1, 1);
                _bgTex.SetPixel(0, 0, isSafeMode
                    ? new Color(0.28f, 0.08f, 0.08f, 0.94f)
                    : new Color(0.24f, 0.18f, 0.06f, 0.92f));
                _bgTex.Apply();
            }

            _boxStyle ??= new GUIStyle(GUI.skin.box)
            {
                normal = { background = _bgTex }
            };

            _titleStyle ??= new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 14,
                normal = { textColor = Color.white }
            };

            _bodyStyle ??= new GUIStyle(GUI.skin.label)
            {
                wordWrap = true,
                fontSize = 12,
                normal = { textColor = new Color(0.95f, 0.95f, 0.95f) }
            };
        }
    }
}
