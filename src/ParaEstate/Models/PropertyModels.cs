using System;
using System.Collections.Generic;
using System.Linq;

namespace ParaEstate.Models
{
    public enum UnitCategory
    {
        Common = 0,
        Residential = 1,
        Commercial = 2
    }

    /// <summary>
    /// Defines who can access a Common area unit.
    /// </summary>
    public enum CommonAccessScope
    {
        /// <summary>Open to everyone (e.g., commercial gallery, open plaza, shop entrance).</summary>
        Public = 0,
        /// <summary>Restricted to lot unit owners/tenants, employees, and invited guests (e.g., condo stairs, hallways).</summary>
        ResidentsOnly = 1
    }

    public enum OccupancyStatus
    {
        Unassigned = 0,
        ForSale = 1,
        OwnerOccupied = 2,
        ForRent = 3,
        Rented = 4
    }

    /// <summary>
    /// Identifies a household's designated primary residence (either a vanilla lot when UnitId is null/empty,
    /// or a specific Residential PropertyUnit on a multi-property lot).
    /// </summary>
    public class PrimaryHomeRef
    {
        public ulong LotGuid { get; set; }
        public string? UnitId { get; set; }
    }

    /// <summary>
    /// Serializable snapshot of an active temporary guest pass so visits survive save/load.
    /// </summary>
    public class PersistedGuestPass
    {
        public ulong LotGuid { get; set; }
        public string UnitId { get; set; } = string.Empty;
        public ulong CharacterGuid { get; set; }
        public double GrantedAtGameMinutes { get; set; }
        public double LeftAtGameMinutes { get; set; } = -1.0;
        public bool HasArrived { get; set; }
    }

    /// <summary>
    /// Root state serialized as sidecar JSON for a single saved game.
    /// </summary>
    public class SaveMultiPropertyState
    {
        public int SchemaVersion { get; set; } = 1;
        public string SaveSlotKey { get; set; } = string.Empty;
        public ulong SavedGameGuid { get; set; }
        public Dictionary<ulong, LotMultiPropertyData> Lots { get; set; } = new();
        public Dictionary<ulong, PrimaryHomeRef> PrimaryHomes { get; set; } = new();
        public List<PersistedGuestPass> ActiveGuestPasses { get; set; } = new();
    }

    /// <summary>
    /// Multi-property configuration for a single lot (AssetLot).
    /// </summary>
    public class LotMultiPropertyData
    {
        public ulong LotGuid { get; set; }
        public bool IsMultiPropertyEnabled { get; set; }
        public List<PropertyUnit> Units { get; set; } = new();

        /// <summary>
        /// Snapshot of AssetLot.Data.Companies attached to this lot (e.g. rabbit-hole offices or town businesses),
        /// kept in sync so company/occupation bindings can be verified and restored if ever wiped.
        /// </summary>
        public List<ulong> PreservedCompanyGuids { get; set; } = new();

        /// <summary>
        /// Snapshot of the lot's original AssetLot.Data.LotTypeGUID before/during multi-property management.
        /// </summary>
        public ulong OriginalLotTypeGuid { get; set; }

        public PropertyUnit? FindUnitByZoneId(int zoneInstanceId)
        {
            for (int i = 0; i < Units.Count; i++)
            {
                var unit = Units[i];
                var ids = unit.ZoneInstanceIds;
                for (int j = 0; j < ids.Count; j++)
                {
                    if (ids[j] == zoneInstanceId)
                        return unit;
                }
            }

            return null;
        }

        /// <summary>
        /// Returns true if the household owns all private (non-common) units on this lot.
        /// </summary>
        public bool OwnsAllPrivateUnits(ulong householdGuid)
        {
            if (householdGuid == 0)
                return false;

            bool hasAnyPrivate = false;
            for (int i = 0; i < Units.Count; i++)
            {
                var unit = Units[i];
                if (unit.Category == UnitCategory.Common)
                    continue;

                hasAnyPrivate = true;
                if (unit.OwnerHouseholdGuid != householdGuid)
                    return false;
            }

            return hasAnyPrivate;
        }

