using System;
using System.Collections.Generic;
using System.Linq;
using ParaEstate.Models;

namespace ParaEstate.Services
{
    /// <summary>
    /// Handles purchasing, selling, and assigning individual PropertyUnits to households,
    /// allowing multiple AssetHouseholds to co-own units on the same lot.
    /// </summary>
    public class UnitOwnershipService
    {
        public bool TryBuyUnit(ulong lotGuid, PropertyUnit unit, ulong buyerHouseholdGuid, out string message, bool allowAdminBypass = false)
        {
            if (unit.Category == UnitCategory.Common)
            {
                message = Loc.T("ownership.common_cannot_buy");
                return false;
            }

            if (!allowAdminBypass && unit.IsTownOperated())
            {
                message = Loc.T("ownership.town_op_cannot_buy");
                return false;
            }

            if (buyerHouseholdGuid == 0 || HouseholdManager.Instance == null)
            {
                message = Loc.T("ownership.no_active_household_buy");
                return false;
            }

            if (unit.OwnerHouseholdGuid == buyerHouseholdGuid)
            {
                message = Loc.T("ownership.already_owns_unit");
                return false;
            }

            if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease != null && unit.Lease.TenantHouseholdGuid != 0)
            {
                message = Loc.T("ownership.end_lease_before_buy");
                return false;
            }

            if (!allowAdminBypass && unit.Occupancy != OccupancyStatus.ForSale)
            {
                message = Loc.T("ownership.not_for_sale");
                return false;
            }

            var buyer = HouseholdManager.Instance.GetHouseholdByGUID(buyerHouseholdGuid);
            if (buyer?.Data == null)
            {
                message = Loc.T("ownership.buyer_not_found");
                return false;
            }

            if (!allowAdminBypass &&
                unit.Category == UnitCategory.Commercial &&
                !DoesHouseholdHaveResidentialHome(buyerHouseholdGuid))
            {
                message = Loc.T("ownership.need_home_before_commercial");
                return false;
            }

            lotGuid = Plugin.ZoneRegistry.EnsureLotMaterializedInSave(lotGuid);

            int price = Plugin.ZoneRegistry.CalculateUnitEstimatedValue(lotGuid, unit);
            bool buyerIsCurrentPlayer = buyerHouseholdGuid == HouseholdManager.Instance.CurrentHouseholdGUID;

            if (buyerIsCurrentPlayer)
            {
                if (MoneyManager.Instance != null && !MoneyManager.Instance.CanPurchase(price))
                {
                    message = Loc.T("ownership.insufficient_funds", price);
                    return false;
                }

                if (price > 0)
                {
                    MoneyManager.Instance?.ChangeMoney(-price, 0, nameof(TryBuyUnit), string.Empty, 0, true);
                }
            }
            else
            {
                if (buyer.Data.Money < price)
                {
                    message = Loc.T("ownership.household_insufficient_funds", buyer.Data.GetHouseholdName(), price);
                    return false;
                }

                buyer.Data.Money -= price;
                buyer.IsSaveDirty = true;
            }

            // Credit previous owner if the unit was owned by another household.
            ulong previousOwnerGuid = unit.OwnerHouseholdGuid;
            if (previousOwnerGuid != 0 && previousOwnerGuid != buyerHouseholdGuid)
            {
                CreditHousehold(previousOwnerGuid, price);
            }

            unit.OwnerHouseholdGuid = buyerHouseholdGuid;
            unit.Occupancy = OccupancyStatus.OwnerOccupied;

            EnsureLotInHouseholdOwnedList(buyer, lotGuid);

            if (previousOwnerGuid != 0 && previousOwnerGuid != buyerHouseholdGuid)
            {
                CleanupLotOwnershipIfNoUnitsRemain(lotGuid, previousOwnerGuid);
            }

            HouseholdManager.Instance.RefreshPlayerLots();
            CompleteFirstHomeTransitionIfNeeded(buyer, lotGuid);
            Plugin.SaveService.SaveCurrent();

            message = Loc.T("ownership.purchased", buyer.Data.GetHouseholdName(), unit.DisplayName, price);
            Plugin.Log.LogInfo(message);
            return true;
        }

        /// <summary>
        /// Mirrors vanilla UILotInfo.BuyLot's first-home transition when a newly created or temporary household
        /// buys or rents their very first home on a multi-property lot: clears IsTemporaryHousehold, sets BoughtLotOnce,
        /// places characters at the lot, and transitions out of the New Household setup screen into Live Mode.
        /// </summary>
        public static void CompleteFirstHomeTransitionIfNeeded(AssetHousehold? household, ulong lotGuid)
        {
            if (household?.Data == null || lotGuid == 0)
                return;

            bool isFirstHome = !household.Data.BoughtLotOnce ||
                               household.IsTemporaryHousehold ||
                               household.JustCameOutOfTheIntro;
            if (!isFirstHome)
                return;

            var hhMgr = HouseholdManager.Instance;
            household.IsTemporaryHousehold = false;
            household.JustCameOutOfTheIntro = false;
            household.Data.BoughtLotOnce = true;
            household.IsSaveDirty = true;

            if (hhMgr == null || hhMgr.CurrentHouseholdGUID != household.GUID)
                return;

            ulong liveLotGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(lotGuid);
            if (liveLotGuid == 0)
                liveLotGuid = lotGuid;

            try
            {
                var visited = SavedGameManager.Instance?.VisitedLots;
                if (visited != null && !visited.Contains(liveLotGuid))
                {
                    visited.Add(liveLotGuid);
                }

                var assetLot = LotManager.Instance?.GetLotByGUID(liveLotGuid)
                    ?? LotManager.Instance?.GetLotByGUID(lotGuid);
                if (assetLot != null)
                {
                    LotManager.Instance?.CheckIfLotIsImpostorAndLoadIfItIs(assetLot);
                }

                var perim = ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(liveLotGuid)
                    ?? ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(lotGuid);

                if (global::UI.Instance != null)
                {
                    var uiLotInfo = global::UI.GetOrNull<UILotInfo>(0, false);
                    if (uiLotInfo != null && uiLotInfo.IsVisible)
                        uiLotInfo.Hide();

                    var uiNewHh = global::UI.GetOrNull<UINewHousehold>(0, false);
                    if (uiNewHh != null && uiNewHh.IsVisible)
                        uiNewHh.Hide();
                }

                if (perim != null && LotManager.Instance != null)
                {
                    LotManager.Instance.GoToLiveMode(perim);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Ownership] First-home Live Mode transition note: {ex.Message}");
            }
        }

