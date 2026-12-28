using System;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using ParaEstate.Core;
using ParaEstate.Patches;
using ParaEstate.Services;
using ParaEstate.UI;
using UnityEngine;

namespace ParaEstate
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.paraestate.mod";
        public const string PluginName = "ParaEstate";
        public const string PluginVersion = "0.1.7";
        public const string GitHubOwner = "FatcatSoft";
        public const string GitHubRepo = "ParaEstate";
        /// <summary>
        /// Paralives build version (GameVersionData.GameVersion) this release was built and verified against.
        /// When set, mismatches show a non-blocking warning in the main menu widget.
        /// </summary>
        public const string TargetGameVersion = "0.1.10b.20685";

        public static Plugin Instance { get; private set; } = null!;
        public static ManualLogSource Log { get; private set; } = null!;
        public static ModConfig Settings { get; private set; } = null!;
        public static PatchHealthReport PatchHealth { get; private set; } = new();
        public static LocalizationService Localization { get; private set; } = null!;
        public static PropertySaveService SaveService { get; private set; } = null!;
        public static ZoneRegistryService ZoneRegistry { get; private set; } = null!;
        public static UnitOwnershipService Ownership { get; private set; } = null!;
        public static AccessControlService AccessControl { get; private set; } = null!;
        public static BuildPermissionService BuildPermissions { get; private set; } = null!;
        public static MixedUseLotService MixedUse { get; private set; } = null!;
        public static LeaseService Leases { get; private set; } = null!;
        public static LotIntegrityService LotIntegrity { get; private set; } = null!;
        public static LotBlueprintService Blueprints { get; private set; } = null!;
        public static NewGamePresetService NewGamePresets { get; private set; } = null!;
        public static UpdateCheckerService UpdateChecker { get; private set; } = null!;

        private Harmony? _harmony;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            ModPaths.Initialize(Info?.Location);
            Settings = new ModConfig(Config);

            if (!Settings.Enabled.Value)
            {
                Log.LogInfo($"{PluginName} v{PluginVersion} is disabled in config (General.Enabled = false). Skipping initialization and Harmony patches.");
                return;
            }

            Localization = new LocalizationService();
            Localization.Initialize();
            SaveService = new PropertySaveService();
            ZoneRegistry = new ZoneRegistryService();
            Ownership = new UnitOwnershipService();
            AccessControl = new AccessControlService();
            BuildPermissions = new BuildPermissionService();
            MixedUse = new MixedUseLotService();
            Leases = new LeaseService();
            LotIntegrity = new LotIntegrityService();
            Blueprints = new LotBlueprintService();
            NewGamePresets = new NewGamePresetService();
            UpdateChecker = new UpdateCheckerService();
            UpdateChecker.StartCheckIfEnabled();

            _harmony = new Harmony(PluginGuid);
            PatchHealth = PatchRegistrar.ApplyAllPatchesSafely(_harmony);

            gameObject.AddComponent<MainMenuStatusWidget>();

            if (PatchHealth.IsSafeModeActive)
            {
                _harmony.UnpatchSelf();
                Log.LogError(
                    $"[SafeMode] {PatchHealth.FailedCorePatches.Count} CORE Harmony patch(es) failed: " +
                    $"{string.Join(", ", PatchHealth.FailedCorePatches)}. " +
                    "All patches were unpatched to protect your saves. Please check for a ParaEstate update.");
                return;
            }

            gameObject.AddComponent<UnitEditorWindow>();
            gameObject.AddComponent<BuildPropertyDividerUI>();
            gameObject.AddComponent<PropertyManagementModal>();
            gameObject.AddComponent<RoomVisibilityService>();

            if (PatchHealth.HasOptionalFailures)
            {
                Log.LogWarning(
                    $"[Compatibility] {PatchHealth.FailedOptionalPatches.Count} optional patch(es) skipped: " +
                    $"{string.Join(", ", PatchHealth.FailedOptionalPatches)}. Core features remain active.");
            }

            string debugHint = Settings.EnableDebugEditor.Value
                ? $"press {Settings.DebugEditorHotkey.Value} for Debug/Sandbox Unit Editor"
                : "Debug/Sandbox Unit Editor disabled in config";
            Log.LogInfo($"{PluginName} v{PluginVersion} ready! Native UI active ({debugHint}).");
        }

        private void Start()
        {
            if (Settings == null || !Settings.Enabled.Value)
                return;

            LogThirdPartyDoorModCompatibility();
        }

        private static void LogThirdPartyDoorModCompatibility()
        {
            const string lockableDoorsGuid = "com.Zeliktric.Paralives.LockableDoors";
            const string privateDoorsGuid = "sophie.paralives.privaterooms";

            bool hasLockableDoors = Chainloader.PluginInfos.TryGetValue(lockableDoorsGuid, out var lockableInfo);
            bool hasPrivateDoors = Chainloader.PluginInfos.TryGetValue(privateDoorsGuid, out var privateInfo);

            if (hasLockableDoors && hasPrivateDoors)
            {
                Log.LogWarning(
                    $"[Compatibility] Both Lockable Doors (v{lockableInfo?.Metadata?.Version}) and Private Doors " +
                    $"(v{privateInfo?.Metadata?.Version}) are installed alongside ParaEstate. Running two door-locking " +
                    "mods simultaneously can cause conflicting pathfinding and door menu behavior; keep at most one.");
                return;
            }

            if (hasLockableDoors)
            {
                Log.LogInfo(
                    $"[Compatibility] Detected Lockable Doors (v{lockableInfo?.Metadata?.Version}). " +
                    "ParaEstate pathfinding priority guards are active; avoid using 'Lock Except Household' on shared " +
                    "multi-property entrance doors so tenants and invited visitors are not blocked.");
            }
            else if (hasPrivateDoors)
            {
                Log.LogWarning(
                    $"[Compatibility] Detected Private Doors (v{privateInfo?.Metadata?.Version}). " +
                    "Note that Private Doors stores rules globally in door_access.txt (shared across saves) and cancels " +
                    "character interactions at doors, which can override ParaEstate access if a door has a manual rule.");
            }
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }

        public static void LogVerbose(string context, Exception ex)
        {
            if (Settings?.VerboseLogging?.Value == true)
                Log?.LogInfo($"[Verbose][{context}] {ex.GetType().Name}: {ex.Message}");
        }

        public static void LogVerboseInfo(string message)
        {
            if (Settings?.VerboseLogging?.Value == true)
                Log?.LogInfo($"[Verbose] {message}");
        }
    }
}
