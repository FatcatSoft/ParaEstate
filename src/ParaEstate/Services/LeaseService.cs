using System;
using System.Collections.Generic;
using ParaEstate.Models;
using ParaEstate.UI;
using UnityEngine;
using UnityEngine.AI;

namespace ParaEstate.Services
{
    public enum RentFairnessTier
    {
        GreatDeal = 0,
        Fair = 1,
        High = 2,
        Overpriced = 3
    }

    /// <summary>
    /// Manages rental listings, lease signing, periodic rent collection, security deposits,
    /// overdue payment warnings, and evictions / move-outs.
    /// </summary>
    public class LeaseService
    {
        public const double MinutesPerDay = 1440.0;

        public static int DefaultPeriodDays =>
            Math.Max(1, Plugin.Settings?.DefaultLeasePeriodDays.Value ?? 7);

        public static int MaxMissedPaymentsBeforeEviction =>
            Math.Max(1, Plugin.Settings?.MaxMissedPaymentsBeforeEviction.Value ?? 2);

        public static double SuggestedRentWeeklyRate =>
            Math.Max(0.005, (Plugin.Settings?.SuggestedRentWeeklyPercent.Value ?? 5.0f) / 100.0);

        private double _lastCheckedTotalMinutes = -1.0;

        public void ResetClockTracking()
        {
            _lastCheckedTotalMinutes = -1.0;
        }

        public int CalculateBaseSuggestedRent(ulong lotGuid, PropertyUnit unit)
        {
            int unitValue = Plugin.ZoneRegistry.CalculateUnitEstimatedValue(lotGuid, unit);
            // Configurable percentage of estimated property value per week (default 5%), rounded to nearest $10, min $100.
            return Math.Max(100, (int)Math.Round(unitValue * SuggestedRentWeeklyRate / 10.0) * 10);
        }

        public int CalculateSuggestedRent(ulong lotGuid, PropertyUnit unit)
        {
            if (unit.Lease != null && unit.Lease.RentPerPeriod > 0)
                return unit.Lease.RentPerPeriod;

            return CalculateBaseSuggestedRent(lotGuid, unit);
        }

        public RentFairnessTier EvaluateRentFairness(ulong lotGuid, PropertyUnit unit, int proposedRent, int periodDays)
        {
            if (proposedRent <= 0)
                return RentFairnessTier.GreatDeal;

            periodDays = Math.Max(1, periodDays);
            int baseWeekly = CalculateBaseSuggestedRent(lotGuid, unit);
            double suggestedDaily = Math.Max(1.0, (double)baseWeekly / DefaultPeriodDays);
            double proposedDaily = (double)proposedRent / periodDays;
            double ratio = proposedDaily / suggestedDaily;

            if (ratio <= 0.85)
                return RentFairnessTier.GreatDeal;
            if (ratio <= 1.15)
                return RentFairnessTier.Fair;
            if (ratio <= 1.40)
                return RentFairnessTier.High;
            return RentFairnessTier.Overpriced;
        }

        /// <summary>
        /// Returns up to 3 candidate NPC households interested in renting the given unit,
        /// filtered by rent fairness and seeded by the current in-game day so the pool refreshes daily.
        /// </summary>
        /// <summary>
        /// Returns true if the household is an active, non-empty playable household with at least
        /// one valid character asset (filtering out placeholder/ghost households like "The New Household").
        /// </summary>
        public static bool HasValidPlayableMembers(AssetHousehold? hh, out int validMemberCount)
        {
            validMemberCount = 0;
            if (hh == null || hh.GUID == 0 || hh.Data == null)
                return false;
            if (hh.IsTemporaryHousehold || hh.IsTutorialHousehold)
                return false;

            var chars = hh.Data.Characters;
            if (chars == null || chars.Count == 0)
                return false;

            var assetMgr = AssetManager.Instance;
            if (assetMgr == null)
            {
                validMemberCount = chars.Count;
                return validMemberCount > 0;
            }

            for (int i = 0; i < chars.Count; i++)
            {
                if (chars[i] != 0 && assetMgr.GetCharacter(chars[i]) != null)
                    validMemberCount++;
            }

            return validMemberCount > 0;
        }

