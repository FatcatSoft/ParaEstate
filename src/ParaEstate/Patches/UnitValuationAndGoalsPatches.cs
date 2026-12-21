using System;
using System.Collections.Generic;
using ParaEstate.Services;
using UnityEngine;

namespace ParaEstate.Patches
{
    /// <summary>
    /// Harmony patches for Paralives ContextEvaluators that evaluate lot value, bills,
    /// owned items, and lot item states.
    ///
    /// Vanilla Paralives assumes 1 household == 1 entire lot, so evaluators like
    /// CharacterOwnsLotOfValueEvaluator ("Own a house worth ₱40000"),
    /// TotalValueOfItemsWithTagEvaluator ("Own ₱1000 worth of decorative items"),
    /// LotValueScoreMultiplierEvaluator (bills/taxes), and Has*ItemsInLot* scan the
    /// entire building across all apartments and commercial units.
    ///
    /// Every prefix fast-paths back to vanilla (returns true) when no multi-property
    /// lot is involved, guaranteeing zero behavior change on standard single-family lots.
    /// </summary>
    internal static class UnitValuationAndGoalsPatches
    {
        private static bool HasAnyMultiPropertyLot(IReadOnlyList<ulong>? lotGuids)
        {
            if (lotGuids == null || lotGuids.Count == 0)
                return false;

            for (int i = 0; i < lotGuids.Count; i++)
            {
                if (Plugin.AccessControl.IsMultiPropertyLot(lotGuids[i], out _))
                    return true;
            }

            return false;
        }

        private static bool HasAnyMultiPropertyLot(IReadOnlyList<AssetLot>? lots)
        {
            if (lots == null || lots.Count == 0)
                return false;

            for (int i = 0; i < lots.Count; i++)
            {
                var lot = lots[i];
                if (lot != null && Plugin.AccessControl.IsMultiPropertyLot(lot.GUID, out _))
                    return true;
            }

            return false;
        }

        private static ulong ResolveHouseholdGuid(ContextData data)
        {
            if (data.HouseholdGUID != 0)
                return data.HouseholdGUID;

            if (data.CharacterGUID != 0)
            {
                var ch = CharacterManager.Instance?.GetCharacterByGUID(data.CharacterGUID)
                         ?? AssetManager.Instance?.GetCharacter(data.CharacterGUID);
                if (ch != null)
                {
                    ulong hh = AccessControlService.GetCharacterHouseholdGuid(ch);
                    if (hh != 0)
                        return hh;
                }
            }

            return HouseholdManager.Instance != null ? HouseholdManager.Instance.CurrentHouseholdGUID : 0;
        }