        /// <summary>
        /// Returns true if the household already owns or rents at least one Residential unit
        /// (or owns a non-multi-property vanilla residential lot), so they can subsequently buy commercial properties.
        /// </summary>
        public bool DoesHouseholdHaveResidentialHome(ulong householdGuid)
        {
            if (householdGuid == 0)
                return false;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots != null)
            {
                foreach (var kvp in lots)
                {
                    var ld = kvp.Value;
                    if (ld == null || !ld.IsMultiPropertyEnabled)
                        continue;

                    for (int i = 0; i < ld.Units.Count; i++)
                    {
                        var u = ld.Units[i];
                        if (u.Category == UnitCategory.Residential &&
                            u.GetEffectiveControllerHouseholdGuid() == householdGuid)
                        {
                            return true;
                        }
                    }
                }
            }

            var hh = HouseholdManager.Instance?.GetHouseholdByGUID(householdGuid);
            var ownedLots = hh?.Data?.OwnedLots;
            if (ownedLots != null && ownedLots.Count > 0)
            {
                for (int i = 0; i < ownedLots.Count; i++)
                {
                    ulong ownedGuid = ownedLots[i];
                    if (ownedGuid == 0)
                        continue;

                    ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(ownedGuid);
                    if (lots != null &&
                        lots.TryGetValue(canonical, out var ld) &&
                        ld != null &&
                        ld.IsMultiPropertyEnabled)
                    {
                        continue;
                    }

                    // Check if this vanilla owned lot is not strictly a non-residential commercial venue.
                    var assetLot = LotManager.Instance?.GetLotByGUID(ownedGuid)
                        ?? LotManager.Instance?.GetLotByGUID(canonical);
                    ulong ltGuid = assetLot?.Data?.LotTypeGUID ?? 0;
                    var lt = Plugin.MixedUse.GetLotType(ltGuid);
                    if (lt == null || lt.CanPurchase == false ||
                        (lt.DisplayName != null && lt.DisplayName.IndexOf("Residen", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public bool TrySellUnit(ulong lotGuid, PropertyUnit unit, out string message)
        {
            if (unit.OwnerHouseholdGuid == 0)
            {
                message = Loc.T("ownership.not_currently_owned");
                return false;
            }

            if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease != null && unit.Lease.TenantHouseholdGuid != 0)
            {
                message = Loc.T("ownership.end_lease_before_sell");
                return false;
            }

            ulong ownerGuid = unit.OwnerHouseholdGuid;
            int price = Plugin.ZoneRegistry.CalculateUnitEstimatedValue(lotGuid, unit);

            CreditHousehold(ownerGuid, price);

            unit.OwnerHouseholdGuid = 0;
            unit.Occupancy = OccupancyStatus.ForSale;

            CleanupLotOwnershipIfNoUnitsRemain(lotGuid, ownerGuid);
            HouseholdManager.Instance?.RefreshPlayerLots();
            Plugin.SaveService.SaveCurrent();

            string ownerName = GetHouseholdDisplayName(ownerGuid);
            message = Loc.T("ownership.sold", ownerName, unit.DisplayName, price);
            Plugin.Log.LogInfo(message);
            return true;
        }

        /// <summary>
        /// Directly assigns a unit to a household without charging money (for city setup / sandbox editing).
        /// </summary>
        public void AssignUnitOwnerFree(ulong lotGuid, PropertyUnit unit, ulong householdGuid)
        {
            if (unit.Category == UnitCategory.Common)
                return;

            ulong previousOwner = unit.OwnerHouseholdGuid;
            unit.OwnerHouseholdGuid = householdGuid;
            unit.Occupancy = householdGuid == 0 ? OccupancyStatus.ForSale : OccupancyStatus.OwnerOccupied;

            if (householdGuid != 0)
            {
                var hh = HouseholdManager.Instance?.GetHouseholdByGUID(householdGuid);
                if (hh != null)
                    EnsureLotInHouseholdOwnedList(hh, lotGuid);
            }

            if (previousOwner != 0 && previousOwner != householdGuid)
            {
                CleanupLotOwnershipIfNoUnitsRemain(lotGuid, previousOwner);
            }

            HouseholdManager.Instance?.RefreshPlayerLots();
        }

        /// <summary>
        /// Merges sourceUnit into targetUnit, transferring all room zone IDs and fallback anchors
        /// and removing sourceUnit from the lot. Allowed when both units have the same owner
        /// (including both unowned in Edit Town / sandbox setup).
        /// </summary>
        public bool TryMergeUnits(ulong lotGuid, PropertyUnit targetUnit, PropertyUnit sourceUnit, out string message)
        {
            if (targetUnit == null || sourceUnit == null || targetUnit.UnitId == sourceUnit.UnitId)
            {
                message = Loc.T("ownership.merge_select_two");
                return false;
            }

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out var lotData))
            {
                message = Loc.T("ownership.lot_data_not_found");
                return false;
            }

            if (targetUnit.Category != sourceUnit.Category)
            {
                message = Loc.T("ownership.merge_different_categories");
                return false;
            }

            if (targetUnit.OwnerHouseholdGuid != sourceUnit.OwnerHouseholdGuid)
            {
                message = Loc.T("ownership.merge_different_owners");
                return false;
            }

            if (targetUnit.IsTownOperated() || sourceUnit.IsTownOperated())
            {
                message = Loc.T("ownership.town_op_cannot_modify");
                return false;
            }

            if ((targetUnit.Occupancy == OccupancyStatus.Rented && targetUnit.Lease?.TenantHouseholdGuid != 0) ||
                (sourceUnit.Occupancy == OccupancyStatus.Rented && sourceUnit.Lease?.TenantHouseholdGuid != 0))
            {
                message = Loc.T("ownership.end_lease_before_merge");
                return false;
            }

            foreach (int zoneId in sourceUnit.ZoneInstanceIds)
            {
                if (!targetUnit.ZoneInstanceIds.Contains(zoneId))
                {
                    targetUnit.ZoneInstanceIds.Add(zoneId);
                }
            }

            foreach (var anchor in sourceUnit.FallbackAnchors)
            {
                targetUnit.FallbackAnchors.Add(anchor);
            }

            // Reset custom price override so merged unit recalculates its combined value unless manually set again.
            if (targetUnit.CustomSalePrice.HasValue && sourceUnit.CustomSalePrice.HasValue)
            {
                targetUnit.CustomSalePrice = targetUnit.CustomSalePrice.Value + sourceUnit.CustomSalePrice.Value;
            }
            else if (sourceUnit.CustomSalePrice.HasValue || targetUnit.CustomSalePrice.HasValue)
            {
                targetUnit.CustomSalePrice = null;
            }

            lotData.Units.Remove(sourceUnit);
            Plugin.SaveService.SaveCurrent();

            message = Loc.T("ownership.merged", sourceUnit.DisplayName, targetUnit.DisplayName);
            Plugin.Log.LogInfo($"[UnitMerge] {message} (lot {lotGuid})");
            return true;
        }

        public bool DoesHouseholdControlAnyUnitOnLot(ulong lotGuid, ulong householdGuid)
        {
            if (lotGuid == 0 || householdGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                !lotData.IsMultiPropertyEnabled)
            {
                return false;
            }

            return lotData.Units.Any(u =>
                u.Category != UnitCategory.Common &&
                u.GetEffectiveControllerHouseholdGuid() == householdGuid);
        }

        /// <summary>
        /// Returns true if the given household actually OWNS (not merely rents) at least one private unit on a multi-property lot.
        /// </summary>
        public bool DoesHouseholdOwnAnyUnitOnLot(ulong lotGuid, ulong householdGuid)
        {
            if (lotGuid == 0 || householdGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                !lotData.IsMultiPropertyEnabled)
            {
                return false;
            }

            return lotData.Units.Any(u =>
                u.Category != UnitCategory.Common &&
                u.OwnerHouseholdGuid == householdGuid);
        }

        /// <summary>
        /// Returns true if the given household natively owns a vanilla (non-multi-property) lot.
        /// </summary>
        public bool DoesHouseholdOwnVanillaLot(ulong lotGuid, ulong householdGuid)
        {
            if (lotGuid == 0 || householdGuid == 0 || HouseholdManager.Instance == null)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots != null &&
                lots.TryGetValue(canonical, out var lotData) &&
                lotData != null && lotData.IsMultiPropertyEnabled)
            {
                return false;
            }

            var hh = HouseholdManager.Instance.GetHouseholdByGUID(householdGuid);
            if (hh?.Data?.OwnedLots == null)
                return false;

            ulong liveAsset = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonical);
            return hh.Data.OwnedLots.Contains(canonical) ||
                   (liveAsset != 0 && hh.Data.OwnedLots.Contains(liveAsset)) ||
                   (householdGuid == HouseholdManager.Instance.CurrentHouseholdGUID && HouseholdManager.Instance.OwnsLot(lotGuid));
        }

