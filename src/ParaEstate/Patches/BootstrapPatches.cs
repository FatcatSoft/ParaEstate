using System.Reflection;
using HarmonyLib;
using ParaEstate.Services;
using ParaEstate.UI;
using UnityEngine;

namespace ParaEstate.Patches
{
    /// <summary>
    /// Lifecycle patch handlers synced individually from Plugin.ApplyAllPatchesSafely.
    /// </summary>
    internal static class BootstrapPatches
    {
        internal const ulong ModSideNotificationGuid = 0x504152414E4F5449UL;

        private static readonly Setting.Notification ModSideNotificationDef = new()
        {
            GUID = ModSideNotificationGuid,
            DisplayName = "PARALIVES_APPARTMENTS_CUSTOM_NOTIFICATION",
            DisplayType = Setting.NotificationDisplayType.SideOfScreen,
            CanBeCombined = false,
            OverrideDefaultNotificationAudio = false
        };

        private static readonly FieldInfo? NotificationItemDataField =
            AccessTools.Field(typeof(UINotificationItem), "_notificationData");

        internal static bool OnGetNotificationByGuidPrefix(ulong notificationGUID, ref Setting.Notification? __result)
        {
            if (notificationGUID == ModSideNotificationGuid)
            {
                __result = ModSideNotificationDef;
                return false;
            }

            return true;
        }

        internal static void OnUINotificationItemInitPostfix(UINotificationItem __instance, NotificationData notificationToStartDisplaying)
        {
            if (__instance == null ||
                notificationToStartDisplaying == null ||
                notificationToStartDisplaying.NotificationGUID != ModSideNotificationGuid ||
                string.IsNullOrEmpty(notificationToStartDisplaying.CustomString) ||
                __instance.LabelNotificationText == null)
            {
                return;
            }

            __instance.LabelNotificationText.ForceTextOverride(notificationToStartDisplaying.CustomString);
        }

        internal static void OnUINotificationItemUpdatePostfix(UINotificationItem __instance)
        {
            if (__instance == null || __instance.LabelNotificationText == null)
                return;

            if (NotificationItemDataField?.GetValue(__instance) is not NotificationData data ||
                data.NotificationGUID != ModSideNotificationGuid ||
                string.IsNullOrEmpty(data.CustomString))
            {
                return;
            }

            var tmp = __instance.LabelNotificationText.Text;
            if (tmp == null || tmp.text != data.CustomString)
            {
                __instance.LabelNotificationText.ForceTextOverride(data.CustomString);
            }
        }
        internal static void OnIsPointerOverUI(Vector2 cursorPosition, ref bool __result)
        {
            if (!__result && UnitEditorWindow.Instance != null &&
                UnitEditorWindow.Instance.IsScreenPointOverWindow(cursorPosition))
            {
                __result = true;
            }
        }

        internal static void OnLoadGamePrefix(ref System.Action? onGameLoaded, bool isNewGame)
        {
            if (isNewGame)
            {
                onGameLoaded += () =>
                {
                    Plugin.NewGamePresets.ApplyPendingPresetsToAllTownLots();
                    HouseholdManager.Instance?.RefreshPlayerLots();
                };
            }
        }

        internal static void OnLoadGame(ulong savedGameGUID, bool isNewGame)
        {
            Plugin.ZoneRegistry.Clear();
            OwnershipAndPrivacyPatches.InvalidateOwnedLotsSync();
            string? saveName = (AssetManager.Instance?.GetAsset(savedGameGUID) as AssetSavedGame)?.FileNameNoExtension
                ?? SavedGameManager.Instance?.CurrentSavedGame?.FileNameNoExtension;
            Plugin.SaveService.LoadForSave(savedGameGUID, saveName);
            Plugin.NewGamePresets.OnSaveLoading(isNewGame);
            if (isNewGame)
                Plugin.NewGamePresets.ApplyPendingPresetsToAllTownLots();
            Plugin.Leases.ResetClockTracking();
            Plugin.LotIntegrity.EnableCommercialLotPurchasing();
            Plugin.LotIntegrity.AuditAllLoadedMultiPropertyLots();
            HouseholdManager.Instance?.RefreshPlayerLots();
        }