        /// <summary>
        /// Prefix on CharacterOwnsLotOfValueEvaluator.EvaluateSince (also called by Evaluate):
        /// Evaluates "Own a house worth X" using only the value of units OWNED (not rented)
        /// by the character's household on multi-property lots.
        /// </summary>
        internal static bool OnCharacterOwnsLotOfValueEvaluateSince(
            ContextRequirement requirement,
            ContextData data,
            ref (bool, double) __result)
        {
            try
            {
                if (AssetManager.Instance == null || HouseholdManager.Instance == null || LotManager.Instance == null)
                    return true;

                var character = AssetManager.Instance.GetCharacter(data.CharacterGUID);
                if (character == null)
                    return true;

                var ownedLots = HouseholdManager.Instance.GetOwnedLotsOfCharacterHousehold(character);
                if (!HasAnyMultiPropertyLot(ownedLots))
                    return true;

                ulong hhGuid = AccessControlService.GetCharacterHouseholdGuid(character);
                float maxVal = -1f;
                float bestProgress = 0f;

                for (int i = 0; i < ownedLots!.Count; i++)
                {
                    ulong lotGuid = ownedLots[i];
                    int lotVal;
                    if (Plugin.AccessControl.TryGetHouseholdLotPropertyValue(lotGuid, hhGuid, ownedOnly: true, out int unitVal))
                        lotVal = unitVal;
                    else
                        lotVal = LotManager.Instance.GetLotValue(lotGuid, false);

                    if (lotVal > maxVal)
                    {
                        maxVal = lotVal;
                        bestProgress = requirement.Value > 0f ? lotVal / requirement.Value : 0f;
                    }

                    if (ComparaisonService.Compare(requirement.Rule, lotVal, requirement.Value))
                    {
                        __result = (true, 1.0);
                        return false;
                    }
                }

                __result = (false, bestProgress);
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        /// <summary>
        /// Prefix on LotValueScoreMultiplierEvaluator.EvaluateFloat (used by BillManager.InvoiceBill):
        /// Calculates property-value-based bills using the value of the household's controlled units
        /// on a multi-property lot instead of the entire building value.
        /// </summary>
        internal static bool OnLotValueScoreMultiplierEvaluateFloat(
            ContextRequirement requirement,
            ContextData data,
            ref float __result)
        {
            try
            {
                if (data.LotGUID == 0 || !Plugin.AccessControl.IsMultiPropertyLot(data.LotGUID, out _))
                    return true;

                ulong hhGuid = ResolveHouseholdGuid(data);
                if (Plugin.AccessControl.TryGetHouseholdLotPropertyValue(data.LotGUID, hhGuid, ownedOnly: false, out int unitVal))
                {
                    __result = unitVal * requirement.Score;
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        /// <summary>
        /// Prefix on TotalValueOfItemsWithTagEvaluator.Evaluate:
        /// Evaluates "Own X worth of decorative/tagged items" counting only items inside
        /// units controlled by the character's household on multi-property lots.
        /// </summary>
        internal static bool OnTotalValueOfItemsWithTagEvaluate(
            ContextRequirement requirement,
            ContextData data,
            ref bool __result)
        {
            try
            {
                if (CharacterManager.Instance == null || HouseholdManager.Instance == null || ItemManager.Instance == null)
                    return true;

                var character = CharacterManager.Instance.GetCharacterByGUID(data.CharacterGUID);
                if (character == null)
                    return true;

                var ownedLots = HouseholdManager.Instance.GetOwnedLotsOfCharacterHousehold(character);
                if (!HasAnyMultiPropertyLot(ownedLots))
                    return true;

                var itemsSetting = global::Settings.Get<Setting.Items>();
                var tagsSetting = global::Settings.Get<Setting.BuildModeCatalogTags>();
                if (itemsSetting == null || tagsSetting == null)
                    return true;

                ulong hhGuid = AccessControlService.GetCharacterHouseholdGuid(character);
                float totalValue = 0f;

                for (int i = 0; i < ownedLots!.Count; i++)
                {
                    ulong lotGuid = ownedLots[i];
                    var items = ItemManager.Instance.GetLotItems(lotGuid);
                    if (items == null)
                        continue;

                    for (int j = 0; j < items.Count; j++)
                    {
                        var item = items[j];
                        if (item == null)
                            continue;

                        if (!Plugin.AccessControl.DoesItemBelongToHouseholdOnMultiPropertyLot(item, lotGuid, hhGuid))
                            continue;

                        var catItem = itemsSetting.GetItemByGUID(item.CatalogueGUID);
                        if (catItem?.Tag == null)
                            continue;

                        bool hasTag = false;
                        for (int t = 0; t < catItem.Tag.Length; t++)
                        {
                            if (tagsSetting.IsTagOrChildOfTag((ulong)catItem.Tag[t], requirement.CatalogueItemTag, false))
                            {
                                hasTag = true;
                                break;
                            }
                        }

                        if (hasTag)
                            totalValue += item.GetPrice();
                    }
                }

                __result = ComparaisonService.Compare(requirement.Rule, totalValue, requirement.Value);
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        private static bool TryEvaluateNumberOfItemsInLotWithValue(
            ContextRequirement requirement,
            out bool matched,
            out double progress)
        {
            matched = false;
            progress = 0.0;

            if (HouseholdManager.Instance == null || !HouseholdManager.Instance.HasCurrentHousehold || LotManager.Instance == null)
                return false;

            var hh = HouseholdManager.Instance.CurrentHousehold;
            var ownedLots = hh?.Data?.OwnedLots;
            if (!HasAnyMultiPropertyLot(ownedLots))
                return false;

            ulong hhGuid = hh!.GUID;
            int count = 0;

            for (int i = 0; i < ownedLots!.Count; i++)
            {
                ulong lotGuid = ownedLots[i];
                var lot = LotManager.Instance.GetLotByGUID(lotGuid);
                if (lot?.LotItems == null)
                    continue;

                for (int j = 0; j < lot.LotItems.Count; j++)
                {
                    var item = lot.LotItems[j];
                    if (item == null)
                        continue;

                    if (!Plugin.AccessControl.DoesItemBelongToHouseholdOnMultiPropertyLot(item, lotGuid, hhGuid))
                        continue;

                    if (ComparaisonService.Compare(requirement.Rule, item.GetPrice(), requirement.Value))
                        count++;
                }
            }

            matched = ComparaisonService.Compare(requirement.NumberOfItemsRule, count, requirement.NumberOfItemsValue);
            progress = matched
                ? 1.0
                : (requirement.NumberOfItemsValue > 0f ? Math.Min(1.0, count / (double)requirement.NumberOfItemsValue) : 0.0);
            return true;
        }

        internal static bool OnHasANumberOfItemsInLotWithValueEvaluate(
            ContextRequirement requirement,
            ref bool __result)
        {
            try
            {
                if (!TryEvaluateNumberOfItemsInLotWithValue(requirement, out bool matched, out _))
                    return true;

                __result = matched;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        internal static bool OnHasANumberOfItemsInLotWithValueEvaluateSince(
            ContextRequirement requirement,
            ref (bool, double) __result)
        {
            try
            {
                if (!TryEvaluateNumberOfItemsInLotWithValue(requirement, out bool matched, out double progress))
                    return true;

                __result = (matched, progress);
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        /// <summary>
        /// Prefix on HasANumberOfItemsInLotEvaluator.EvaluateSince (also called by Evaluate):
        /// Counts items matching CatalogueItemTag or CatalogueItem only within units controlled
        /// by the current household on multi-property lots.
        /// </summary>
        internal static bool OnHasANumberOfItemsInLotEvaluateSince(
            ContextRequirement requirement,
            ref (bool, double) __result)
        {
            try
            {
                if (HouseholdManager.Instance == null)
                    return true;

                var lots = HouseholdManager.Instance.CurrentPlayerHouseholdLots;
                if (!HasAnyMultiPropertyLot(lots))
                    return true;

                ulong hhGuid = HouseholdManager.Instance.CurrentHouseholdGUID;
                int count = 0;

                for (int i = 0; i < lots!.Count; i++)
                {
                    var lot = lots[i];
                    if (lot == null)
                        continue;

                    if (requirement.CatalogueItemTag != 0)
                    {
                        if (lot.ItemsByTag != null && lot.ItemsByTag.TryGetValue(requirement.CatalogueItemTag, out var taggedItems) && taggedItems != null)
                        {
                            for (int j = 0; j < taggedItems.Count; j++)
                            {
                                var item = taggedItems[j];
                                if (item != null && Plugin.AccessControl.DoesItemBelongToHouseholdOnMultiPropertyLot(item, lot.GUID, hhGuid))
                                    count++;
                            }
                        }
                    }
                    else if (requirement.CatalogueItem != 0 && lot.LotItems != null)
                    {
                        for (int j = 0; j < lot.LotItems.Count; j++)
                        {
                            var item = lot.LotItems[j];
                            if (item != null &&
                                item.isActiveAndEnabled &&
                                item.CatalogueGUID == requirement.CatalogueItem &&
                                Plugin.AccessControl.DoesItemBelongToHouseholdOnMultiPropertyLot(item, lot.GUID, hhGuid))
                            {
                                count++;
                            }
                        }
                    }
                }

                bool matched = ComparaisonService.Compare(requirement.Rule, count, requirement.Value);
                double progress = matched
                    ? 1.0
                    : (requirement.Value > 0f ? Math.Min(1.0, count / (double)requirement.Value) : 0.0);
                __result = (matched, progress);
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        /// <summary>
        /// Prefix on HasItemInLotsEvaluator.Evaluate:
        /// Checks whether an active item of CatalogueItem exists inside the household's units on multi-property lots.
        /// </summary>
        internal static bool OnHasItemInLotsEvaluate(
            ContextRequirement requirement,
            ContextData data,
            ref bool __result)
        {
            try
            {
                var lots = new List<AssetLot>();
                if (requirement.CheckContextDataLots && LotManager.Instance != null && data.LotGUID != 0)
                {
                    var ctxLot = LotManager.Instance.GetLotByGUID(data.LotGUID);
                    if (ctxLot != null)
                        lots.Add(ctxLot);
                }

                if (requirement.CheckCurrentHouseholdLots && HouseholdManager.Instance?.CurrentPlayerHouseholdLots != null)
                    lots.AddRange(HouseholdManager.Instance.CurrentPlayerHouseholdLots);

                if (!HasAnyMultiPropertyLot(lots))
                    return true;

                ulong hhGuid = ResolveHouseholdGuid(data);
                for (int i = 0; i < lots.Count; i++)
                {
                    var lot = lots[i];
                    if (lot?.LotItems == null)
                        continue;

                    for (int j = 0; j < lot.LotItems.Count; j++)
                    {
                        var item = lot.LotItems[j];
                        if (item != null &&
                            item.isActiveAndEnabled &&
                            item.CatalogueGUID == requirement.CatalogueItem &&
                            Plugin.AccessControl.DoesItemBelongToHouseholdOnMultiPropertyLot(item, lot.GUID, hhGuid))
                        {
                            __result = true;
                            return false;
                        }
                    }
                }

                __result = false;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        /// <summary>
        /// Prefix on HasItemWithTagInLotsEvaluator.Evaluate:
        /// Checks whether an active item with CatalogueItemTag exists inside the household's units on multi-property lots.
        /// </summary>
        internal static bool OnHasItemWithTagInLotsEvaluate(
            ContextRequirement requirement,
            ref bool __result)
        {
            try
            {
                if (HouseholdManager.Instance == null || !HouseholdManager.Instance.HasCurrentHousehold || LotManager.Instance == null)
                    return true;

                var hh = HouseholdManager.Instance.CurrentHousehold;
                var ownedLots = hh?.Data?.OwnedLots;
                if (!HasAnyMultiPropertyLot(ownedLots))
                    return true;

                ulong hhGuid = hh!.GUID;
                for (int i = 0; i < ownedLots!.Count; i++)
                {
                    ulong lotGuid = ownedLots[i];
                    var lot = LotManager.Instance.GetLotByGUID(lotGuid);
                    if (lot?.ItemsByTag == null || !lot.ItemsByTag.TryGetValue(requirement.CatalogueItemTag, out var items) || items == null)
                        continue;

                    for (int j = 0; j < items.Count; j++)
                    {
                        var item = items[j];
                        if (item != null &&
                            item.isActiveAndEnabled &&
                            Plugin.AccessControl.DoesItemBelongToHouseholdOnMultiPropertyLot(item, lotGuid, hhGuid))
                        {
                            __result = true;
                            return false;
                        }
                    }
                }

                __result = false;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        private static bool TryEvaluateHasItemsInLotsMadeBySelf(
            ContextRequirement requirement,
            ContextData data,
            out bool matched,
            out double progress)
        {
            matched = false;
            progress = 0.0;

            if (ItemManager.Instance == null || HouseholdManager.Instance == null)
                return false;

            var playerLots = HouseholdManager.Instance.CurrentPlayerHouseholdLots;
            if (!HasAnyMultiPropertyLot(playerLots))
                return false;

            ulong hhGuid = ResolveHouseholdGuid(data);
            var items = ItemManager.Instance.GetItemsInOwnLots();
            int count = 0;

            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (item == null || item.gameObject == null || !item.gameObject.activeInHierarchy)
                        continue;

                    if (item.CreatorGUID != data.CharacterGUID)
                        continue;

                    if (requirement.CatalogueItem != 0 && item.CatalogueGUID != requirement.CatalogueItem)
                        continue;

                    if (!Plugin.AccessControl.DoesItemBelongToHouseholdOnMultiPropertyLot(item, item.LotPlacedOnGUID, hhGuid))
                        continue;

                    count++;
                }
            }

            matched = ComparaisonService.Compare(requirement.Rule, count, requirement.Value);
            progress = matched
                ? 1.0
                : (requirement.Value > 0f ? Math.Min(1.0, count / (double)requirement.Value) : 0.0);
            return true;
        }

        internal static bool OnHasItemsInLotsMadeBySelfEvaluate(
            ContextRequirement requirement,
            ContextData data,
            ref bool __result)
        {
            try
            {
                if (!TryEvaluateHasItemsInLotsMadeBySelf(requirement, data, out bool matched, out _))
                    return true;

                __result = matched;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        internal static bool OnHasItemsInLotsMadeBySelfEvaluateSince(
            ContextRequirement requirement,
            ContextData data,
            ref (bool, double) __result)
        {
            try
            {
                if (!TryEvaluateHasItemsInLotsMadeBySelf(requirement, data, out bool matched, out double progress))
                    return true;

                __result = (matched, progress);
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        /// <summary>
        /// Prefix on LotHasBrokenItemOfTagEvaluator.Evaluate:
        /// Prevents characters from reacting to broken items in other tenants' apartments on the same lot.
        /// </summary>
        internal static bool OnLotHasBrokenItemOfTagEvaluate(
            ContextRequirement requirement,
            ContextData data,
            ref bool __result)
        {
            try
            {
                if (AssetManager.Instance == null || LotManager.Instance == null)
                    return true;

                var character = AssetManager.Instance.GetCharacter(data.CharacterGUID);
                var perimeter = character?.Data?.OnLotPerimeterZone;
                if (character == null || perimeter == null)
                    return true;

                ulong lotGuid = perimeter.RealLotGUID;
                if (!Plugin.AccessControl.IsMultiPropertyLot(lotGuid, out _))
                    return true;

                var lot = LotManager.Instance.GetLotByGUID(lotGuid);
                if (lot?.ItemsByTag != null && lot.ItemsByTag.TryGetValue(requirement.CatalogueItemTag, out var items) && items != null)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        if (item != null &&
                            item.IsBroken &&
                            Plugin.AccessControl.DoesItemBelongToCharacterScopeOnMultiPropertyLot(item, lotGuid, character))
                        {
                            __result = true;
                            return false;
                        }
                    }
                }

                __result = false;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        /// <summary>
        /// Prefix on LotHasItemWithStateEvaluator.Evaluate:
        /// Scopes item-state checks (e.g. dirty/broken count) to the character's unit scope on multi-property lots.
        /// </summary>
        internal static bool OnLotHasItemWithStateEvaluate(
            ContextRequirement requirement,
            ContextData data,
            ref bool __result)
        {
            try
            {
                if (AssetManager.Instance == null || LotManager.Instance == null)
                    return true;

                var character = AssetManager.Instance.GetCharacter(data.CharacterGUID);
                var perimeter = character?.Data?.OnLotPerimeterZone;
                if (character == null || perimeter == null)
                    return true;

                ulong lotGuid = perimeter.RealLotGUID;
                if (!Plugin.AccessControl.IsMultiPropertyLot(lotGuid, out _))
                    return true;

                var lot = LotManager.Instance.GetLotByGUID(lotGuid);
                List<ItemObjectRoot>? items = null;
                if (lot != null)
                {
                    if (requirement.CatalogueItemTag != 0)
                        lot.ItemsByTag?.TryGetValue(requirement.CatalogueItemTag, out items);
                    else
                        items = lot.LotItems;
                }

                int count = 0;
                if (items != null)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        if (item == null || item.StateValues == null)
                            continue;

                        if (!Plugin.AccessControl.DoesItemBelongToCharacterScopeOnMultiPropertyLot(item, lotGuid, character))
                            continue;

                        if (item.StateValues.TryGetValue(requirement.ItemState, out float stateVal) &&
                            ComparaisonService.Compare(requirement.Rule, stateVal, requirement.Value))
                        {
                            count++;
                        }
                    }
                }

                __result = ComparaisonService.Compare(requirement.NumberOfItemsRule, count, requirement.NumberOfItemsValue);
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        /// <summary>
        /// Prefix on LotHasItemOfTagWithStateEvaluator.Evaluate:
        /// Scopes tagged item-state checks to the character's unit scope on multi-property lots.
        /// </summary>
        internal static bool OnLotHasItemOfTagWithStateEvaluate(
            ContextRequirement requirement,
            ContextData data,
            ref bool __result)
        {
            try
            {
                if (AssetManager.Instance == null || LotManager.Instance == null)
                    return true;

                var character = AssetManager.Instance.GetCharacter(data.CharacterGUID);
                var perimeter = character?.Data?.OnLotPerimeterZone;
                if (character == null || perimeter == null)
                    return true;

                ulong lotGuid = perimeter.RealLotGUID;
                if (!Plugin.AccessControl.IsMultiPropertyLot(lotGuid, out _))
                    return true;

                var lot = LotManager.Instance.GetLotByGUID(lotGuid);
                if (lot?.ItemsByTag != null && lot.ItemsByTag.TryGetValue(requirement.CatalogueItemTag, out var items) && items != null)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        if (item == null || item.StateValues == null)
                            continue;

                        if (!Plugin.AccessControl.DoesItemBelongToCharacterScopeOnMultiPropertyLot(item, lotGuid, character))
                            continue;

                        if (item.StateValues.TryGetValue(requirement.ItemState, out float stateVal) &&
                            ComparaisonService.Compare(requirement.Rule, stateVal, requirement.Value))
                        {
                            __result = true;
                            return false;
                        }
                    }
                }

                __result = false;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }

        /// <summary>
        /// Prefix on LotHasAtLeastOneItemOnFireEvaluator.Evaluate:
        /// On multi-property lots, only reports fire if at least one burning item is inside
        /// the household's controlled units (or the character's current unit).
        /// </summary>
        internal static bool OnLotHasAtLeastOneItemOnFireEvaluate(
            ContextRequirement requirement,
            ContextData data,
            ref bool __result)
        {
            try
            {
                var lots = new List<AssetLot>();
                if (requirement.CheckCurrentHouseholdLots &&
                    HouseholdManager.Instance != null &&
                    HouseholdManager.Instance.HasCurrentHousehold &&
                    HouseholdManager.Instance.CurrentPlayerHouseholdLots != null)
                {
                    lots.AddRange(HouseholdManager.Instance.CurrentPlayerHouseholdLots);
                }

                if (requirement.CheckContextDataLots && AssetManager.Instance != null && data.LotGUID != 0)
                {
                    if (AssetManager.Instance.GetAsset(data.LotGUID) is AssetLot ctxLot)
                        lots.Add(ctxLot);
                }

                if (!HasAnyMultiPropertyLot(lots))
                    return true;

                ulong hhGuid = ResolveHouseholdGuid(data);
                AssetCharacter? character = data.CharacterGUID != 0
                    ? (CharacterManager.Instance?.GetCharacterByGUID(data.CharacterGUID)
                       ?? AssetManager.Instance?.GetCharacter(data.CharacterGUID))
                    : null;

                for (int i = 0; i < lots.Count; i++)
                {
                    var lot = lots[i];
                    if (lot?.ItemInstanceOnFire == null || lot.ItemInstanceOnFire.Count == 0)
                        continue;

                    if (!Plugin.AccessControl.IsMultiPropertyLot(lot.GUID, out _))
                    {
                        __result = true;
                        return false;
                    }

                    foreach (int itemInstanceId in lot.ItemInstanceOnFire.Keys)
                    {
                        if (lot.LoadedItems == null || !lot.LoadedItems.TryGetValue(itemInstanceId, out var fireItem) || fireItem == null)
                            continue;

                        bool inScope = character != null
                            ? Plugin.AccessControl.DoesItemBelongToCharacterScopeOnMultiPropertyLot(fireItem, lot.GUID, character)
                            : Plugin.AccessControl.DoesItemBelongToHouseholdOnMultiPropertyLot(fireItem, lot.GUID, hhGuid);

                        if (inScope)
                        {
                            __result = true;
                            return false;
                        }
                    }
                }

                __result = false;
                return false;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("UnitValuationAndGoalsPatches", ex);
                return true;
            }
        }
    }
}