        /// <summary>
        /// Returns true if the given household owns the ENTIRE lot (either as a vanilla single-owner lot,
        /// or owning 100% of all private units with zero Town-Op or unowned/other-owned units).
        /// </summary>
        public bool CanHouseholdManageFullLot(ulong lotGuid, ulong householdGuid)
        {
            if (lotGuid == 0 || householdGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                lotData == null ||
                !lotData.IsMultiPropertyEnabled)
            {
                return DoesHouseholdOwnVanillaLot(lotGuid, householdGuid);
            }

            // Any Town-Op commercial unit makes the lot non-unifiable / partially municipal.
            if (lotData.Units.Any(u => u.IsTownOperated()))
                return false;

            var privateUnits = lotData.Units.Where(u => u.Category != UnitCategory.Common).ToList();
            if (privateUnits.Count > 0)
            {
                return privateUnits.All(u => u.OwnerHouseholdGuid == householdGuid);
            }

            // Edge case while editing: full owner temporarily deleted private units before creating new ones.
            var hh = HouseholdManager.Instance?.GetHouseholdByGUID(householdGuid);
            if (hh?.Data?.OwnedLots == null)
                return false;

            ulong liveAsset = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonical);
            return hh.Data.OwnedLots.Contains(canonical) || (liveAsset != 0 && hh.Data.OwnedLots.Contains(liveAsset));
        }

        /// <summary>
        /// Designates a vanilla lot (unitId == null) or a specific Residential PropertyUnit as the household's
        /// primary home, persists it in the sidecar save, and moves that lot to index 0 of Household.Data.OwnedLots.
        /// </summary>
        public bool TrySetPrimaryHome(ulong householdGuid, ulong lotGuid, string? unitId, out string message)
        {
            if (householdGuid == 0 || lotGuid == 0 || HouseholdManager.Instance == null)
            {
                message = Loc.T("ownership.no_active_household_buy");
                return false;
            }

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            var hh = HouseholdManager.Instance.GetHouseholdByGUID(householdGuid);
            if (hh?.Data == null)
            {
                message = Loc.T("ownership.buyer_not_found");
                return false;
            }

            string homeLabel;
            if (!string.IsNullOrEmpty(unitId))
            {
                if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                    lotData == null || !lotData.IsMultiPropertyEnabled)
                {
                    message = Loc.T("ownership.lot_data_not_found");
                    return false;
                }

                var unit = lotData.Units.FirstOrDefault(u => u.UnitId == unitId);
                if (unit == null || unit.Category != UnitCategory.Residential || unit.GetEffectiveControllerHouseholdGuid() != householdGuid)
                {
                    message = Loc.T("ownership.primary_home_invalid");
                    return false;
                }

                homeLabel = unit.DisplayName;
            }
            else
            {
                if (!DoesHouseholdOwnVanillaLot(canonical, householdGuid))
                {
                    message = Loc.T("ownership.primary_home_invalid");
                    return false;
                }

                homeLabel = LotManager.Instance?.GetLotByGUID(canonical)?.GetAddress() ?? Loc.T("editor.lot_fallback_title", canonical);
            }

            Plugin.SaveService.CurrentState.PrimaryHomes ??= new Dictionary<ulong, PrimaryHomeRef>();
            Plugin.SaveService.CurrentState.PrimaryHomes[householdGuid] = new PrimaryHomeRef
            {
                LotGuid = canonical,
                UnitId = string.IsNullOrEmpty(unitId) ? null : unitId
            };

            MoveLotToTopOfOwnedLots(hh, canonical);
            HouseholdManager.Instance.RefreshPlayerLots();
            Plugin.SaveService.SaveCurrent();

            message = Loc.T("ownership.primary_home_set", homeLabel);
            Plugin.Log.LogInfo($"[Ownership] {message} (hh={householdGuid}, lot={canonical}, unit={unitId ?? "vanilla"})");
            return true;
        }

        /// <summary>
        /// Returns true if the specified vanilla lot (unitId == null) or Residential unit is currently
        /// the household's primary home.
        /// </summary>
        public bool IsPrimaryHome(ulong householdGuid, ulong lotGuid, string? unitId)
        {
            if (householdGuid == 0 || lotGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            var primaryHomes = Plugin.SaveService?.CurrentState?.PrimaryHomes;

            if (primaryHomes != null &&
                primaryHomes.TryGetValue(householdGuid, out var pref) &&
                pref != null &&
                IsPrimaryHomeRefStillValid(householdGuid, pref))
            {
                ulong prefCanonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(pref.LotGuid);
                if (prefCanonical != canonical)
                    return false;

                if (string.IsNullOrEmpty(unitId))
                    return string.IsNullOrEmpty(pref.UnitId);

                return string.Equals(pref.UnitId, unitId, StringComparison.Ordinal);
            }

            // Fallback when no explicit primary home is stored yet: OwnedLots[0] is primary.
            var hh = HouseholdManager.Instance?.GetHouseholdByGUID(householdGuid);
            var owned = hh?.Data?.OwnedLots;
            if (owned == null || owned.Count == 0)
                return false;

            ulong firstCanonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(owned[0]);
            if (firstCanonical != canonical)
                return false;

            if (string.IsNullOrEmpty(unitId))
                return true;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots != null &&
                lots.TryGetValue(canonical, out var lotData) &&
                lotData != null && lotData.IsMultiPropertyEnabled)
            {
                var firstControlledRes = lotData.Units.FirstOrDefault(u =>
                    u.Category == UnitCategory.Residential &&
                    u.GetEffectiveControllerHouseholdGuid() == householdGuid);
                return firstControlledRes != null && firstControlledRes.UnitId == unitId;
            }

            return false;
        }

        public bool IsPrimaryHomeRefStillValid(ulong householdGuid, PrimaryHomeRef? pref)
        {
            if (householdGuid == 0 || pref == null || pref.LotGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(pref.LotGuid);
            if (!string.IsNullOrEmpty(pref.UnitId))
            {
                if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                    lotData == null || !lotData.IsMultiPropertyEnabled)
                {
                    return false;
                }

                var unit = lotData.Units.FirstOrDefault(u => u.UnitId == pref.UnitId);
                return unit != null &&
                       unit.Category == UnitCategory.Residential &&
                       unit.GetEffectiveControllerHouseholdGuid() == householdGuid;
            }

            return DoesHouseholdOwnVanillaLot(canonical, householdGuid);
        }

        public void SyncPrimaryHomeToOwnedLotsOrder(ulong householdGuid)
        {
            if (householdGuid == 0 || HouseholdManager.Instance == null)
                return;

            var primaryHomes = Plugin.SaveService?.CurrentState?.PrimaryHomes;
            if (primaryHomes == null || !primaryHomes.TryGetValue(householdGuid, out var pref) || pref == null)
                return;

            if (!IsPrimaryHomeRefStillValid(householdGuid, pref))
                return;

            var hh = HouseholdManager.Instance.GetHouseholdByGUID(householdGuid);
            if (hh != null)
                MoveLotToTopOfOwnedLots(hh, Plugin.ZoneRegistry.ResolveCanonicalLotGuid(pref.LotGuid));
        }

        private static void MoveLotToTopOfOwnedLots(AssetHousehold household, ulong canonicalLotGuid)
        {
            if (household.Data == null || canonicalLotGuid == 0)
                return;

            household.Data.OwnedLots ??= new List<ulong>();
            ZoneRegistryService.SanitizeHouseholdOwnedLots(household.Data.OwnedLots);

            ulong liveAsset = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalLotGuid);
            ulong targetGuid = ZoneRegistryService.IsValidAssetLotGuid(liveAsset) ? liveAsset : canonicalLotGuid;
            if (!ZoneRegistryService.IsValidAssetLotGuid(targetGuid))
                return;

            household.Data.OwnedLots.Remove(canonicalLotGuid);
            if (liveAsset != 0)
                household.Data.OwnedLots.Remove(liveAsset);

            household.Data.OwnedLots.Insert(0, targetGuid);
            household.IsSaveDirty = true;
        }

        /// <summary>
        /// Enables multi-property mode on a player-owned vanilla lot and smartly initializes an initial unit
        /// preserving the owner (and Primary Home / company / commercial venue settings).
        /// </summary>
        public bool TryEnableMultiPropertyForOwner(
            ulong lotGuid,
            ulong ownerHouseholdGuid,
            out ulong resolvedLotGuid,
            out PropertyUnit? initialUnit,
            out string message)
        {
            resolvedLotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            initialUnit = null;

            if (resolvedLotGuid == 0 || ownerHouseholdGuid == 0 || !DoesHouseholdOwnVanillaLot(lotGuid, ownerHouseholdGuid))
            {
                message = Loc.T("ownership.must_own_lot_to_split");
                return false;
            }

            return EnableMultiPropertyWithSmartBootstrap(
                lotGuid,
                ownerHouseholdGuid,
                out resolvedLotGuid,
                out initialUnit,
                out message);
        }

        /// <summary>
        /// Enables multi-property mode on any vanilla lot (from gameplay UI or F8 editor).
        /// Loads the real building if currently an impostor, and when Units is empty, automatically
        /// creates a matching default unit preserving the existing resident household (as Primary Home),
        /// hosted company/office, or commercial venue type.
        /// </summary>
        public bool EnableMultiPropertyWithSmartBootstrap(
            ulong lotGuid,
            ulong explicitOwnerHouseholdGuid,
            out ulong resolvedLotGuid,
            out PropertyUnit? initialUnit,
            out string message)
        {
            resolvedLotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            initialUnit = null;

            if (resolvedLotGuid == 0)
            {
                message = Loc.T("ownership.lot_data_not_found");
                return false;
            }

            // Capture existing vanilla owner before materialization in case the GUID changes from a proxy.
            ulong ownerHh = explicitOwnerHouseholdGuid;
            if (ownerHh == 0 && HouseholdManager.Instance != null)
            {
                ownerHh = HouseholdManager.Instance.GetHouseholdOwnerOfLot(resolvedLotGuid)?.GUID ?? 0;
                if (ownerHh == 0 && lotGuid != resolvedLotGuid)
                    ownerHh = HouseholdManager.Instance.GetHouseholdOwnerOfLot(lotGuid)?.GUID ?? 0;
            }

            ulong materialized = Plugin.ZoneRegistry.EnsureLotMaterializedInSave(resolvedLotGuid);
            if (materialized != 0)
                resolvedLotGuid = materialized;

            // If the building is currently loaded only as a 3D impostor (0 rooms), force-load the real lot
            // so all rooms are immediately detected and assigned to the bootstrap unit.
            var assetLot = LotManager.Instance?.GetLotByGUID(resolvedLotGuid);
            if (assetLot == null)
            {
                ulong liveAssetGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(resolvedLotGuid);
                if (liveAssetGuid != 0)
                    assetLot = LotManager.Instance?.GetLotByGUID(liveAssetGuid);
            }

            if (assetLot != null)
            {
                try
                {
                    LotManager.Instance?.CheckIfLotIsImpostorAndLoadIfItIs(assetLot);
                    if (Plugin.ZoneRegistry.GetLotWallZones(resolvedLotGuid).Count == 0 && assetLot.ReplacedByImpostor)
                    {
                        LotManager.Instance?.ReplaceImpostorWithRealLot(assetLot, true);
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"[Ownership] Impostor load check failed for lot {resolvedLotGuid}: {ex.Message}");
                }
            }

            if (ownerHh == 0 && HouseholdManager.Instance != null)
                ownerHh = HouseholdManager.Instance.GetHouseholdOwnerOfLot(resolvedLotGuid)?.GUID ?? 0;

            var lotData = Plugin.SaveService.GetOrCreateLot(resolvedLotGuid);
            lotData.IsMultiPropertyEnabled = true;
            Plugin.LotIntegrity.CaptureAndAuditLotIntegrity(resolvedLotGuid);

            var zones = Plugin.ZoneRegistry.GetLotWallZones(resolvedLotGuid);
            if (lotData.Units.Count == 0)
            {
                // Inspect companies & LotType on this vanilla lot to bootstrap the right unit category.
                ulong firstCompanyGuid = 0;
                if (assetLot?.Data?.Companies != null)
                {
                    for (int i = 0; i < assetLot.Data.Companies.Length; i++)
                    {
                        if (assetLot.Data.Companies[i] != 0)
                        {
                            firstCompanyGuid = assetLot.Data.Companies[i];
                            break;
                        }
                    }
                }
                if (firstCompanyGuid == 0 && lotData.PreservedCompanyGuids != null && lotData.PreservedCompanyGuids.Count > 0)
                    firstCompanyGuid = lotData.PreservedCompanyGuids[0];

                ulong lotTypeGuid = assetLot?.Data?.LotTypeGUID ?? lotData.OriginalLotTypeGuid;
                var lotType = Plugin.MixedUse.GetLotType(lotTypeGuid);
                ulong defaultLotTypeGuid = 0;
                try { defaultLotTypeGuid = global::Settings.Get<Setting.LotTypes>()?.DefaultLotType ?? 0; } catch (Exception ex)
 {
     Plugin.LogVerbose("UnitOwnershipService", ex);
 }

                bool isResidentialLotType =
                    lotType == null ||
                    lotTypeGuid == 0 ||
                    (defaultLotTypeGuid != 0 && lotTypeGuid == defaultLotTypeGuid) ||
                    string.IsNullOrEmpty(lotType.DisplayName) ||
                    lotType.DisplayName.IndexOf("Residen", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    lotType.DisplayName.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    lotType.DisplayName.IndexOf("House", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    lotType.DisplayName.IndexOf("Empty", StringComparison.OrdinalIgnoreCase) >= 0;

                bool isNonResidentialLotType = !isResidentialLotType;

                PropertyUnit unit;
                if (firstCompanyGuid != 0)
                {
                    // Case 1: Lot hosts a Company / Workplace (rabbit-hole or open office/venue).
                    // Preserve commercial venue accessibility (e.g. Fine Dining at Chez Maurice) when the lot
                    // also has a non-residential LotTypeGUID; only mark IsOfficeOrCompany when it's a pure office/workplace.
                    string companyName = Plugin.LotIntegrity.GetCompanyDisplayName(firstCompanyGuid);
                    unit = new PropertyUnit
                    {
                        DisplayName = !string.IsNullOrWhiteSpace(companyName) ? companyName : Loc.T("commercial.type_office_company"),
                        Category = UnitCategory.Commercial,
                        IsOfficeOrCompany = !isNonResidentialLotType,
                        AssignedCompanyGuid = firstCompanyGuid,
                        CommercialLotTypeGuid = isNonResidentialLotType ? lotTypeGuid : 0UL,
                        OwnerHouseholdGuid = ownerHh,
                        Occupancy = ownerHh != 0 ? OccupancyStatus.OwnerOccupied : OccupancyStatus.Unassigned
                    };
                }
                else if (isNonResidentialLotType)
                {
                    // Case 2: Commercial / Public venue (shop, café, restaurant, gym, etc.).
                    string venueName = MixedUseLotService.GetLocalizedLotTypeName(lotType);
                    unit = new PropertyUnit
                    {
                        DisplayName = !string.IsNullOrWhiteSpace(venueName) ? venueName : lotType!.DisplayName,
                        Category = UnitCategory.Commercial,
                        IsOfficeOrCompany = false,
                        CommercialLotTypeGuid = lotTypeGuid,
                        OwnerHouseholdGuid = ownerHh,
                        Occupancy = ownerHh != 0 ? OccupancyStatus.OwnerOccupied : OccupancyStatus.Unassigned
                    };
                }
                else if (ownerHh != 0)
                {
                    // Case 3: Inhabited Residential lot (player or NPC family).
                    unit = new PropertyUnit
                    {
                        DisplayName = Loc.T("editor.default_unit_name", 1),
                        Category = UnitCategory.Residential,
                        OwnerHouseholdGuid = ownerHh,
                        Occupancy = OccupancyStatus.OwnerOccupied
                    };
                }
                else
                {
                    // Case 4: Vacant unowned residential lot.
                    unit = new PropertyUnit
                    {
                        DisplayName = Loc.T("editor.default_unit_name", 1),
                        Category = UnitCategory.Residential,
                        OwnerHouseholdGuid = 0,
                        Occupancy = OccupancyStatus.ForSale
                    };
                }

                foreach (var z in zones)
                {
                    if (!unit.ZoneInstanceIds.Contains(z.InstanceID))
                        unit.ZoneInstanceIds.Add(z.InstanceID);
                }

                lotData.Units.Add(unit);
                initialUnit = unit;

                // If a family lives in this residential lot, keep it as their Primary Home automatically.
                if (ownerHh != 0 && unit.Category == UnitCategory.Residential)
                {
                    var primaryHomes = Plugin.SaveService.CurrentState.PrimaryHomes;
                    bool shouldBindPrimary = !primaryHomes.TryGetValue(ownerHh, out var existingPrimary) ||
                        existingPrimary == null ||
                        existingPrimary.LotGuid == 0 ||
                        Plugin.ZoneRegistry.ResolveCanonicalLotGuid(existingPrimary.LotGuid) == resolvedLotGuid;

                    if (shouldBindPrimary)
                    {
                        primaryHomes[ownerHh] = new PrimaryHomeRef
                        {
                            LotGuid = resolvedLotGuid,
                            UnitId = unit.UnitId
                        };
                    }
                }

                Plugin.Log.LogInfo(
                    $"[Ownership] Smart-bootstrapped multi-property lot {resolvedLotGuid}: " +
                    $"unit='{unit.DisplayName}' ({unit.Category}, owner={unit.OwnerHouseholdGuid}, company={unit.AssignedCompanyGuid}, rooms={unit.ZoneInstanceIds.Count}).");
            }
            else
            {
                initialUnit = (ownerHh != 0
                    ? lotData.Units.FirstOrDefault(u => u.OwnerHouseholdGuid == ownerHh)
                    : null) ?? lotData.Units[0];
            }

            if (ownerHh != 0)
            {
                var hh = HouseholdManager.Instance?.GetHouseholdByGUID(ownerHh);
                if (hh != null)
                    EnsureLotInHouseholdOwnedList(hh, resolvedLotGuid);
            }

            Plugin.ZoneRegistry.RefreshLot(resolvedLotGuid);
            HouseholdManager.Instance?.RefreshPlayerLots();
            Plugin.SaveService.SaveCurrent();

            message = Loc.T("ownership.lot_split_enabled");
            return true;
        }

        /// <summary>
        /// Reverts a multi-property lot back to a single vanilla lot when the player owns 100% of all private units
        /// (and no Town-Op units exist). Terminates any active leases with full deposit refund first.
        /// </summary>
        public bool TryDisableMultiPropertyAndMergeLot(ulong lotGuid, ulong ownerHouseholdGuid, out string message)
        {
            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (!CanHouseholdManageFullLot(canonical, ownerHouseholdGuid))
            {
                message = Loc.T("ownership.must_own_all_units_to_unsplit");
                return false;
            }

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) || lotData == null)
            {
                message = Loc.T("ownership.lot_data_not_found");
                return false;
            }

            // Cleanly end any active leases (refunding security deposits and removing tenants' lot access).
            foreach (var unit in lotData.Units.ToList())
            {
                if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease != null && unit.Lease.TenantHouseholdGuid != 0)
                {
                    Plugin.Leases.TryEndLease(canonical, unit, relistForRent: false, forfeitDeposit: false, out _);
                }
            }

            lotData.Units.Clear();
            lotData.IsMultiPropertyEnabled = false;

            var hh = HouseholdManager.Instance?.GetHouseholdByGUID(ownerHouseholdGuid);
            if (hh != null)
                EnsureLotInHouseholdOwnedList(hh, canonical);

            Plugin.ZoneRegistry.RefreshLot(canonical);
            HouseholdManager.Instance?.RefreshPlayerLots();
            Plugin.SaveService.SaveCurrent();

            message = Loc.T("ownership.lot_merged_single");
            Plugin.Log.LogInfo($"[Ownership] {message} (lot {canonical})");
            return true;
        }

        /// <summary>
        /// Creates a new unit from gameplay UI enforcing ownership rules:
        /// - Full lot owners can create Common, Residential, or Commercial units.
        /// - Partial owners can only create Residential or Commercial sub-units (owned by themselves).
        /// </summary>
        public bool TryCreateUnitAsPlayer(
            ulong lotGuid,
            ulong playerHouseholdGuid,
            string displayName,
            UnitCategory category,
            CommonAccessScope commonAccess,
            out PropertyUnit? createdUnit,
            out string message)
        {
            createdUnit = null;
            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (canonical == 0 || playerHouseholdGuid == 0)
            {
                message = Loc.T("ownership.no_active_household_buy");
                return false;
            }

            bool fullOwner = CanHouseholdManageFullLot(canonical, playerHouseholdGuid);
            bool partialOwner = !fullOwner && DoesHouseholdOwnAnyUnitOnLot(canonical, playerHouseholdGuid);

            if (!fullOwner && !partialOwner)
            {
                message = Loc.T("divider.err_no_owned_units");
                return false;
            }

            if (category == UnitCategory.Common && !fullOwner)
            {
                message = Loc.T("divider.err_common_full_owner_only");
                return false;
            }

            var lotData = Plugin.SaveService.GetOrCreateLot(canonical);
            lotData.IsMultiPropertyEnabled = true;
            Plugin.LotIntegrity.CaptureAndAuditLotIntegrity(canonical);

            string finalName = string.IsNullOrWhiteSpace(displayName)
                ? UI.NativeUIStyles.GetDefaultUnitName(lotData, category)
                : displayName.Trim();

            var unit = new PropertyUnit
            {
                DisplayName = finalName,
                Category = category,
                CommonAccess = commonAccess,
                OwnerHouseholdGuid = category == UnitCategory.Common ? 0 : playerHouseholdGuid,
                Occupancy = category == UnitCategory.Common ? OccupancyStatus.Unassigned : OccupancyStatus.OwnerOccupied
            };

            lotData.Units.Add(unit);
            createdUnit = unit;
            Plugin.SaveService.SaveCurrent();

            message = Loc.T("editor.status_unit_created", unit.DisplayName, unit.Category.ToString());
            return true;
        }

        /// <summary>
        /// Deletes a unit from gameplay UI enforcing ownership rules:
        /// - Cannot delete Town-Op units, units owned by other households, or actively rented units.
        /// - Partial owners cannot delete Common areas, and any rooms in a deleted sub-unit return to another owned unit.
        /// </summary>
        public bool TryDeleteUnitAsPlayer(
            ulong lotGuid,
            PropertyUnit unitToDelete,
            ulong playerHouseholdGuid,
            out string message)
        {
            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) || lotData == null)
            {
                message = Loc.T("ownership.lot_data_not_found");
                return false;
            }

            if (unitToDelete.IsTownOperated())
            {
                message = Loc.T("ownership.town_op_cannot_modify");
                return false;
            }

            if (unitToDelete.Occupancy == OccupancyStatus.Rented && unitToDelete.Lease?.TenantHouseholdGuid != 0)
            {
                message = Loc.T("divider.err_cannot_delete_rented");
                return false;
            }

            bool fullOwner = CanHouseholdManageFullLot(canonical, playerHouseholdGuid);
            if (unitToDelete.Category == UnitCategory.Common)
            {
                if (!fullOwner)
                {
                    message = Loc.T("divider.err_common_full_owner_only");
                    return false;
                }
            }
            else
            {
                if (unitToDelete.OwnerHouseholdGuid != playerHouseholdGuid)
                {
                    message = Loc.T("divider.err_not_your_unit");
                    return false;
                }

                var otherOwnedUnits = lotData.Units
                    .Where(u => u.UnitId != unitToDelete.UnitId &&
                                u.Category != UnitCategory.Common &&
                                u.OwnerHouseholdGuid == playerHouseholdGuid &&
                                u.Occupancy != OccupancyStatus.Rented)
                    .ToList();

                if (!fullOwner && otherOwnedUnits.Count == 0 && unitToDelete.ZoneInstanceIds.Count > 0)
                {
                    message = Loc.T("divider.err_cannot_delete_last_owned_unit");
                    return false;
                }

                // Transfer rooms back to another owned unit so rooms never become orphaned in partial ownership.
                if (otherOwnedUnits.Count > 0 && unitToDelete.ZoneInstanceIds.Count > 0)
                {
                    var fallbackTarget = otherOwnedUnits[0];
                    foreach (int zId in unitToDelete.ZoneInstanceIds)
                    {
                        if (!fallbackTarget.ZoneInstanceIds.Contains(zId))
                            fallbackTarget.ZoneInstanceIds.Add(zId);
                    }
                }
            }

            lotData.Units.Remove(unitToDelete);
            Plugin.ZoneRegistry.RefreshLot(canonical);
            Plugin.SaveService.SaveCurrent();

            message = Loc.T("editor.status_unit_deleted", unitToDelete.DisplayName);
            return true;
        }

        /// <summary>
        /// Assigns or unassigns a room zone in gameplay UI enforcing ownership rules:
        /// - Full lot owners can reassign any room across non-rented units (and unassign rooms).
        /// - Partial owners can ONLY move rooms between two non-rented units that they personally own.
        /// </summary>
        public bool TryToggleZoneAssignmentAsPlayer(
            ulong lotGuid,
            PropertyUnit targetUnit,
            ZoneWallObject zone,
            ulong playerHouseholdGuid,
            out string message)
        {
            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) || lotData == null)
            {
                message = Loc.T("ownership.lot_data_not_found");
                return false;
            }

            if (targetUnit.IsTownOperated())
            {
                message = Loc.T("ownership.town_op_cannot_modify");
                return false;
            }

            if (targetUnit.Occupancy == OccupancyStatus.Rented && targetUnit.Lease?.TenantHouseholdGuid != 0)
            {
                message = Loc.T("divider.err_cannot_edit_rented_rooms");
                return false;
            }

            bool fullOwner = CanHouseholdManageFullLot(canonical, playerHouseholdGuid);
            if (!fullOwner)
            {
                if (targetUnit.Category == UnitCategory.Common || targetUnit.OwnerHouseholdGuid != playerHouseholdGuid)
                {
                    message = Loc.T("divider.err_not_your_unit");
                    return false;
                }
            }

            var currentOwnerUnit = lotData.FindUnitByZoneId(zone.InstanceID);
            if (currentOwnerUnit != null)
            {
                if (currentOwnerUnit.IsTownOperated())
                {
                    message = Loc.T("ownership.town_op_cannot_modify");
                    return false;
                }

                if (currentOwnerUnit.Occupancy == OccupancyStatus.Rented && currentOwnerUnit.Lease?.TenantHouseholdGuid != 0)
                {
                    message = Loc.T("divider.err_cannot_edit_rented_rooms");
                    return false;
                }

                if (!fullOwner && (currentOwnerUnit.Category == UnitCategory.Common || currentOwnerUnit.OwnerHouseholdGuid != playerHouseholdGuid))
                {
                    message = Loc.T("divider.err_room_belongs_to_other");
                    return false;
                }
            }
            else if (!fullOwner)
            {
                // Unassigned rooms on a partially owned lot cannot be claimed for free by a partial owner.
                message = Loc.T("divider.err_room_belongs_to_other");
                return false;
            }

            if (currentOwnerUnit != null && currentOwnerUnit.UnitId == targetUnit.UnitId)
            {
                if (!fullOwner)
                {
                    message = Loc.T("divider.err_partial_must_assign_to_other_owned");
                    return false;
                }

                Plugin.ZoneRegistry.UnassignZone(lotData, zone.InstanceID);
                Plugin.SaveService.SaveCurrent();
                message = Loc.T("editor.status_room_unassigned", zone.InstanceID);
                return true;
            }

            Plugin.ZoneRegistry.AssignZoneToUnit(lotData, targetUnit, zone);
            Plugin.SaveService.SaveCurrent();
            message = Loc.T("editor.status_room_assigned", zone.InstanceID, targetUnit.DisplayName);
            return true;
        }

        public List<ulong> GetControllingHouseholdsOnLot(ulong lotGuid)
        {
            var result = new List<ulong>();
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out var lotData) ||
                !lotData.IsMultiPropertyEnabled)
            {
                return result;
            }

            foreach (var unit in lotData.Units)
            {
                ulong controller = unit.GetEffectiveControllerHouseholdGuid();
                if (controller != 0 && !result.Contains(controller))
                    result.Add(controller);
            }

            return result;
        }

        public string GetHouseholdDisplayName(ulong householdGuid)
        {
            if (householdGuid == 0)
                return Loc.T("ownership.unowned_for_sale");

            var hh = HouseholdManager.Instance?.GetHouseholdByGUID(householdGuid);
            string? name = hh?.Data?.GetHouseholdName();
            return string.IsNullOrWhiteSpace(name) ? Loc.T("ownership.household_fallback", householdGuid) : name;
        }

        public bool IsPlayableHousehold(ulong householdGuid)
        {
            if (householdGuid == 0 || HouseholdManager.Instance == null)
                return false;

            var hh = HouseholdManager.Instance.GetHouseholdByGUID(householdGuid);
            return hh?.Data?.Characters != null && hh.Data.Characters.Count > 0;
        }

        /// <summary>
        /// Switches the active player household to <paramref name="targetHouseholdGuid"/> living on/owning
        /// a unit in <paramref name="lotGuid"/>, mirroring vanilla UILotInfo.ChangeHouseholdAndPlayWithLotClicked
        /// while overriding LotPerimeterZoneObject.HouseholdOwnerGUID for the specific target household.
        /// </summary>
        public bool TrySwitchToHouseholdOnLot(ulong lotGuid, ulong targetHouseholdGuid, UILotInfo? lotInfo, out string message)
        {
            var hhMgr = HouseholdManager.Instance;
            var lotMgr = LotManager.Instance;
            if (targetHouseholdGuid == 0 || hhMgr == null || lotMgr == null)
            {
                message = Loc.T("lot_info.switch_lot_unavailable");
                return false;
            }

            if (lotInfo != null && lotInfo.HasLotLoadingRequests())
            {
                message = Loc.T("lot_info.switch_loading");
                return false;
            }

            if (hhMgr.CurrentHouseholdGUID == targetHouseholdGuid)
            {
                message = Loc.T("lot_info.switch_already_active");
                return false;
            }

            var targetHh = hhMgr.GetHouseholdByGUID(targetHouseholdGuid);
            if (targetHh?.Data?.Characters == null || targetHh.Data.Characters.Count == 0)
            {
                message = Loc.T("lot_info.switch_not_playable");
                return false;
            }

            ulong canonicalLotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            ulong liveAssetGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalLotGuid);

            LotPerimeterZoneObject? perim = null;
            if (lotInfo != null)
            {
                ulong rawInfoGuid = lotInfo.GetLotGUID();
                if (rawInfoGuid != 0)
                    perim = ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(rawInfoGuid);
            }
            if (perim == null && liveAssetGuid != 0)
                perim = ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(liveAssetGuid);
            if (perim == null && canonicalLotGuid != 0)
                perim = ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(canonicalLotGuid);

            if (perim == null)
            {
                message = Loc.T("lot_info.switch_lot_unavailable");
                return false;
            }

            // Ensure target household's OwnedLots includes this lot so ChangeHousehold loads it as a real lot.
            EnsureLotInHouseholdOwnedList(targetHh, canonicalLotGuid != 0 ? canonicalLotGuid : lotGuid);
            SyncPrimaryHomeToOwnedLotsOrder(targetHouseholdGuid);

            try
            {
                if (hhMgr.HasCurrentHousehold && hhMgr.CurrentHousehold?.IsTemporaryHousehold == true)
                {
                    hhMgr.DiscardHousehold();
                }

                Patches.OwnershipAndPrivacyPatches.SetForcedLotPerimeterOwnerGuid(targetHouseholdGuid);
                try
                {
                    lotMgr.ChangeHousehold(perim);
                }
                finally
                {
                    Patches.OwnershipAndPrivacyPatches.SetForcedLotPerimeterOwnerGuid(0);
                }

                Patches.OwnershipAndPrivacyPatches.InvalidateOwnedLotsSync();
                hhMgr.RefreshPlayerLots();
                Patches.OwnershipAndPrivacyPatches.EnsureCurrentHouseholdOwnedLotsSynced();
                RoomVisibilityService.Instance?.MarkDirty();

                UI.PropertyManagementModal.Instance?.Close();
                if (lotInfo != null && lotInfo.IsVisible)
                    lotInfo.Hide();

                if (global::UI.Instance != null)
                {
                    var uiNewHh = global::UI.GetOrNull<UINewHousehold>(0, false);
                    if (uiNewHh != null && uiNewHh.IsVisible)
                        uiNewHh.Hide();
                }

                string hhName = GetHouseholdDisplayName(targetHouseholdGuid);
                message = Loc.T("lot_info.switched_household", hhName);
                Plugin.Log.LogInfo($"[Ownership] Switched active household to '{hhName}' ({targetHouseholdGuid}) on lot {canonicalLotGuid}.");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[Ownership] Failed to switch household to {targetHouseholdGuid} on lot {lotGuid}: {ex}");
                message = Loc.T("lot_info.switch_lot_unavailable");
                return false;
            }
        }

        internal void CreditHouseholdPublic(ulong householdGuid, int amount) => CreditHousehold(householdGuid, amount);

        internal void EnsureLotInHouseholdOwnedListPublic(AssetHousehold household, ulong lotGuid) =>
            EnsureLotInHouseholdOwnedList(household, lotGuid);

        internal void CleanupLotOwnershipIfNoUnitsRemainPublic(ulong lotGuid, ulong householdGuid) =>
            CleanupLotOwnershipIfNoUnitsRemain(lotGuid, householdGuid);

        private static void CreditHousehold(ulong householdGuid, int amount)
        {
            if (amount <= 0 || HouseholdManager.Instance == null)
                return;

            if (householdGuid == HouseholdManager.Instance.CurrentHouseholdGUID)
            {
                MoneyManager.Instance?.ChangeMoney(amount, 0, nameof(CreditHousehold), string.Empty, 0, true);
                return;
            }

            var hh = HouseholdManager.Instance.GetHouseholdByGUID(householdGuid);
            if (hh?.Data != null)
            {
                hh.Data.Money += amount;
                hh.IsSaveDirty = true;
            }
        }

        private static void EnsureLotInHouseholdOwnedList(AssetHousehold household, ulong lotGuid)
        {
            if (household.Data == null)
                return;

            household.Data.OwnedLots ??= new List<ulong>();
            // Only sanitize the active player household's OwnedLots; NPC households can legitimately
            // hold unmaterialized premade LotPerimeterZoneObject slot GUIDs in OwnedLots.
            if (HouseholdManager.Instance != null && household.GUID == HouseholdManager.Instance.CurrentHouseholdGUID)
            {
                ZoneRegistryService.SanitizeHouseholdOwnedLots(household.Data.OwnedLots);
            }

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            ulong liveAsset = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonical);
            ulong targetGuid = ZoneRegistryService.IsValidAssetLotGuid(liveAsset) ? liveAsset : canonical;

            if (ZoneRegistryService.IsValidAssetLotGuid(targetGuid) &&
                !household.Data.OwnedLots.Contains(targetGuid))
            {
                household.Data.OwnedLots.Add(targetGuid);
                household.IsSaveDirty = true;
            }
        }

        private void CleanupLotOwnershipIfNoUnitsRemain(ulong lotGuid, ulong householdGuid)
        {
            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (DoesHouseholdControlAnyUnitOnLot(canonical, householdGuid))
                return;

            ulong liveAsset = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonical);
            var hh = HouseholdManager.Instance?.GetHouseholdByGUID(householdGuid);
            if (hh?.Data?.OwnedLots != null)
            {
                if (HouseholdManager.Instance != null && householdGuid == HouseholdManager.Instance.CurrentHouseholdGUID)
                {
                    ZoneRegistryService.SanitizeHouseholdOwnedLots(hh.Data.OwnedLots);
                }

                bool removed = hh.Data.OwnedLots.Remove(canonical);
                if (liveAsset != 0)
                    removed |= hh.Data.OwnedLots.Remove(liveAsset);
                if (removed)
                    hh.IsSaveDirty = true;
            }
        }
    }
}