        /// <summary>
        /// Checks whether an NPC household currently owns or occupies a home or business property
        /// (vanilla materialized lot, unmaterialized premade/impostor town lot, or multi-property unit)
        /// in town, returning the first valid lot's address/label when available.
        /// </summary>
        public bool TryGetHouseholdExistingTownHome(AssetHousehold? hh, out string homeLabel, out int homeCount)
        {
            homeLabel = string.Empty;
            homeCount = 0;

            if (hh?.Data == null)
                return false;

            var homeLotGuids = new List<ulong>();
            var zoneMgr = ZoneManager.Instance;

            // 1. Check owned lots in the household's vanilla OwnedLots list — including unmaterialized
            //    premade/impostor town lots whose GUID is a LotPerimeterZoneObject.LotGUID (not yet an AssetLot).
            var ownedLots = hh.Data.OwnedLots;
            if (ownedLots != null)
            {
                for (int i = 0; i < ownedLots.Count; i++)
                {
                    ulong guid = ownedLots[i];
                    if (guid == 0)
                        continue;

                    ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(guid);
                    bool isRealLot = ZoneRegistryService.IsValidAssetLotGuid(guid) ||
                                     zoneMgr?.GetLotPerimeterZoneObjectByGUID(guid) != null ||
                                     (canonical != 0 && zoneMgr?.GetLotPerimeterZoneObjectByGUID(canonical) != null);

                    if (!isRealLot && canonical != 0)
                    {
                        ulong liveAsset = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonical);
                        isRealLot = liveAsset != 0 && ZoneRegistryService.IsValidAssetLotGuid(liveAsset);
                    }

                    if (!isRealLot)
                        continue;

                    ulong key = canonical != 0 ? canonical : guid;
                    if (!homeLotGuids.Contains(key))
                        homeLotGuids.Add(key);
                }
            }

            // 2. Cross-check town LotPerimeterZoneObjects directly in case a premade household owns a
            //    town slot perimeter whose GUID wasn't resolved above.
            var allZones = zoneMgr?.AllZones;
            if (allZones != null)
            {
                for (int i = 0; i < allZones.Count; i++)
                {
                    if (allZones[i] is LotPerimeterZoneObject lp && lp != null && lp.HouseholdOwnerGUID == hh.GUID)
                    {
                        ulong rawGuid = lp.LotGUID != 0 ? lp.LotGUID : lp.RealLotGUID;
                        ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(rawGuid);
                        ulong key = canonical != 0 ? canonical : rawGuid;
                        if (key != 0 && !homeLotGuids.Contains(key))
                            homeLotGuids.Add(key);
                    }
                }
            }

            // 3. Also check any residential or commercial units owned or rented by this household
            //    across multi-property lots.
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
                        if (u.Category == UnitCategory.Common)
                            continue;