        /// <summary>
        /// Returns true if the household owns and directly controls (none are leased to a tenant)
        /// all private (non-common) units on this lot.
        /// When true, Build Mode boundary-wall and tenancy restrictions do not apply.
        /// </summary>
        public bool ControlsAllPrivateUnits(ulong householdGuid)
        {
            if (householdGuid == 0)
                return false;

            bool hasAnyPrivate = false;
            for (int i = 0; i < Units.Count; i++)
            {
                var unit = Units[i];
                if (unit.Category == UnitCategory.Common)
                    continue;

                hasAnyPrivate = true;
                if (unit.OwnerHouseholdGuid != householdGuid)
                    return false;

                if (unit.Occupancy == OccupancyStatus.Rented &&
                    unit.Lease != null &&
                    unit.Lease.TenantHouseholdGuid != 0)
                {
                    return false;
                }
            }

            return hasAnyPrivate;
        }
    }

    /// <summary>
    /// Represents a single real-estate unit (common area, residential apartment, or commercial space).
    /// Designed upfront to support both purchasing and future leasing.
    /// </summary>
    public class PropertyUnit
    {
        public string UnitId { get; set; } = Guid.NewGuid().ToString("N");
        public string DisplayName { get; set; } = "New Unit";
        public UnitCategory Category { get; set; } = UnitCategory.Residential;

        /// <summary>
        /// Access scope when Category == UnitCategory.Common (Public vs ResidentsOnly + guests).
        /// </summary>
        public CommonAccessScope CommonAccess { get; set; } = CommonAccessScope.ResidentsOnly;

        /// <summary>
        /// Marks a Commercial unit as an Office / Company workplace (including rabbit-hole company suites).
        /// </summary>
        public bool IsOfficeOrCompany { get; set; }

        /// <summary>
        /// Optional Paralives Setting.Company GUID hosted in this commercial unit
        /// (synchronized with AssetLot.Data.Companies so rabbit-hole and open workplaces stay bound to this unit).
        /// </summary>
        public ulong AssignedCompanyGuid { get; set; }

        /// <summary>
        /// Optional Paralives LotTypeGUID (Setting.LotType) for commercial units on mixed-use lots.
        /// </summary>
        public ulong CommercialLotTypeGuid { get; set; }

        /// <summary>
        /// Optional custom opening hour (0-24) for commercial units when no Setting.LotType is assigned.
        /// Defaults to 8:00 when null.
        /// </summary>
        public float? CommercialOpenHour { get; set; }

        /// <summary>
        /// Optional custom closing hour (0-24) for commercial units when no Setting.LotType is assigned.
        /// Defaults to 22:00 when null.
        /// </summary>
        public float? CommercialCloseHour { get; set; }

        /// <summary>
        /// Household that owns the property (0 = unowned / available on the market).
        /// </summary>
        public ulong OwnerHouseholdGuid { get; set; }

        public OccupancyStatus Occupancy { get; set; } = OccupancyStatus.Unassigned;

        /// <summary>
        /// Optional custom sale price (null = dynamically computed from ZoneWallObject.GetPrice() + furnishings).
        /// </summary>
        public int? CustomSalePrice { get; set; }

        /// <summary>
        /// Cached unit metrics populated whenever 3D wall zones are loaded (or from blueprints/presets),
        /// used as fallback while the lot is rendered as an unloaded Impostor in Town View.
        /// </summary>
        public int CachedEstimatedValue { get; set; }
        public float CachedAreaSqM { get; set; }
        public int CachedTotalRooms { get; set; }
        public int CachedBedrooms { get; set; }
        public int CachedBathrooms { get; set; }

