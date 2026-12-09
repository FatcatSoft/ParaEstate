using System.Collections.Generic;
using Newtonsoft.Json;

namespace ParaEstate.Models
{
    /// <summary>
    /// Portable, household-agnostic blueprint of a multi-property lot.
    /// Used both for Steam Workshop / Library premade lots (.lot.meta) and for New Game presets.
    /// Room anchors are stored in lot-local coordinates (relative to the lot center) so the layout
    /// survives placement on different lots and rotation during premade lot placement.
    /// </summary>
    public class LotBlueprint
    {
        [JsonProperty("v")]
        public int SchemaVersion { get; set; } = 1;

        [JsonProperty("name")]
        public string? LotName { get; set; }

        [JsonProperty("lotGuid")]
        public ulong SourceLotGuid { get; set; }

        [JsonProperty("lotType")]
        public ulong OriginalLotTypeGuid { get; set; }

        [JsonProperty("companies")]
        public List<ulong> PreservedCompanyGuids { get; set; } = new();

        [JsonProperty("units")]
        public List<UnitBlueprint> Units { get; set; } = new();
    }

    public class UnitBlueprint
    {
        [JsonProperty("n")]
        public string DisplayName { get; set; } = "Unit";

        [JsonProperty("cat")]
        public UnitCategory Category { get; set; } = UnitCategory.Residential;

        [JsonProperty("acc")]
        public CommonAccessScope CommonAccess { get; set; } = CommonAccessScope.ResidentsOnly;

        [JsonProperty("off")]
        public bool IsOfficeOrCompany { get; set; }

        [JsonProperty("cmp")]
        public ulong AssignedCompanyGuid { get; set; }

        [JsonProperty("lt")]
        public ulong CommercialLotTypeGuid { get; set; }

        [JsonProperty("oh")]
        public float? CommercialOpenHour { get; set; }

        [JsonProperty("ch")]
        public float? CommercialCloseHour { get; set; }

        [JsonProperty("occ")]
        public OccupancyStatus DefaultOccupancy { get; set; } = OccupancyStatus.ForSale;

        [JsonProperty("sp")]
        public int? CustomSalePrice { get; set; }

        [JsonProperty("val")]
        public int CachedEstimatedValue { get; set; }

        [JsonProperty("area")]
        public float CachedAreaSqM { get; set; }

        [JsonProperty("rm")]
        public int CachedTotalRooms { get; set; }

        [JsonProperty("bd")]
        public int CachedBedrooms { get; set; }

        [JsonProperty("ba")]
        public int CachedBathrooms { get; set; }

        [JsonProperty("rp")]
        public int? DefaultRentPerPeriod { get; set; }

        [JsonProperty("rd")]
        public int? DefaultRentPeriodDays { get; set; }

        [JsonProperty("dep")]
        public int? DefaultSecurityDeposit { get; set; }

        [JsonProperty("anchors")]
        public List<LocalZoneAnchor> LocalAnchors { get; set; } = new();
    }

    public class LocalZoneAnchor
    {
        [JsonProperty("l")]
        public int FloorLayer { get; set; }

        [JsonProperty("x")]
        public float LocalX { get; set; }

        [JsonProperty("y")]
        public float LocalY { get; set; }

        [JsonProperty("z")]
        public float LocalZ { get; set; }

        [JsonProperty("s")]
        public bool IsStaffOnly { get; set; }

        [JsonProperty("id")]
        public int SourceZoneId { get; set; }
    }
}
