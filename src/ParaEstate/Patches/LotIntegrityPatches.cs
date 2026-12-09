namespace ParaEstate.Patches
{
    /// <summary>
    /// Phase 6 Harmony patch handlers ensuring lot, company, and rabbit-hole occupation integrity:
    /// - Resolves LotManager.GetLotFromCompany and GetFirstLotFromLotType through active LotPerimeterZoneObjects
    ///   so stale premade proxy lots left in LotManager.Lots after CopyProxyLot never hijack map pins or job lookups.
    /// - Fixes LotPerimeterZoneObject.GetLotTypeGUID on proxy premade lots before materialization.
    /// </summary>
    internal static class LotIntegrityPatches
    {
        internal static bool OnGetLotFromCompanyPrefix(ulong company, ref AssetLot? __result)
        {
            if (company == 0)
                return true;

            var activeLot = Plugin.LotIntegrity.ResolveActiveLotFromCompany(company);
            if (activeLot != null)
            {
                __result = activeLot;
                return false;
            }

            return true;
        }

        internal static bool OnGetFirstLotFromLotTypePrefix(ulong lotType, ref AssetLot? __result)
        {
            if (lotType == 0)
                return true;

            var activeLot = Plugin.LotIntegrity.ResolveActiveFirstLotFromLotType(lotType);
            if (activeLot != null)
            {
                __result = activeLot;
                return false;
            }

            return true;
        }

        internal static void OnLotPerimeterGetLotTypeGuidPostfix(LotPerimeterZoneObject __instance, ref ulong __result)
        {
            if (__result != 0 || __instance == null || !__instance.IsUsingProxyPremadeLot || __instance.ProxyPremadeLotGUID == 0)
                return;

            var proxyLot = LotManager.Instance?.GetLotByGUID(__instance.ProxyPremadeLotGUID);
            if (proxyLot?.Data != null && proxyLot.Data.LotTypeGUID != 0)
            {
                __result = proxyLot.Data.LotTypeGUID;
            }
        }
    }
}
