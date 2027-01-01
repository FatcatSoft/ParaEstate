using System;
using System.Collections.Generic;
using System.Linq;
using ParaEstate.Models;
using Setting;

namespace ParaEstate.Services
{
    /// <summary>
    /// Manages mixed-use lots (commercial + residential units on the same lot):
    /// - Resolves Setting.LotType definitions and opening hours for commercial units.
    /// - Evaluates whether a mixed-use lot is currently open / visitable by NPCs and players.
    /// - Maps rooms/items to their commercial LotType so TownAutonomy and interaction evaluators work naturally.
    /// </summary>
    public class MixedUseLotService
    {
        public const float DefaultOpenHour = 8f;
        public const float DefaultCloseHour = 22f;

        /// <summary>
        /// Returns all visitable Setting.LotType entries defined in Paralives settings.
        /// </summary>
        public List<LotType> GetAvailableCommercialLotTypes()
        {
            var result = new List<LotType>();
            try
            {
                var lotTypesSetting = Settings.Get<LotTypes>();
                if (lotTypesSetting?.AllLotTypes == null)
                    return result;

                foreach (var lt in lotTypesSetting.AllLotTypes)
                {
                    if (lt == null || lt.GUID == 0)
                        continue;

                    // Prefer visitable / non-default commercial lot types first.
                    if (lt.CanBeVisitedByPlayer)
                    {
                        result.Add(lt);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[MixedUse] Failed to read Setting.LotTypes: {ex.Message}");
            }

            return result;
        }

        public LotType? GetLotType(ulong lotTypeGuid)
        {
            if (lotTypeGuid == 0)
                return null;

            try
            {
                return Settings.Get<LotTypes>()?.GetLotTypeByGUID(lotTypeGuid);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Returns true if the given Setting.LotType GUID represents a non-residential commercial,
        /// shop, pharmacy, rabbit-hole, or public venue lot type (as opposed to Residential/Home/Empty).
        /// </summary>
        public bool IsNonResidentialLotType(ulong lotTypeGuid)
        {
            if (lotTypeGuid == 0)
                return false;

            var lotType = GetLotType(lotTypeGuid);
            if (lotType == null)
                return false;

            ulong defaultLotTypeGuid = 0;
            try { defaultLotTypeGuid = Settings.Get<LotTypes>()?.DefaultLotType ?? 0; }
            catch (Exception ex) { Plugin.LogVerbose("MixedUseLotService", ex); }

            if (defaultLotTypeGuid != 0 && lotTypeGuid == defaultLotTypeGuid)
                return false;

            string name = lotType.DisplayName ?? string.Empty;
            if (string.IsNullOrEmpty(name))
                return false;

            return name.IndexOf("Residen", StringComparison.OrdinalIgnoreCase) < 0 &&
                   name.IndexOf("Home", StringComparison.OrdinalIgnoreCase) < 0 &&
                   name.IndexOf("House", StringComparison.OrdinalIgnoreCase) < 0 &&
                   name.IndexOf("Empty", StringComparison.OrdinalIgnoreCase) < 0;
        }

        public static string GetLocalizedLotTypeName(LotType? lt)
        {
            if (lt == null)
                return Loc.T("mixed_use.custom_commercial");

            try
            {
                string key = lt.TranslationKey;
                if (!string.IsNullOrEmpty(key) && TranslationManager.Has(key))
                {
                    string translated = TranslationManager.Get(key);
                    if (!string.IsNullOrWhiteSpace(translated))
                        return translated;
                }
            }
            catch (Exception ex)
            {
                // Fall back to DisplayName if TranslationManager is not ready.
                Plugin.LogVerbose("MixedUseLotService", ex);
            }

            return !string.IsNullOrWhiteSpace(lt.DisplayName) ? lt.DisplayName : $"LotType #{lt.GUID}";
        }

        public string GetCommercialTypeLabel(PropertyUnit unit)
        {
            if (unit.IsOfficeOrCompany)
                return Loc.T("commercial.type_office_company");

            if (unit.CommercialLotTypeGuid != 0)
            {
                var lt = GetLotType(unit.CommercialLotTypeGuid);
                if (lt != null)
                    return GetLocalizedLotTypeName(lt);
            }

            return Loc.T("mixed_use.custom_commercial");
        }

        public string FormatOpeningHours(PropertyUnit unit)
        {
            if (unit.CommercialLotTypeGuid != 0)
            {
                var lt = GetLotType(unit.CommercialLotTypeGuid);
                if (lt != null)
                {
                    float startH = NormalizeToHours(lt.OpeningHoursStart);
                    float endH = NormalizeToHours(lt.OpeningHoursEnd);
                    if (Math.Abs(endH - startH) < 0.01f || (startH <= 0.01f && endH >= 23.99f))
                        return Loc.T("mixed_use.open_24h");
                    return $"{FormatHour(startH)}-{FormatHour(endH)}";
                }
            }

            float open = unit.CommercialOpenHour ?? DefaultOpenHour;
            float close = unit.CommercialCloseHour ?? DefaultCloseHour;
            if (Math.Abs(close - open) < 0.01f || (open <= 0.01f && close >= 23.99f))
                return Loc.T("mixed_use.open_24h");

            return $"{FormatHour(open)}-{FormatHour(close)}";
        }

        /// <summary>
        /// Returns true if a commercial unit is currently operational (either owned, rented, or town-operated/Unassigned).
        /// Units explicitly listed ForSale or ForRent with no active controller are considered vacant/closed.
        /// </summary>
        public bool IsCommercialUnitOperational(PropertyUnit unit)
        {
            if (unit.Category != UnitCategory.Commercial)
                return false;

            if (unit.GetEffectiveControllerHouseholdGuid() != 0)
                return true;

            return unit.Occupancy == OccupancyStatus.Unassigned;
        }

        /// <summary>
        /// Returns true if the commercial unit is operational AND currently within its opening hours.
        /// </summary>
        public bool IsCommercialUnitOpen(PropertyUnit unit)
        {
            if (!IsCommercialUnitOperational(unit))
                return false;

            if (unit.CommercialLotTypeGuid != 0)
            {
                var lt = GetLotType(unit.CommercialLotTypeGuid);
                if (lt != null)
                {
                    try
                    {
                        return lt.IsOpen();
                    }
                    catch (Exception ex)
                    {
                        // Fall through to hour-based check if IsOpen throws outside gameplay.
                        Plugin.LogVerbose("MixedUseLotService", ex);
                    }
                }
            }

            float openHour = unit.CommercialOpenHour ?? DefaultOpenHour;
            float closeHour = unit.CommercialCloseHour ?? DefaultCloseHour;
            return IsCurrentTimeWithinHours(openHour, closeHour);
        }

        /// <summary>
        /// Returns true if the lot is multi-property and has at least one operational commercial unit
        /// or public common area that visitors/NPCs can visit.
        /// </summary>
        public bool CanLotBeVisitedAsMixedUse(ulong lotGuid)
        {
            if (lotGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                !lotData.IsMultiPropertyEnabled)
            {
                return false;
            }

            foreach (var unit in lotData.Units)
            {
                if (unit.Category == UnitCategory.Commercial &&
                    unit.HasAnyPublicCustomerZone() &&
                    IsCommercialUnitOperational(unit))
                {
                    return true;
                }

                if (unit.Category == UnitCategory.Common && unit.CommonAccess == CommonAccessScope.Public)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Returns true if the lot is multi-property and currently has at least one open public commercial unit
        /// (or a public common plaza/gallery).
        /// </summary>
        public bool IsLotOpenAsMixedUse(ulong lotGuid)
        {
            if (lotGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                !lotData.IsMultiPropertyEnabled)
            {
                return false;
            }

            foreach (var unit in lotData.Units)
            {
                if (unit.Category == UnitCategory.Commercial &&
                    unit.HasAnyPublicCustomerZone() &&
                    IsCommercialUnitOpen(unit))
                {
                    return true;
                }

                if (unit.Category == UnitCategory.Common && unit.CommonAccess == CommonAccessScope.Public)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Checks whether a specific room zone belongs to a commercial unit matching the requested Setting.LotType GUID.
        /// </summary>
        public bool TryGetZoneCommercialLotType(ulong lotGuid, int zoneInstanceId, out ulong commercialLotTypeGuid)
        {
            commercialLotTypeGuid = 0;
            if (lotGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                !lotData.IsMultiPropertyEnabled)
            {
                return false;
            }

            var unit = lotData.FindUnitByZoneId(zoneInstanceId);
            if (unit == null || unit.Category != UnitCategory.Commercial || unit.CommercialLotTypeGuid == 0)
                return false;

            commercialLotTypeGuid = unit.CommercialLotTypeGuid;
            return true;
        }

        private static bool IsCurrentTimeWithinHours(float openHour, float closeHour)
        {
            if (Math.Abs(closeHour - openHour) < 0.01f || (openHour <= 0.01f && closeHour >= 23.99f))
                return true;

            float currentHour = ParaTime.MinutesOfDay / 60f;
            if (openHour < closeHour)
            {
                return currentHour >= openHour && currentHour < closeHour;
            }

            // Overnight schedule (e.g. bar open 18:00 - 02:00).
            return currentHour >= openHour || currentHour < closeHour;
        }

        private static float NormalizeToHours(float rawValue)
        {
            return rawValue > 24f ? rawValue / 60f : rawValue;
        }

        private static string FormatHour(float hour)
        {
            int h = Math.Max(0, Math.Min(23, (int)Math.Floor(hour)));
            int m = Math.Max(0, Math.Min(59, (int)Math.Round((hour - h) * 60f)));
            return $"{h:00}:{m:00}";
        }
    }
}
