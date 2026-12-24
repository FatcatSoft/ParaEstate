namespace ParaEstate.Patches
{
    /// <summary>
    /// Phase 4 Harmony patch handlers for mixed-use commercial/residential lots
    /// (opening hours, NPC visitability, LotType evaluators) and periodic rent collection.
    /// Registered individually from Plugin.ApplyAllPatchesSafely.
    /// </summary>
    internal static class MixedUseAndLeasePatches
    {
        internal static void OnIsLotOpenEvaluate(ContextRequirement requirement, ContextData data, ref bool __result)
        {
            if (__result || data.LotGUID == 0)
                return;

            if (Plugin.MixedUse.IsLotOpenAsMixedUse(data.LotGUID))
            {
                __result = true;
            }
        }

        internal static void OnIsCurrentLotOpenEvaluate(ContextRequirement requirement, ContextData data, ref bool __result)
        {
            if (__result)
                return;

            ulong lotGuid = data.LotGUID;
            if (lotGuid == 0 && data.CharacterGUID != 0 && CharacterManager.Instance != null)
            {
                var ch = CharacterManager.Instance.GetCharacterByGUID(data.CharacterGUID);
                lotGuid = ch?.Data?.OnLotPerimeterZone?.LotPlacedOnGUID ?? 0;
            }

            if (lotGuid != 0 && Plugin.MixedUse.IsLotOpenAsMixedUse(lotGuid))
            {
                __result = true;
            }
        }

        internal static void OnCanLotBeVisitedEvaluate(ContextRequirement requirement, ContextData data, ref bool __result)
        {
            if (__result || data.LotGUID == 0)
                return;

            if (Plugin.MixedUse.CanLotBeVisitedAsMixedUse(data.LotGUID))
            {
                __result = true;
            }
        }

        internal static void OnItemIsOnLotTypeEvaluate(ContextRequirement requirement, ContextData data, ref bool __result)
        {
            if (requirement == null || requirement.LotType == 0)
                return;

            var item = data.ItemReference;
            if (item == null && data.ItemInstanceID != 0 && ItemManager.Instance != null)
            {
                item = ItemManager.Instance.GetItemByInstanceID(data.ItemInstanceID);
            }

            var floorPlat = item?.FloorPlacedOn;
            var wallZone = floorPlat != null && (!item!.IsCeilingItem || floorPlat.IsCeiling)
                ? floorPlat.WallZone
                : null;
            if (wallZone == null && item != null && item.IsCeilingItem)
            {
                UnityEngine.Vector3 probePos = item.transform.position - UnityEngine.Vector3.up * 1.0f;
                Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(probePos, out _, out wallZone, item.LotPlacedOnGUID);
            }

            if (wallZone == null || wallZone.LotPlacedOnGUID == 0)
                return;

            if (Plugin.MixedUse.TryGetZoneCommercialLotType(wallZone.LotPlacedOnGUID, wallZone.InstanceID, out ulong unitLotTypeGuid))
            {
                bool matches = unitLotTypeGuid == requirement.LotType;
                __result = requirement.IsLotTypeForbidden ? !matches : matches;
            }
        }

        internal static void OnIsAtLotTypeEvaluate(ContextRequirement requirement, ContextData data, ref bool __result)
        {
            if (requirement == null || requirement.LotType == 0 || data.CharacterGUID == 0 || CharacterManager.Instance == null)
                return;

            var ch = CharacterManager.Instance.GetCharacterByGUID(data.CharacterGUID);
            var wallZone = ch?.Data?.OnZoneWallObject;
            if (wallZone == null || wallZone.LotPlacedOnGUID == 0)
                return;

            if (Plugin.MixedUse.TryGetZoneCommercialLotType(wallZone.LotPlacedOnGUID, wallZone.InstanceID, out ulong unitLotTypeGuid))
            {
                bool matches = unitLotTypeGuid == requirement.LotType;
                __result = requirement.IsLotTypeForbidden ? !matches : matches;
            }
        }

        internal static void OnAdvanceTimeUpdate()
        {
            if (Plugin.NewGamePresets.NeedsTownSweep)
                Plugin.NewGamePresets.ApplyPendingPresetsToAllTownLots();

            Plugin.Leases.ProcessDueRentPayments();
            Plugin.AccessControl.ProcessGuestPassExpirations();
            Plugin.AccessControl.ProcessNpcEveningReturnHome();
        }
    }
}
