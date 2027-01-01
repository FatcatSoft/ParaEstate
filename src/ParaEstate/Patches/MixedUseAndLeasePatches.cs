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

            var item = ResolveContextItem(data);
            if (item == null)
                return;

            // 1. Wall-mounted items and doors (e.g. Pharmacy / Shop front doors, wall kiosks, signs):
            //    FloorPlacedOn is null for wall items, so resolve via WallSectionPlacedOn + TryGetWallSides.
            if (!item.IsCeilingItem && item.FloorPlacedOn == null && item.WallSectionPlacedOn?.Wall != null)
            {
                var wall = item.WallSectionPlacedOn.Wall;
                ulong wallLotGuid = wall.LotPlacedOnGUID;
                if (wallLotGuid == 0)
                    return;

                ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(wallLotGuid);
                if (!Plugin.ZoneRegistry.TryGetWallSides(canonical, wall.InstanceID, out var sides) || sides == null)
                    return;

                if (item.GetComponentInChildren<ItemObjectDoor>() != null)
                {
                    ulong ltA = 0;
                    ulong ltB = 0;
                    bool hasA = sides.ZoneOnSideA.HasValue &&
                                Plugin.MixedUse.TryGetZoneCommercialLotType(canonical, sides.ZoneOnSideA.Value, out ltA);
                    bool hasB = sides.ZoneOnSideB.HasValue &&
                                Plugin.MixedUse.TryGetZoneCommercialLotType(canonical, sides.ZoneOnSideB.Value, out ltB);

                    if (hasA || hasB)
                    {
                        bool matches = (hasA && ltA == requirement.LotType) || (hasB && ltB == requirement.LotType);
                        __result = requirement.IsLotTypeForbidden ? !matches : matches;
                    }
                    return;
                }

                int? mountedZoneId = item.WallSideOn == WallVerticalSectionPartSides.SideA
                    ? sides.ZoneOnSideA
                    : (item.WallSideOn == WallVerticalSectionPartSides.SideB ? sides.ZoneOnSideB : null);
                mountedZoneId ??= sides.ZoneOnSideA ?? sides.ZoneOnSideB;

                if (mountedZoneId.HasValue &&
                    Plugin.MixedUse.TryGetZoneCommercialLotType(canonical, mountedZoneId.Value, out ulong wallUnitLt))
                {
                    bool matches = wallUnitLt == requirement.LotType;
                    __result = requirement.IsLotTypeForbidden ? !matches : matches;
                }
                return;
            }

            ZoneWallObject? wallZone = null;
            if (item.IsCeilingItem)
            {
                Plugin.ZoneRegistry.TryResolveCeilingItemZone(item, out _, out wallZone, item.LotPlacedOnGUID);
            }
            else if (item.FloorPlacedOn != null)
            {
                wallZone = item.FloorPlacedOn.WallZone;
            }

            if (wallZone == null || wallZone.LotPlacedOnGUID == 0)
                return;

            if (Plugin.MixedUse.TryGetZoneCommercialLotType(wallZone.LotPlacedOnGUID, wallZone.InstanceID, out ulong unitLotTypeGuid))
            {
                bool matches = unitLotTypeGuid == requirement.LotType;
                __result = requirement.IsLotTypeForbidden ? !matches : matches;
            }
        }

        /// <summary>
        /// Postfix on IsFrontDoorOfLotEvaluator.Evaluate:
        /// On mixed-use multi-property buildings with multiple exterior doors (e.g. a Pharmacy/Shop storefront door
        /// alongside a separate residential apartment entrance), ensure exterior doors leading directly into an
        /// operational Commercial unit still qualify as lot front doors for shop/rabbit-hole interactions.
        /// </summary>
        internal static void OnIsFrontDoorOfLotEvaluate(ContextRequirement requirement, ContextData data, ref bool __result)
        {
            if (__result)
                return;

            var item = ResolveContextItem(data);
            if (item == null || item.WallSectionPlacedOn?.Wall == null)
                return;

            if (item.GetComponentInChildren<ItemObjectDoor>() == null)
                return;

            var wall = item.WallSectionPlacedOn.Wall;
            if (wall.LotPlacedOnGUID == 0)
                return;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(wall.LotPlacedOnGUID);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                lotData == null || !lotData.IsMultiPropertyEnabled)
            {
                return;
            }

            if (!Plugin.ZoneRegistry.TryGetWallSides(canonical, wall.InstanceID, out var sides) || sides == null)
                return;

            // Exterior door: one side is outside (null) and the other side is an interior zone.
            bool isExterior = sides.ZoneOnSideA.HasValue != sides.ZoneOnSideB.HasValue;
            if (!isExterior)
                return;

            int interiorZoneId = sides.ZoneOnSideA ?? sides.ZoneOnSideB!.Value;
            var unit = lotData.FindUnitByZoneId(interiorZoneId);
            if (unit != null &&
                unit.Category == Models.UnitCategory.Commercial &&
                Plugin.MixedUse.IsCommercialUnitOperational(unit))
            {
                __result = true;
            }
        }

        /// <summary>
        /// Postfix on ItemIsOnLotOfHouseholdEvaluator.Evaluate:
        /// Commercial/rabbit-hole buildings (e.g. Leblanch Street Pharmacy, shops, cafés) are never player-owned
        /// in vanilla Paralives, so their front-door and venue interactions assume ItemIsOnLotOfHousehold == false.
        /// Treat commercial venues, non-residential owned lots (that aren't the household's Primary Home),
        /// common areas, and units controlled by other households as non-household items so shop/pharmacy
        /// front-door attributes are never lost when purchased or subdivided.
        /// </summary>
        internal static void OnItemIsOnLotOfHouseholdEvaluate(ContextRequirement requirement, ContextData data, ref bool __result)
        {
            if (!__result)
                return;

            var item = ResolveContextItem(data);
            if (item == null)
                return;

            if (ShouldTreatItemAsNonHouseholdVenueOrOtherUnit(item))
            {
                __result = false;
            }
        }

        /// <summary>
        /// Postfix on IsFrontDoorOfCurrentHouseholdLotEvaluator.Evaluate:
        /// Prevents commercial/rabbit-hole storefront doors (or doors on non-residential owned buildings
        /// and rented-out units) from being treated as the player's personal home front door, preserving
        /// native shop/pharmacy front-door interactions.
        /// </summary>
        internal static void OnIsFrontDoorOfCurrentHouseholdLotEvaluate(ContextRequirement requirement, ContextData data, ref bool __result)
        {
            if (!__result)
                return;

            var item = ResolveContextItem(data);
            if (item == null)
                return;

            if (ShouldTreatItemAsNonHouseholdVenueOrOtherUnit(item))
            {
                __result = false;
            }
        }

        private static ItemObjectRoot? ResolveContextItem(ContextData data)
        {
            var item = data.ItemReference;
            if (item == null && data.ItemInstanceID != 0 && ItemManager.Instance != null)
            {
                item = ItemManager.Instance.GetItemByInstanceID(data.ItemInstanceID);
            }
            return item;
        }

        private static bool ShouldTreatItemAsNonHouseholdVenueOrOtherUnit(ItemObjectRoot item)
        {
            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            if (currentHh == 0)
                return false;

            ulong rawLotGuid = item.LotPlacedOnGUID;
            if (rawLotGuid == 0 && item.FloorPlacedOn?.WallZone != null)
                rawLotGuid = item.FloorPlacedOn.WallZone.LotPlacedOnGUID;
            if (rawLotGuid == 0 && item.WallSectionPlacedOn?.Wall != null)
                rawLotGuid = item.WallSectionPlacedOn.Wall.LotPlacedOnGUID;
            if (rawLotGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(rawLotGuid);

            // Case 1: Multi-property lot — check the exact unit containing this item/door.
            if (Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) &&
                lotData != null && lotData.IsMultiPropertyEnabled)
            {
                // Door / wall item
                if (!item.IsCeilingItem && item.FloorPlacedOn == null && item.WallSectionPlacedOn?.Wall != null)
                {
                    var wall = item.WallSectionPlacedOn.Wall;
                    if (Plugin.ZoneRegistry.TryGetWallSides(canonical, wall.InstanceID, out var sides) && sides != null)
                    {
                        var unitA = sides.ZoneOnSideA.HasValue ? lotData.FindUnitByZoneId(sides.ZoneOnSideA.Value) : null;
                        var unitB = sides.ZoneOnSideB.HasValue ? lotData.FindUnitByZoneId(sides.ZoneOnSideB.Value) : null;

                        bool touchesOwnResidential =
                            (unitA != null && unitA.Category == Models.UnitCategory.Residential && unitA.GetEffectiveControllerHouseholdGuid() == currentHh) ||
                            (unitB != null && unitB.Category == Models.UnitCategory.Residential && unitB.GetEffectiveControllerHouseholdGuid() == currentHh);

                        if (touchesOwnResidential)
                            return false;

                        bool touchesCommercial =
                            (unitA != null && unitA.Category == Models.UnitCategory.Commercial) ||
                            (unitB != null && unitB.Category == Models.UnitCategory.Commercial);

                        if (touchesCommercial)
                            return true;

                        // Door into a Common area or another household's unit is not the player's personal home door.
                        if (unitA != null || unitB != null)
                            return true;
                    }
                    return false;
                }

                // Ceiling or floor item
                ZoneWallObject? wallZone = null;
                if (item.IsCeilingItem)
                    Plugin.ZoneRegistry.TryResolveCeilingItemZone(item, out _, out wallZone, rawLotGuid);
                else if (item.FloorPlacedOn != null)
                    wallZone = item.FloorPlacedOn.WallZone;

                if (wallZone != null)
                {
                    var unit = lotData.FindUnitByZoneId(wallZone.InstanceID);
                    if (unit != null)
                    {
                        if (unit.Category == Models.UnitCategory.Commercial || unit.Category == Models.UnitCategory.Common)
                            return true;

                        return unit.GetEffectiveControllerHouseholdGuid() != currentHh;
                    }
                }

                return false;
            }

            // Case 2: Non-multi-property commercial/rabbit-hole building owned by the player
            // (e.g. Leblanch Street Pharmacy bought directly before subdividing).
            if (Plugin.Ownership.IsPrimaryHome(currentHh, canonical, null))
                return false;

            ulong liveGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonical);
            var assetLot = LotManager.Instance?.GetLotByGUID(liveGuid != 0 ? liveGuid : canonical)
                ?? LotManager.Instance?.GetLotByGUID(canonical);
            ulong lotTypeGuid = assetLot?.Data?.LotTypeGUID ?? 0;
            if (lotTypeGuid == 0)
            {
                var perim = ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(canonical);
                lotTypeGuid = perim?.GetLotTypeGUID() ?? 0;
            }

            return Plugin.MixedUse.IsNonResidentialLotType(lotTypeGuid);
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