        /// <summary>
        /// Lease agreement configuration (activated in Phase 4).
        /// </summary>
        public LeaseConfig? Lease { get; set; }

        /// <summary>
        /// InstanceIDs of ZoneObject/ZoneWallObject rooms belonging to this unit.
        /// </summary>
        public List<int> ZoneInstanceIds { get; set; } = new();

        /// <summary>
        /// Subset of ZoneInstanceIds (on Commercial units) restricted to staff/owners only
        /// (e.g. restaurant kitchen, storage room, private back office).
        /// </summary>
        public List<int> StaffOnlyZoneIds { get; set; } = new();

        /// <summary>
        /// Per-floor sample points used to reconcile rooms after ZoneManager.UpdateZonesForLot regenerates zone IDs.
        /// </summary>
        public List<ZoneAnchor> FallbackAnchors { get; set; } = new();

        public bool IsZoneStaffOnly(int zoneInstanceId) => StaffOnlyZoneIds.Contains(zoneInstanceId);

        /// <summary>
        /// Returns true if this unit is a town-operated commercial venue (unowned and Unassigned).
        /// Town-operated units cannot be purchased, rented, or modified by players in gameplay UI.
        /// </summary>
        public bool IsTownOperated() =>
            Category == UnitCategory.Commercial &&
            OwnerHouseholdGuid == 0 &&
            Occupancy == OccupancyStatus.Unassigned;

        /// <summary>
        /// Returns true if the given player household is allowed to buy this unit in normal gameplay.
        /// </summary>
        public bool IsPurchasableByPlayer(ulong buyerHouseholdGuid) =>
            buyerHouseholdGuid != 0 &&
            Category != UnitCategory.Common &&
            !IsTownOperated() &&
            OwnerHouseholdGuid != buyerHouseholdGuid &&
            Occupancy == OccupancyStatus.ForSale;

        public bool HasAnyPublicCustomerZone()
        {
            if (Category != UnitCategory.Commercial || IsOfficeOrCompany)
                return false;

            if (ZoneInstanceIds.Count == 0)
                return true;

            for (int i = 0; i < ZoneInstanceIds.Count; i++)
            {
                if (!StaffOnlyZoneIds.Contains(ZoneInstanceIds[i]))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Returns the household currently controlling daily life in this unit
        /// (the tenant when rented, otherwise the owner).
        /// </summary>
        public ulong GetEffectiveControllerHouseholdGuid()
        {
            if (Occupancy == OccupancyStatus.Rented && Lease != null && Lease.TenantHouseholdGuid != 0)
                return Lease.TenantHouseholdGuid;

            return OwnerHouseholdGuid;
        }

        /// <summary>
        /// Returns true if the given household is currently renting this unit as a tenant.
        /// </summary>
        public bool IsTenant(ulong householdGuid)
        {
            return householdGuid != 0 &&
                Occupancy == OccupancyStatus.Rented &&
                Lease != null &&
                Lease.TenantHouseholdGuid == householdGuid;
        }

        /// <summary>
        /// Returns true if the given household owns this unit and is currently leasing it to a tenant.
        /// </summary>
        public bool IsLandlord(ulong householdGuid)
        {
            return householdGuid != 0 &&
                OwnerHouseholdGuid == householdGuid &&
                Occupancy == OccupancyStatus.Rented &&
                Lease != null &&
                Lease.TenantHouseholdGuid != 0;
        }
    }

    public class LeaseConfig
    {
        public ulong TenantHouseholdGuid { get; set; }
        public int RentPerPeriod { get; set; }
        public int PeriodDays { get; set; } = 7;
        public int SecurityDeposit { get; set; }
        public double NextPaymentTimestamp { get; set; }
        public double LeaseStartTimestamp { get; set; }
        public int MissedPayments { get; set; }
    }

    public class ZoneAnchor
    {
        public int FloorLayer { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public bool IsStaffOnly { get; set; }
    }
}