        internal static void OnDestroyAllItemsPrefix()
        {
            // Sanitize OwnedLots across all households right before ItemManager.DestroyAllItems iterates OwnedLots
            // and calls (AssetManager.Instance.GetAsset(guid) as AssetLot).ClearItems(), preventing NullReferenceException
            // if any perimeter-only GUID was ever present.
            var allHouseholds = HouseholdManager.Instance?.AllHouseholds;
            if (allHouseholds != null)
            {
                for (int i = 0; i < allHouseholds.Count; i++)
                {
                    Services.ZoneRegistryService.SanitizeHouseholdOwnedLots(allHouseholds[i]?.Data?.OwnedLots);
                }
            }

            Services.ZoneRegistryService.SanitizeHouseholdOwnedLots(HouseholdManager.Instance?.CurrentHousehold?.Data?.OwnedLots);
            UnitEditorWindow.Instance?.CloseWindow();
            BuildPropertyDividerUI.Instance?.Close();
            PropertyManagementModal.Instance?.Close();
            NativeUIStyles.CloseConfirmation();
        }

        internal static void OnUnloadGame()
        {
            UnitEditorWindow.Instance?.CloseWindow();
            BuildPropertyDividerUI.Instance?.Close();
            PropertyManagementModal.Instance?.Close();
            NativeUIStyles.CloseConfirmation();
            RoomVisibilityService.Instance?.ResetAll();
            // Do NOT flush to disk on unload: "Quit Without Saving" must leave the last saved sidecar intact.
            Plugin.SaveService.Clear();
            Plugin.ZoneRegistry.Clear();
            OwnershipAndPrivacyPatches.InvalidateOwnedLotsSync();
            Plugin.NewGamePresets.ClearPending();
            Plugin.Blueprints.OnPremadePlacementCancelled();
            Plugin.AccessControl.ClearAllGuestPasses();
            Plugin.Leases.ResetClockTracking();
            if (Plugin.BuildPermissions.SandboxBuildAnywhere)
                Plugin.BuildPermissions.SetSandboxBuildAnywhere(false);
        }

        internal static void OnCreateAutoSave(AssetSavedGame? save)
        {
            Plugin.SaveService.FlushToDisk(save);
        }

        internal static void OnManualSave(AssetSavedGame? __instance)
        {
            Plugin.SaveService.FlushToDisk(__instance);
        }

        internal static void OnLoadLot(AssetLot lotAsset)
        {
            if (lotAsset == null)
                return;

            Plugin.ZoneRegistry.InvalidatePerimeterIndex();
            OwnershipAndPrivacyPatches.InvalidateOwnedLotsSync();

            ulong canonicalGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(
                lotAsset.IsProxyLot && lotAsset.RealLotGUID != 0 ? lotAsset.RealLotGUID : lotAsset.GUID);
            if (canonicalGuid != 0)
            {
                Plugin.NewGamePresets.TryApplyPendingPresetForLot(canonicalGuid, lotAsset);
                Plugin.ZoneRegistry.RefreshLot(canonicalGuid);
                Plugin.LotIntegrity.CaptureAndAuditLotIntegrity(canonicalGuid);
                RoomVisibilityService.Instance?.MarkDirty();
            }
        }

        internal static void OnUpdateZonesForLotPrefix(AssetLot lot)
        {
            if (lot == null)
                return;

            ulong canonicalGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(
                lot.IsProxyLot && lot.RealLotGUID != 0 ? lot.RealLotGUID : lot.GUID);
            if (canonicalGuid != 0)
                Plugin.ZoneRegistry.CapturePreUpdateRoomSnapshot(canonicalGuid);
        }

        internal static void OnUpdateZonesForLot(AssetLot lot)
        {
            if (lot == null)
                return;

            ulong canonicalGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(
                lot.IsProxyLot && lot.RealLotGUID != 0 ? lot.RealLotGUID : lot.GUID);
            if (canonicalGuid != 0)
            {
                Plugin.ZoneRegistry.RefreshLot(canonicalGuid);
                RoomVisibilityService.Instance?.MarkDirty();
                if (BuildPropertyDividerUI.Instance != null && BuildPropertyDividerUI.Instance.IsOpen)
                {
                    BuildPropertyDividerUI.Instance.RebuildPanelUI();
                    BuildPropertyDividerUI.Instance.ScheduleDeferredRebuild(2);
                }
            }
        }

        internal static void OnCopyProxyLot(ulong lotGUID, ulong proxyLotGUID, ulong __result)
        {
            Plugin.ZoneRegistry.MigrateLotKeyIfNeeded(lotGUID, proxyLotGUID, __result);
            Plugin.LotIntegrity.OnProxyLotMaterialized(lotGUID, proxyLotGUID, __result);
        }
    }
}