                        bool occupies = u.OwnerHouseholdGuid == hh.GUID || u.IsTenant(hh.GUID);
                        if (occupies && !homeLotGuids.Contains(kvp.Key))
                            homeLotGuids.Add(kvp.Key);
                    }
                }
            }

            homeCount = homeLotGuids.Count;
            if (homeCount == 0)
                return false;

            // Resolve a human-readable address/name for the primary home/property lot.
            ulong firstLot = homeLotGuids[0];
            try
            {
                ulong liveGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(firstLot);
                var perim = zoneMgr?.GetLotPerimeterZoneObjectByGUID(firstLot)
                    ?? (liveGuid != 0 ? zoneMgr?.GetLotPerimeterZoneObjectByGUID(liveGuid) : null);

                string addr = perim?.GetAddress() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(addr))
                    addr = perim?.DisplayName ?? string.Empty;

                if (string.IsNullOrWhiteSpace(addr))
                {
                    var assetLot = (liveGuid != 0 ? LotManager.Instance?.GetLotByGUID(liveGuid) : null)
                        ?? LotManager.Instance?.GetLotByGUID(firstLot)
                        ?? (perim != null && perim.ProxyPremadeLotGUID != 0
                            ? LotManager.Instance?.GetLotByGUID(perim.ProxyPremadeLotGUID)
                            : null);

                    addr = assetLot?.GetAddress() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(addr))
                        addr = assetLot?.PremadeLotName ?? string.Empty;
                }

                homeLabel = addr.Trim();
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("LeaseService", ex);
            }

            return true;
        }

        public List<AssetHousehold> GetCandidateTenantHouseholds(ulong lotGuid, PropertyUnit unit, bool unhousedOnly = false)
        {
            var result = new List<AssetHousehold>();
            if (unit.Occupancy != OccupancyStatus.ForRent || unit.Lease == null || HouseholdManager.Instance?.AllHouseholds == null)
                return result;

            var tier = EvaluateRentFairness(lotGuid, unit, unit.Lease.RentPerPeriod, unit.Lease.PeriodDays);
            int maxCandidates = tier switch
            {
                RentFairnessTier.GreatDeal => 3,
                RentFairnessTier.Fair => 2,
                RentFairnessTier.High => 1,
                _ => 0
            };

            if (maxCandidates <= 0)
                return result;

            ulong canonicalLot = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            ulong currentPlayerHh = HouseholdManager.Instance.CurrentHouseholdGUID;

            // For Residential units, match household size to the unit's bed capacity.
            int maxHouseholdMembers = int.MaxValue;
            if (unit.Category == UnitCategory.Residential)
            {
                var amenities = Plugin.ZoneRegistry.InspectUnitAmenities(canonicalLot, unit);
                if (!amenities.IsHabitableForRent)
                    return result;

                maxHouseholdMembers = Math.Max(1, amenities.BedCapacity);
            }

            var unhoused = new List<AssetHousehold>();
            var housed = new List<AssetHousehold>();

            foreach (var hh in HouseholdManager.Instance.AllHouseholds)
            {
                if (!HasValidPlayableMembers(hh, out int memberCount))
                    continue;
                if (hh.GUID == currentPlayerHh || hh.GUID == unit.OwnerHouseholdGuid)
                    continue;
                if (IsHouseholdAlreadyOnLot(canonicalLot, hh))
                    continue;
                if (DoesHouseholdControlAnyRentedUnit(hh.GUID))
                    continue;
                if (memberCount > maxHouseholdMembers)
                    continue;

                bool hasHomeInTown = TryGetHouseholdExistingTownHome(hh, out _, out _);
                if (hasHomeInTown)
                {
                    if (!unhousedOnly)
                        housed.Add(hh);
                }
                else
                {
                    unhoused.Add(hh);
                }
            }

            if (unhoused.Count == 0 && housed.Count == 0)
                return result;

            int CompareByBedFit(AssetHousehold a, AssetHousehold b)
            {
                if (maxHouseholdMembers < int.MaxValue)
                {
                    HasValidPlayableMembers(a, out int aMembers);
                    HasValidPlayableMembers(b, out int bMembers);
                    int aGap = Math.Abs(maxHouseholdMembers - aMembers);
                    int bGap = Math.Abs(maxHouseholdMembers - bMembers);
                    int fitCmp = aGap.CompareTo(bGap);
                    if (fitCmp != 0)
                        return fitCmp;
                }

                return a.GUID.CompareTo(b.GUID);
            }

            unhoused.Sort(CompareByBedFit);
            housed.Sort(CompareByBedFit);

            int daySeed = Math.Max(0, (int)(ParaTime.TotalMinutes / MinutesPerDay));
            int hash = Math.Abs(HashCode.Combine(canonicalLot, unit.UnitId, daySeed));

            void PickFromTier(List<AssetHousehold> tierList)
            {
                if (tierList.Count == 0 || result.Count >= maxCandidates)
                    return;

                int remaining = maxCandidates - result.Count;
                int poolSize = Math.Min(tierList.Count, Math.Max(maxCandidates * 2, 6));
                int take = Math.Min(remaining, tierList.Count);

                for (int i = 0; i < take; i++)
                {
                    int idx = (hash + i) % poolSize;
                    var picked = tierList[idx];
                    if (!result.Contains(picked))
                        result.Add(picked);
                }
            }

            // Strictly prioritize unhoused townies first; only spill over to existing town homeowners
            // if unhousedOnly is off and there are not enough unhoused applicants to fill the slots.
            PickFromTier(unhoused);
            if (!unhousedOnly && result.Count < maxCandidates)
            {
                PickFromTier(housed);
            }

            return result;
        }

        private static bool IsHouseholdAlreadyOnLot(ulong canonicalLotGuid, AssetHousehold hh)
        {
            if (canonicalLotGuid == 0 || hh == null)
                return false;

            if (Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(canonicalLotGuid, hh.GUID) ||
                Plugin.Ownership.DoesHouseholdOwnAnyUnitOnLot(canonicalLotGuid, hh.GUID))
            {
                return true;
            }

            var ownedLots = hh.Data?.OwnedLots;
            if (ownedLots != null)
            {
                for (int i = 0; i < ownedLots.Count; i++)
                {
                    if (Plugin.ZoneRegistry.ResolveCanonicalLotGuid(ownedLots[i]) == canonicalLotGuid)
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Accepts an NPC candidate household as tenant for a player-owned unit:
        /// ensures unplayed NPC townies have realistic relocation savings so the lease payment
        /// and deposit transfer cleanly into the landlord's account.
        /// </summary>
        public bool TryAcceptTenantCandidate(ulong lotGuid, PropertyUnit unit, ulong candidateHouseholdGuid, out string message)
        {
            if (HouseholdManager.Instance == null)
            {
                message = Loc.T("lease.tenant_not_found");
                return false;
            }

            var candidate = HouseholdManager.Instance.GetHouseholdByGUID(candidateHouseholdGuid);
            if (!HasValidPlayableMembers(candidate, out _))
            {
                message = Loc.T("lease.tenant_not_found");
                return false;
            }

            int rent = unit.Lease != null && unit.Lease.RentPerPeriod > 0
                ? unit.Lease.RentPerPeriod
                : CalculateBaseSuggestedRent(lotGuid, unit);
            int deposit = unit.Lease != null ? Math.Max(0, unit.Lease.SecurityDeposit) : CalculateSuggestedDeposit(rent);
            int minimumBuffer = (rent * 4) + deposit;

            // Townie NPC households in Paralives may start with $0 if unplayed; fund their relocation stipend
            // when accepting an official rental application so rent & deposit are paid legitimately.
            if (candidateHouseholdGuid != HouseholdManager.Instance.CurrentHouseholdGUID &&
                candidate.Data.Money < minimumBuffer)
            {
                candidate.Data.Money = minimumBuffer;
                candidate.IsSaveDirty = true;
            }

            return TryRentUnit(lotGuid, unit, candidateHouseholdGuid, out message, freeSandboxAssign: false);
        }

        private static bool DoesHouseholdControlAnyRentedUnit(ulong householdGuid)
        {
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null)
                return false;

            foreach (var kvp in lots)
            {
                var ld = kvp.Value;
                if (ld == null || !ld.IsMultiPropertyEnabled)
                    continue;

                for (int i = 0; i < ld.Units.Count; i++)
                {
                    var u = ld.Units[i];
                    if (u.Occupancy == OccupancyStatus.Rented && u.Lease != null && u.Lease.TenantHouseholdGuid == householdGuid)
                        return true;
                }
            }

            return false;
        }

        public int CalculateSuggestedDeposit(int rentPerPeriod)
        {
            return Math.Max(0, rentPerPeriod);
        }

        /// <summary>
        /// Puts a Residential or Commercial unit on the rental market (OccupancyStatus.ForRent).
        /// Can be listed by the unit's owner, or while unowned (town/landlord-managed rental).
        /// </summary>
        public bool TryListForRent(
            ulong lotGuid,
            PropertyUnit unit,
            int rentPerPeriod,
            int periodDays,
            int securityDeposit,
            out string message)
        {
            if (unit.Category == UnitCategory.Common)
            {
                message = Loc.T("lease.common_cannot_rent");
                return false;
            }

            if (unit.IsTownOperated())
            {
                message = Loc.T("ownership.town_op_cannot_modify");
                return false;
            }

            if (unit.OwnerHouseholdGuid != 0 &&
                Plugin.Ownership.IsPrimaryHome(unit.OwnerHouseholdGuid, lotGuid, unit.UnitId))
            {
                message = Loc.T("lease.cannot_rent_primary_home");
                return false;
            }

            if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease != null && unit.Lease.TenantHouseholdGuid != 0)
            {
                message = Loc.T("lease.end_lease_before_terms");
                return false;
            }

            if (rentPerPeriod <= 0)
            {
                message = Loc.T("lease.rent_must_be_positive");
                return false;
            }

            if (unit.Category == UnitCategory.Residential)
            {
                var amenities = Plugin.ZoneRegistry.InspectUnitAmenities(lotGuid, unit);
                if (!amenities.IsHabitableForRent)
                {
                    string missingList = string.Join(", ", amenities.GetMissingEssentials());
                    message = Loc.T("lease.missing_essentials", unit.DisplayName, missingList);
                    return false;
                }
            }

            periodDays = Math.Max(1, periodDays);
            securityDeposit = Math.Max(0, securityDeposit);

            unit.Lease = new LeaseConfig
            {
                TenantHouseholdGuid = 0,
                RentPerPeriod = rentPerPeriod,
                PeriodDays = periodDays,
                SecurityDeposit = securityDeposit,
                NextPaymentTimestamp = 0,
                LeaseStartTimestamp = 0,
                MissedPayments = 0
            };
            unit.Occupancy = OccupancyStatus.ForRent;

            Plugin.SaveService.SaveCurrent();
            message = Loc.T("lease.listed_for_rent", unit.DisplayName, rentPerPeriod, periodDays, securityDeposit);
            Plugin.Log.LogInfo($"[Lease] {message}");
            return true;
        }

        /// <summary>
        /// Removes a vacant unit from the rental market.
        /// </summary>
        public bool TryCancelForRent(ulong lotGuid, PropertyUnit unit, out string message)
        {
            if (unit.Occupancy != OccupancyStatus.ForRent)
            {
                message = Loc.T("lease.not_listed_for_rent");
                return false;
            }

            unit.Occupancy = unit.OwnerHouseholdGuid != 0
                ? OccupancyStatus.OwnerOccupied
                : OccupancyStatus.ForSale;

            if (unit.Lease != null)
            {
                unit.Lease.TenantHouseholdGuid = 0;
                unit.Lease.NextPaymentTimestamp = 0;
                unit.Lease.MissedPayments = 0;
            }

            Plugin.SaveService.SaveCurrent();
            message = Loc.T("lease.unlisted_for_rent", unit.DisplayName);
            Plugin.Log.LogInfo($"[Lease] {message}");
            return true;
        }

        /// <summary>
        /// Signs a lease for the given household, charging the first period's rent + security deposit upfront.
        /// </summary>
        public bool TryRentUnit(ulong lotGuid, PropertyUnit unit, ulong tenantHouseholdGuid, out string message, bool freeSandboxAssign = false)
        {
            if (unit.Category == UnitCategory.Common)
            {
                message = Loc.T("lease.common_cannot_rent");
                return false;
            }

            if (unit.IsTownOperated())
            {
                message = Loc.T("ownership.town_op_cannot_modify");
                return false;
            }

            if (unit.OwnerHouseholdGuid != 0 &&
                Plugin.Ownership.IsPrimaryHome(unit.OwnerHouseholdGuid, lotGuid, unit.UnitId))
            {
                message = Loc.T("lease.cannot_rent_primary_home");
                return false;
            }

            if (tenantHouseholdGuid == 0 || HouseholdManager.Instance == null)
            {
                message = Loc.T("lease.no_active_household_rent");
                return false;
            }

            if (unit.OwnerHouseholdGuid == tenantHouseholdGuid)
            {
                message = Loc.T("lease.owner_cannot_self_rent");
                return false;
            }

            if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease != null && unit.Lease.TenantHouseholdGuid != 0)
            {
                message = Loc.T("lease.already_rented");
                return false;
            }

            if (!freeSandboxAssign && unit.Occupancy != OccupancyStatus.ForRent)
            {
                message = Loc.T("lease.not_for_rent");
                return false;
            }

            var tenant = HouseholdManager.Instance.GetHouseholdByGUID(tenantHouseholdGuid);
            if (tenant?.Data == null)
            {
                message = Loc.T("lease.tenant_not_found");
                return false;
            }

            lotGuid = Plugin.ZoneRegistry.EnsureLotMaterializedInSave(lotGuid);

            unit.Lease ??= new LeaseConfig
            {
                RentPerPeriod = CalculateSuggestedRent(lotGuid, unit),
                PeriodDays = DefaultPeriodDays
            };

            if (unit.Lease.RentPerPeriod <= 0)
                unit.Lease.RentPerPeriod = CalculateSuggestedRent(lotGuid, unit);
            if (unit.Lease.PeriodDays <= 0)
                unit.Lease.PeriodDays = DefaultPeriodDays;

            int rent = unit.Lease.RentPerPeriod;
            int deposit = Math.Max(0, unit.Lease.SecurityDeposit);
            int upfrontCost = rent + deposit;

            if (!freeSandboxAssign && upfrontCost > 0)
            {
                if (!TryChargeHousehold(tenantHouseholdGuid, upfrontCost, nameof(TryRentUnit)))
                {
                    message = Loc.T("lease.insufficient_funds", upfrontCost, rent, deposit);
                    return false;
                }

                // First period's rent goes to the landlord immediately; security deposit is held until lease end.
                if (unit.OwnerHouseholdGuid != 0 && rent > 0)
                {
                    Plugin.Ownership.CreditHouseholdPublic(unit.OwnerHouseholdGuid, rent);
                }
            }

            double now = ParaTime.TotalMinutes;
            unit.Lease.TenantHouseholdGuid = tenantHouseholdGuid;
            unit.Lease.LeaseStartTimestamp = now;
            unit.Lease.NextPaymentTimestamp = now + (unit.Lease.PeriodDays * MinutesPerDay);
            unit.Lease.MissedPayments = 0;
            unit.Occupancy = OccupancyStatus.Rented;

            Plugin.Ownership.EnsureLotInHouseholdOwnedListPublic(tenant, lotGuid);

            ulong canonicalLot = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            bool isNpcTenant = tenantHouseholdGuid != HouseholdManager.Instance.CurrentHouseholdGUID;
            if (isNpcTenant && unit.Category == UnitCategory.Residential)
            {
                Plugin.SaveService.CurrentState.PrimaryHomes[tenantHouseholdGuid] = new PrimaryHomeRef
                {
                    LotGuid = canonicalLot,
                    UnitId = unit.UnitId
                };
                Plugin.Ownership.SyncPrimaryHomeToOwnedLotsOrder(tenantHouseholdGuid);
            }

            HouseholdManager.Instance.RefreshPlayerLots();
            UnitOwnershipService.CompleteFirstHomeTransitionIfNeeded(tenant, lotGuid);
            Plugin.SaveService.SaveCurrent();

            if (isNpcTenant && unit.Category == UnitCategory.Residential)
            {
                MoveNpcTenantIntoUnit(canonicalLot, unit, tenant);
            }

            string tenantName = tenant.Data.GetHouseholdName();
            message = freeSandboxAssign
                ? Loc.T("lease.assigned_sandbox", tenantName, unit.DisplayName, rent, unit.Lease.PeriodDays)
                : Loc.T("lease.rented", tenantName, unit.DisplayName, rent, unit.Lease.PeriodDays, upfrontCost);
            Plugin.Log.LogInfo($"[Lease] {message}");
            return true;
        }

        /// <summary>
        /// Terminates an active lease (move-out or eviction), refunding any remaining security deposit
        /// and cleaning up lot ownership if the ex-tenant controls no other unit on the lot.
        /// </summary>
        public bool TryEndLease(ulong lotGuid, PropertyUnit unit, bool relistForRent, bool forfeitDeposit, out string message)
        {
            if (unit.Occupancy != OccupancyStatus.Rented || unit.Lease == null || unit.Lease.TenantHouseholdGuid == 0)
            {
                message = Loc.T("lease.no_active_lease");
                return false;
            }

            ulong tenantGuid = unit.Lease.TenantHouseholdGuid;
            string tenantName = Plugin.Ownership.GetHouseholdDisplayName(tenantGuid);
            int deposit = Math.Max(0, unit.Lease.SecurityDeposit);

            if (deposit > 0)
            {
                if (forfeitDeposit)
                {
                    if (unit.OwnerHouseholdGuid != 0)
                        Plugin.Ownership.CreditHouseholdPublic(unit.OwnerHouseholdGuid, deposit);
                }
                else
                {
                    Plugin.Ownership.CreditHouseholdPublic(tenantGuid, deposit);
                }
            }

            unit.Lease.TenantHouseholdGuid = 0;
            unit.Lease.NextPaymentTimestamp = 0;
            unit.Lease.LeaseStartTimestamp = 0;
            unit.Lease.MissedPayments = 0;

            unit.Occupancy = relistForRent
                ? OccupancyStatus.ForRent
                : (unit.OwnerHouseholdGuid != 0 ? OccupancyStatus.OwnerOccupied : OccupancyStatus.ForSale);

            ulong canonicalLot = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            var primaryHomes = Plugin.SaveService.CurrentState.PrimaryHomes;
            if (primaryHomes != null &&
                primaryHomes.TryGetValue(tenantGuid, out var pref) &&
                pref != null &&
                Plugin.ZoneRegistry.ResolveCanonicalLotGuid(pref.LotGuid) == canonicalLot &&
                pref.UnitId == unit.UnitId)
            {
                primaryHomes.Remove(tenantGuid);
            }

            Plugin.Ownership.CleanupLotOwnershipIfNoUnitsRemainPublic(lotGuid, tenantGuid);
            HouseholdManager.Instance?.RefreshPlayerLots();
            Plugin.SaveService.SaveCurrent();

            if (HouseholdManager.Instance != null && tenantGuid != HouseholdManager.Instance.CurrentHouseholdGUID)
            {
                MoveExTenantOutOfUnit(canonicalLot, unit, tenantGuid);
            }

            string depositNote = deposit > 0
                ? Loc.T(forfeitDeposit ? "lease.deposit_retained" : "lease.deposit_refunded", deposit)
                : string.Empty;
            message = Loc.T("lease.ended", tenantName, unit.DisplayName, depositNote);
            Plugin.Log.LogInfo($"[Lease] {message}");
            return true;
        }

        /// <summary>
        /// Immediately processes one rent payment cycle for a rented unit (useful for testing or manual collection).
        /// </summary>
        public bool TryCollectRentNow(ulong lotGuid, PropertyUnit unit, out string message)
        {
            if (unit.Occupancy != OccupancyStatus.Rented || unit.Lease == null || unit.Lease.TenantHouseholdGuid == 0)
            {
                message = Loc.T("lease.no_active_lease_collect");
                return false;
            }

            message = CollectSingleRentCycle(lotGuid, unit, ParaTime.TotalMinutes);
            Plugin.SaveService.SaveCurrent();
            return true;
        }

        /// <summary>
        /// Called from AdvanceTime.Update postfix. Periodically checks all rented units across the save
        /// and processes rent payments whenever ParaTime.TotalMinutes reaches NextPaymentTimestamp.
        /// </summary>
        public void ProcessDueRentPayments()
        {
            if (ParaTime.IsPaused || SavedGameManager.Instance == null || !SavedGameManager.Instance.HasLoadedSavedGame)
                return;

            double now = ParaTime.TotalMinutes;
            if (now <= 0.0)
                return;

            // Throttle checks to every 15 in-game minutes.
            if (_lastCheckedTotalMinutes >= 0.0 && Math.Abs(now - _lastCheckedTotalMinutes) < 15.0)
                return;

            _lastCheckedTotalMinutes = now;

            var lots = Plugin.SaveService.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return;

            bool anyChanged = false;
            foreach (var kvp in lots)
            {
                var lotData = kvp.Value;
                if (lotData == null || !lotData.IsMultiPropertyEnabled)
                    continue;

                for (int i = 0; i < lotData.Units.Count; i++)
                {
                    var unit = lotData.Units[i];
                    if (unit.Occupancy != OccupancyStatus.Rented || unit.Lease == null || unit.Lease.TenantHouseholdGuid == 0)
                        continue;

                    if (unit.Lease.PeriodDays <= 0)
                        unit.Lease.PeriodDays = DefaultPeriodDays;

                    if (unit.Lease.NextPaymentTimestamp <= 0.0)
                    {
                        unit.Lease.NextPaymentTimestamp = now + (unit.Lease.PeriodDays * MinutesPerDay);
                        anyChanged = true;
                        continue;
                    }

                    if (now >= unit.Lease.NextPaymentTimestamp)
                    {
                        string notification = CollectSingleRentCycle(lotData.LotGuid, unit, now);
                        anyChanged = true;
                        NotifyIfPlayerInvolved(unit.OwnerHouseholdGuid, unit.Lease.TenantHouseholdGuid, notification);
                    }
                }
            }

            if (anyChanged)
            {
                Plugin.SaveService.SaveCurrent();
            }
        }

        public string FormatTimeUntilNextRent(LeaseConfig? lease)
        {
            if (lease == null || lease.NextPaymentTimestamp <= 0.0)
                return "—";

            double remainingMinutes = Math.Max(0.0, lease.NextPaymentTimestamp - ParaTime.TotalMinutes);
            int days = (int)(remainingMinutes / MinutesPerDay);
            int hours = (int)((remainingMinutes % MinutesPerDay) / 60.0);
            return days > 0
                ? Loc.T("lease.time_days_hours", days, hours)
                : Loc.T("lease.time_hours", hours);
        }

        private string CollectSingleRentCycle(ulong lotGuid, PropertyUnit unit, double nowMinutes)
        {
            var lease = unit.Lease!;
            ulong tenantGuid = lease.TenantHouseholdGuid;
            ulong landlordGuid = unit.OwnerHouseholdGuid;
            int rent = Math.Max(0, lease.RentPerPeriod);
            string tenantName = Plugin.Ownership.GetHouseholdDisplayName(tenantGuid);

            double periodMinutes = Math.Max(1, lease.PeriodDays) * MinutesPerDay;
            double nextDue = lease.NextPaymentTimestamp > 0.0 ? lease.NextPaymentTimestamp + periodMinutes : nowMinutes + periodMinutes;
            if (nextDue <= nowMinutes)
                nextDue = nowMinutes + periodMinutes;

            if (rent == 0 || TryChargeHousehold(tenantGuid, rent, nameof(CollectSingleRentCycle)))
            {
                if (landlordGuid != 0 && rent > 0)
                {
                    Plugin.Ownership.CreditHouseholdPublic(landlordGuid, rent);
                }

                lease.MissedPayments = 0;
                lease.NextPaymentTimestamp = nextDue;

                string msg = Loc.T("lease.rent_collected", tenantName, rent, unit.DisplayName);
                Plugin.Log.LogInfo($"[Lease] {msg}");
                return msg;
            }

            // Tenant could not afford rent.
            lease.MissedPayments++;
            lease.NextPaymentTimestamp = nextDue;

            if (lease.MissedPayments >= MaxMissedPaymentsBeforeEviction)
            {
                TryEndLease(lotGuid, unit, relistForRent: true, forfeitDeposit: true, out string evictMsg);
                string fullMsg = Loc.T("lease.evicted", tenantName, unit.DisplayName, MaxMissedPaymentsBeforeEviction);
                Plugin.Log.LogWarning($"[Lease] {fullMsg} ({evictMsg})");
                return fullMsg;
            }

            string warnMsg = Loc.T("lease.missed_warning", tenantName, rent, unit.DisplayName, lease.MissedPayments, MaxMissedPaymentsBeforeEviction);
            Plugin.Log.LogWarning($"[Lease] {warnMsg}");
            return warnMsg;
        }

        private static bool TryChargeHousehold(ulong householdGuid, int amount, string caller)
        {
            if (amount <= 0)
                return true;

            if (HouseholdManager.Instance == null)
                return false;

            if (householdGuid == HouseholdManager.Instance.CurrentHouseholdGUID)
            {
                if (MoneyManager.Instance == null || !MoneyManager.Instance.CanPurchase(amount))
                    return false;

                MoneyManager.Instance.ChangeMoney(-amount, 0, caller, string.Empty, 0, true);
                return true;
            }

            var hh = HouseholdManager.Instance.GetHouseholdByGUID(householdGuid);
            if (hh?.Data == null || hh.Data.Money < amount)
                return false;

            hh.Data.Money -= amount;
            hh.IsSaveDirty = true;
            return true;
        }

        private static void MoveNpcTenantIntoUnit(ulong canonicalLotGuid, PropertyUnit unit, AssetHousehold tenant)
        {
            var charGuids = tenant.Data?.Characters;
            if (charGuids == null || charGuids.Count == 0 || CharacterManager.Instance == null)
                return;

            try
            {
                ulong liveLotGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalLotGuid);
                ulong targetLotGuid = liveLotGuid != 0 ? liveLotGuid : canonicalLotGuid;
                ulong goHomeGuid = 0;
                try
                {
                    goHomeGuid = global::Settings.Get<Setting.Interactions>()?.GoHomeInteraction ?? 0;
                }
                catch (Exception ex)
                {
                    // Ignore if settings unavailable.
                    Plugin.LogVerbose("LeaseService", ex);
                }

                int sent = 0;
                for (int i = 0; i < charGuids.Count; i++)
                {
                    var ch = CharacterManager.Instance.GetCharacterByGUID(charGuids[i]);
                    if (ch?.Data == null)
                        continue;

                    // Do not yank a character out of an active work/school shift; they will return home via GoHome after work.
                    if (ch.Data.CurrentOccupationIndex >= 0)
                        continue;

                    if (!Plugin.AccessControl.TryGetCharacterResidentialHomePointOnLot(ch, canonicalLotGuid, out Vector3 interiorPos))
                        continue;

                    ch.Data.CurrentInteractionsInQueue?.Clear();
                    PathfindingManager.Instance?.SetCharacterPathfindingDataToNull(ch);

                    // Place arriving tenant on the sidewalk in front of the lot (without calling DeleteCharacter!)
                    // and queue GoHome so they walk in naturally through the front door and up the stairs.
                    if (TryResolveFrontOfLotPoint(targetLotGuid, i, out Vector3 frontPos) &&
                        goHomeGuid != 0 &&
                        InteractionManager.Instance != null)
                    {
                        ch.Data.Position = frontPos;

                        var interactionValues = new InteractionManager.NewInteractionValues
                        {
                            InteractionSettingGUID = goHomeGuid,
                            LotGUID = targetLotGuid,
                            Target = new InteractionTarget { WorldPosition = interiorPos },
                            Characters = new List<ulong> { ch.GUID },
                            IsForcedAutonomous = true
                        };

                        InteractionManager.Instance.AddToInteractionQueueOfCharacter(
                            ch,
                            interactionValues,
                            socialGroupGUID: 0,
                            socialGroupClusterGUID: 0,
                            index: -1,
                            overrideCharacterAnimationIndex: -1,
                            ignoreRequirements: true,
                            requirementsAlreadyValidated: true);
                    }
                    else
                    {
                        ch.Data.Position = interiorPos;
                    }

                    sent++;
                }

                if (sent > 0)
                {
                    Plugin.Log.LogInfo($"[Lease] Sent {sent} NPC tenant member(s) of household {tenant.GUID} to walk into '{unit.DisplayName}' on lot {canonicalLotGuid}.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Lease] MoveNpcTenantIntoUnit note: {ex.Message}");
            }
        }

        private static void MoveExTenantOutOfUnit(ulong canonicalLotGuid, PropertyUnit unit, ulong exTenantHouseholdGuid)
        {
            if (HouseholdManager.Instance == null || CharacterManager.Instance == null)
                return;

            try
            {
                var hh = HouseholdManager.Instance.GetHouseholdByGUID(exTenantHouseholdGuid);
                var charGuids = hh?.Data?.Characters;
                if (charGuids == null || charGuids.Count == 0)
                    return;

                ulong liveLotGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalLotGuid);
                ulong targetLotGuid = liveLotGuid != 0 ? liveLotGuid : canonicalLotGuid;
                var zoneSet = new HashSet<int>(unit.ZoneInstanceIds);
                int relocated = 0;

                for (int i = 0; i < charGuids.Count; i++)
                {
                    var ch = CharacterManager.Instance.GetCharacterByGUID(charGuids[i]);
                    if (ch?.Data == null || ch.Data.CurrentOccupationIndex >= 0)
                        continue;

                    if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(ch.Data.Position, out ulong foundLot, out var foundZone, canonicalLotGuid) &&
                        foundLot == canonicalLotGuid &&
                        foundZone != null &&
                        zoneSet.Contains(foundZone.InstanceID))
                    {
                        if (TryResolveFrontOfLotPoint(targetLotGuid, relocated, out Vector3 frontPos))
                        {
                            ch.Data.CurrentInteractionsInQueue?.Clear();
                            PathfindingManager.Instance?.SetCharacterPathfindingDataToNull(ch);
                            ch.Data.Position = frontPos;
                            relocated++;
                        }
                    }
                }

                if (relocated > 0)
                {
                    Plugin.Log.LogInfo($"[Lease] Relocated {relocated} ex-tenant member(s) out of '{unit.DisplayName}'.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[Lease] MoveExTenantOutOfUnit note: {ex.Message}");
            }
        }

        private static bool TryResolveFrontOfLotPoint(ulong lotGuid, int memberIndex, out Vector3 frontPos)
        {
            frontPos = Vector3.zero;
            var perim = ZoneManager.Instance?.GetLotPerimeterZoneObjectByGUID(lotGuid);
            if (perim == null || perim.Segments == null || perim.Segments.Count == 0)
                return false;

            int segIdx = Mathf.Clamp(perim.FrontSegmentIndex, 0, perim.Segments.Count - 1);
            var seg = perim.Segments[segIdx]?.Segment;
            if (seg == null)
                return false;

            Vector3 mid = (seg.NodeA.Position + seg.NodeB.Position) * 0.5f;
            Vector3 outward = mid - perim.AveragePosition;
            outward.y = 0f;
            if (outward.sqrMagnitude < 1e-4f)
                outward = Vector3.forward;
            else
                outward.Normalize();

            Vector3 along = new(-outward.z, 0f, outward.x);
            float lateral = memberIndex == 0 ? 0f : ((memberIndex % 2 == 1 ? 1 : -1) * ((memberIndex + 1) / 2) * 0.85f);
            Vector3 probe = mid + outward * 1.4f + along * lateral;

            if (NavMesh.SamplePosition(probe, out var hit, 3.0f, NavMesh.AllAreas))
            {
                frontPos = hit.position;
                return true;
            }

            frontPos = probe;
            return true;
        }

        private static void NotifyIfPlayerInvolved(ulong landlordGuid, ulong tenantGuid, string message)
        {
            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            if (currentHh != 0 && (currentHh == landlordGuid || currentHh == tenantGuid))
            {
                UnitEditorWindow.Instance?.ShowNotificationToast(message);
            }
        }
    }
}
