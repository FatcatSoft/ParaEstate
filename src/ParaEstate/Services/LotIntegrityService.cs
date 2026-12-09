using System;
using System.Collections.Generic;
using System.Linq;
using ParaEstate.Models;
using Setting;
using UnityEngine;
using UnityEngine.AI;

namespace ParaEstate.Services
{
    /// <summary>
    /// Phase 6 integrity service protecting lot-to-company and rabbit-hole occupation bindings
    /// across proxy lot materialization (CopyProxyLot), multi-property subdivision, ownership changes,
    /// and Live Mode work-shift pathfinding.
    /// </summary>
    public class LotIntegrityService
    {
        private bool _commercialPurchasingApplied;

        private static readonly string[] NonPurchasableCivicKeywords =
        {
            "hospital", "school", "university", "college", "graveyard", "cemetery",
            "park", "beach", "police", "fire", "townhall", "cityhall", "ruins",
            "forest", "playground", "nature", "lake", "river", "plaza", "square",
            "street", "road", "bridge", "station", "airport", "harbor", "port",
            "lighthouse", "observatory", "space", "museum", "community", "library"
        };

        /// <summary>
        /// Enables native player purchasing (Setting.LotType.CanPurchase = true) on commercial and office
        /// lot types (Offices, Shops, Cafés, Restaurants, Gyms, etc.) so players can legitimately buy them
        /// through UILotInfo at their real market price, while keeping civic landmarks (Hospital, School,
        /// Graveyard, Parks, etc.) non-purchasable.
        /// </summary>
        public void EnableCommercialLotPurchasing()
        {
            if (_commercialPurchasingApplied)
                return;

            try
            {
                var lotTypes = Settings.Get<LotTypes>()?.AllLotTypes;
                if (lotTypes == null || lotTypes.Length == 0)
                    return;

                var enabledNames = new List<string>();
                for (int i = 0; i < lotTypes.Length; i++)
                {
                    var lt = lotTypes[i];
                    if (lt == null || lt.GUID == 0 || lt.CanPurchase)
                        continue;

                    string rawName = lt.DisplayName ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(rawName))
                        continue;

                    if (rawName.IndexOf("test", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rawName.IndexOf("debug", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rawName.IndexOf("special", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }

                    bool isCivicLandmark = false;
                    for (int k = 0; k < NonPurchasableCivicKeywords.Length; k++)
                    {
                        if (rawName.IndexOf(NonPurchasableCivicKeywords[k], StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            isCivicLandmark = true;
                            break;
                        }
                    }

                    if (isCivicLandmark)
                        continue;

                    bool isOfficeOrCommercial =
                        lt.CanBeVisitedByPlayer ||
                        rawName.IndexOf("office", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rawName.IndexOf("work", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rawName.IndexOf("business", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        rawName.IndexOf("commercial", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (!isOfficeOrCommercial)
                        continue;

                    lt.CanPurchase = true;
                    enabledNames.Add(rawName);
                }

                _commercialPurchasingApplied = true;
                if (enabledNames.Count > 0)
                {
                    Plugin.Log.LogInfo($"[LotIntegrity] Enabled player purchasing on {enabledNames.Count} commercial/office LotType(s): {string.Join(", ", enabledNames)}");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[LotIntegrity] Failed to enable commercial lot purchasing: {ex.Message}");
            }
        }
        public readonly struct CompanyBindingInfo
        {
            public readonly ulong CompanyGuid;
            public readonly string DisplayName;
            public readonly bool IsRabbitHole;
            public readonly int EmployeeCount;

            public CompanyBindingInfo(ulong companyGuid, string displayName, bool isRabbitHole, int employeeCount)
            {
                CompanyGuid = companyGuid;
                DisplayName = displayName;
                IsRabbitHole = isRabbitHole;
                EmployeeCount = employeeCount;
            }
        }

        public readonly struct CompanyOptionInfo
        {
            public readonly ulong CompanyGuid;
            public readonly string DisplayName;
            public readonly bool IsRabbitHole;
            public readonly ulong HostLotGuid;
            public readonly bool IsOnCurrentLot;
            public readonly bool IsFreeInTown;

            public CompanyOptionInfo(
                ulong companyGuid,
                string displayName,
                bool isRabbitHole,
                ulong hostLotGuid,
                bool isOnCurrentLot)
            {
                CompanyGuid = companyGuid;
                DisplayName = displayName;
                IsRabbitHole = isRabbitHole;
                HostLotGuid = hostLotGuid;
                IsOnCurrentLot = isOnCurrentLot;
                IsFreeInTown = hostLotGuid == 0;
            }
        }

        public static string GetLocalizedCompanyName(Company? company, ulong fallbackGuid = 0)
        {
            if (company == null)
                return fallbackGuid != 0 ? $"Company #{fallbackGuid}" : Loc.T("commercial.company_none");

            try
            {
                if (!string.IsNullOrWhiteSpace(company.DisplayName))
                {
                    string key = "CompanyName_" + company.DisplayName;
                    if (TranslationManager.Has(key))
                    {
                        string translated = TranslationManager.Get(key);
                        if (!string.IsNullOrWhiteSpace(translated))
                            return translated;
                    }
                }
            }
            catch (Exception ex)
            {
                // Fall back to raw DisplayName if TranslationManager is unavailable.
                Plugin.LogVerbose("LotIntegrityService", ex);
            }

            return !string.IsNullOrWhiteSpace(company.DisplayName)
                ? company.DisplayName
                : $"Company #{(company.GUID != 0 ? company.GUID : fallbackGuid)}";
        }

        public string GetCompanyDisplayName(ulong companyGuid)
        {
            if (companyGuid == 0)
                return Loc.T("commercial.company_none");

            try
            {
                var company = Settings.Get<Occupations>()?.GetCompanyByGUID(companyGuid);
                return GetLocalizedCompanyName(company, companyGuid);
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("LotIntegrityService", ex);
            }

            return $"Company #{companyGuid}";
        }

        /// <summary>
        /// Returns available Setting.Company entries for commercial unit dropdowns.
        /// When includeOtherLots is false (normal gameplay), returns only companies already hosted on
        /// currentLotGuid or unassigned anywhere in town.
        /// </summary>
        public List<CompanyOptionInfo> GetCompanyOptions(ulong currentLotGuid, bool includeOtherLots)
        {
            var result = new List<CompanyOptionInfo>();
            Occupations? occSettings = null;
            Company[]? allCompanies = null;
            try
            {
                occSettings = Settings.Get<Occupations>();
                allCompanies = occSettings?.AllCompanies;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("LotIntegrityService", ex);
            }

            if (allCompanies == null || allCompanies.Length == 0)
                return result;

            // Collect companies that actually have at least one defined Occupation in Paralives.
            var companiesWithJobs = new HashSet<ulong>();
            if (occSettings?.AllOccupations != null)
            {
                for (int i = 0; i < occSettings.AllOccupations.Length; i++)
                {
                    var occ = occSettings.AllOccupations[i];
                    if (occ != null && occ.Company != 0)
                        companiesWithJobs.Add(occ.Company);
                }
            }

            ulong canonicalCurrent = currentLotGuid != 0 ? Plugin.ZoneRegistry.ResolveCanonicalLotGuid(currentLotGuid) : 0;
            var currentLotCompanies = canonicalCurrent != 0 ? new HashSet<ulong>(GetLotCompanyGuids(canonicalCurrent)) : new HashSet<ulong>();

            for (int i = 0; i < allCompanies.Length; i++)
            {
                var c = allCompanies[i];
                if (c == null || c.GUID == 0)
                    continue;

                bool onCurrent = currentLotCompanies.Contains(c.GUID);
                string rawName = c.DisplayName ?? string.Empty;
                string localizedName = GetLocalizedCompanyName(c, c.GUID);

                // Always skip obvious dev/test stub companies unless already bound to this lot.
                if (!onCurrent &&
                    (rawName.IndexOf("test", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     rawName.IndexOf("debug", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     localizedName.IndexOf("test", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    continue;
                }

                // In normal gameplay UI (includeOtherLots == false), also hide unused/untranslated companies
                // that have no playable Occupation or no localization entry (e.g. GasStation stub).
                if (!includeOtherLots && !onCurrent)
                {
                    if (companiesWithJobs.Count > 0 && !companiesWithJobs.Contains(c.GUID))
                        continue;

                    bool hasTranslation = false;
                    try
                    {
                        hasTranslation = !string.IsNullOrWhiteSpace(rawName) &&
                                         TranslationManager.Has("CompanyName_" + rawName);
                    }
                    catch (Exception ex)
                    {
                        Plugin.LogVerbose("LotIntegrityService", ex);
                    }

                    if (!hasTranslation)
                        continue;
                }

                ulong hostLotGuid = 0;
                if (onCurrent)
                {
                    hostLotGuid = canonicalCurrent;
                }
                else
                {
                    var hostLot = ResolveActiveLotFromCompany(c.GUID);
                    if (hostLot != null)
                        hostLotGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(hostLot.GUID);
                }

                bool isFree = hostLotGuid == 0;
                if (!includeOtherLots && !onCurrent && !isFree)
                    continue;

                result.Add(new CompanyOptionInfo(c.GUID, localizedName, c.IsRabbitHole, hostLotGuid, onCurrent));
            }

            result.Sort((a, b) =>
            {
                int groupA = a.IsOnCurrentLot ? 0 : (a.IsFreeInTown ? 1 : 2);
                int groupB = b.IsOnCurrentLot ? 0 : (b.IsFreeInTown ? 1 : 2);
                int cmp = groupA.CompareTo(groupB);
                return cmp != 0 ? cmp : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });

            return result;
        }

        /// <summary>
        /// Binds or unbinds a Setting.Company to a specific commercial PropertyUnit and keeps
        /// AssetLot.Data.Companies and PreservedCompanyGuids synchronized.
        /// </summary>
        public bool AssignCompanyToUnit(ulong lotGuid, PropertyUnit unit, ulong newCompanyGuid, out string statusMessage)
        {
            statusMessage = string.Empty;
            if (lotGuid == 0 || unit == null || unit.Category != UnitCategory.Commercial)
                return false;

            ulong canonical = Plugin.ZoneRegistry.EnsureLotMaterializedInSave(lotGuid);
            if (canonical == 0)
                canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);

            var lotData = Plugin.SaveService.GetOrCreateLot(canonical);
            ulong previousCompanyGuid = unit.AssignedCompanyGuid;
            unit.AssignedCompanyGuid = newCompanyGuid;

            Company? newCompanyDef = null;
            if (newCompanyGuid != 0)
            {
                try
                {
                    newCompanyDef = Settings.Get<Occupations>()?.GetCompanyByGUID(newCompanyGuid);
                }
                catch (Exception ex)
                {
                    Plugin.LogVerbose("LotIntegrityService", ex);
                }

                if (newCompanyDef != null && newCompanyDef.IsRabbitHole && unit.CommercialLotTypeGuid == 0)
                {
                    unit.IsOfficeOrCompany = true;
                }
            }

            // Sync AssetLot.Data.Companies & PreservedCompanyGuids
            ulong liveGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonical);
            var lotAsset = LotManager.Instance?.GetLotByGUID(liveGuid != 0 ? liveGuid : canonical)
                ?? LotManager.Instance?.GetLotByGUID(canonical);

            var companySet = new List<ulong>();
            if (lotAsset?.Data?.Companies != null)
            {
                for (int i = 0; i < lotAsset.Data.Companies.Length; i++)
                {
                    ulong c = lotAsset.Data.Companies[i];
                    if (c != 0 && !companySet.Contains(c))
                        companySet.Add(c);
                }
            }

            if (previousCompanyGuid != 0 && previousCompanyGuid != newCompanyGuid)
            {
                bool usedByAnotherUnit = lotData.Units.Any(u => u != unit && u.AssignedCompanyGuid == previousCompanyGuid);
                if (!usedByAnotherUnit)
                {
                    companySet.Remove(previousCompanyGuid);
                }
            }

            if (newCompanyGuid != 0 && !companySet.Contains(newCompanyGuid))
            {
                companySet.Add(newCompanyGuid);
            }

            if (lotAsset?.Data != null)
            {
                lotAsset.Data.Companies = companySet.ToArray();
                lotAsset.IsSaveDirty = true;
            }

            lotData.PreservedCompanyGuids = new List<ulong>(companySet);
            Plugin.SaveService.SaveCurrent();

            statusMessage = newCompanyGuid == 0
                ? Loc.T("commercial.status_company_cleared", unit.DisplayName)
                : Loc.T("commercial.status_company_assigned", unit.DisplayName, GetCompanyDisplayName(newCompanyGuid));

            Plugin.Log.LogInfo($"[LotIntegrity] Unit '{unit.DisplayName}' on lot {canonical} company binding: {previousCompanyGuid} -> {newCompanyGuid}.");
            return true;
        }

        /// <summary>
        /// Resolves the active AssetLot hosting the given Setting.Company GUID by scanning live
        /// LotPerimeterZoneObject.RealLotGUID entries first (matching OccupationsManager.GetLotOfOccupation).
        /// Prevents stale unlinked premade proxy lots left in LotManager.Lots after CopyProxyLot from
        /// hijacking map pins, job offers, and ZoomToLotProcessor.
        /// </summary>
        public AssetLot? ResolveActiveLotFromCompany(ulong companyGuid)
        {
            if (companyGuid == 0 || LotManager.Instance == null || ZoneManager.Instance?.AllZones == null)
                return null;

            var allZones = ZoneManager.Instance.AllZones;
            for (int i = 0; i < allZones.Count; i++)
            {
                if (allZones[i] is not LotPerimeterZoneObject lp || lp == null || lp.IsGlobal)
                    continue;

                ulong realGuid = lp.RealLotGUID;
                if (realGuid == 0)
                    continue;

                var lot = LotManager.Instance.GetLotByGUID(realGuid);
                var companies = lot?.Data?.Companies;
                if (companies == null || companies.Length == 0)
                    continue;

                for (int c = 0; c < companies.Length; c++)
                {
                    if (companies[c] == companyGuid)
                        return lot;
                }
            }

            return null;
        }

        /// <summary>
        /// Resolves the first active AssetLot matching the given Setting.LotType GUID through live
        /// LotPerimeterZoneObject.RealLotGUID entries so stale proxy lots are never returned first.
        /// </summary>
        public AssetLot? ResolveActiveFirstLotFromLotType(ulong lotTypeGuid)
        {
            if (lotTypeGuid == 0 || LotManager.Instance == null || ZoneManager.Instance?.AllZones == null)
                return null;

            var allZones = ZoneManager.Instance.AllZones;
            for (int i = 0; i < allZones.Count; i++)
            {
                if (allZones[i] is not LotPerimeterZoneObject lp || lp == null || lp.IsGlobal)
                    continue;

                ulong realGuid = lp.RealLotGUID;
                if (realGuid == 0)
                    continue;

                var lot = LotManager.Instance.GetLotByGUID(realGuid);
                if (lot?.Data != null && lot.Data.LotTypeGUID == lotTypeGuid)
                    return lot;
            }

            return null;
        }

        /// <summary>
        /// Runs immediately after LotManager.CopyProxyLot materializes a town premade proxy lot into
        /// a persistent savegame AssetLot. Migrates all character & savegame references that vanilla
        /// CopyProxyLot leaves pointing to oldLotGuid or oldProxyGuid (CurrentRabbitHole, WaitingToLoadInLot,
        /// CurrentTownAutonomyTargetLot, LastFrequentedLotGUID, VisitedLots), and verifies Companies/LotTypeGUID.
        /// </summary>
        public void OnProxyLotMaterialized(ulong oldLotGuid, ulong oldProxyGuid, ulong newLotGuid)
        {
            if (newLotGuid == 0)
                return;

            int migratedRabbitHoles = 0;
            int migratedWaiting = 0;
            int migratedTargets = 0;

            try
            {
                var characters = CharacterManager.Instance?.Characters;
                if (characters != null)
                {
                    for (int i = 0; i < characters.Count; i++)
                    {
                        var ch = characters[i];
                        if (ch == null)
                            continue;

                        bool dirty = false;

                        if (MatchesOldGuid(ch.WaitingToLoadInLot, oldLotGuid, oldProxyGuid, newLotGuid))
                        {
                            ch.WaitingToLoadInLot = newLotGuid;
                            migratedWaiting++;
                        }

                        var data = ch.Data;
                        if (data != null)
                        {
                            if (MatchesOldGuid(data.CurrentRabbitHole, oldLotGuid, oldProxyGuid, newLotGuid))
                            {
                                data.CurrentRabbitHole = newLotGuid;
                                migratedRabbitHoles++;
                                dirty = true;
                            }

                            if (MatchesOldGuid(data.CurrentTownAutonomyTargetLot, oldLotGuid, oldProxyGuid, newLotGuid))
                            {
                                data.CurrentTownAutonomyTargetLot = newLotGuid;
                                migratedTargets++;
                                dirty = true;
                            }

                            if (MatchesOldGuid(data.LastFrequentedLotGUID, oldLotGuid, oldProxyGuid, newLotGuid))
                            {
                                data.LastFrequentedLotGUID = newLotGuid;
                                dirty = true;
                            }
                        }

                        if (dirty)
                        {
                            ch.IsSaveDirty = true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[LotIntegrity] Error migrating character references after CopyProxyLot: {ex.Message}");
            }

            try
            {
                var visited = SavedGameManager.Instance?.VisitedLots;
                if (visited != null &&
                    ((oldLotGuid != 0 && visited.Contains(oldLotGuid)) ||
                     (oldProxyGuid != 0 && visited.Contains(oldProxyGuid))))
                {
                    if (!visited.Contains(newLotGuid))
                        visited.Add(newLotGuid);
                }
            }
            catch (Exception ex)
            {
                // Ignore if VisitedLots is unavailable.
                Plugin.LogVerbose("LotIntegrityService", ex);
            }

            // Defensive check: verify Companies and LotTypeGUID were copied onto the materialized lot.
            try
            {
                var newLot = LotManager.Instance?.GetLotByGUID(newLotGuid);
                var oldProxy = oldProxyGuid != 0 ? LotManager.Instance?.GetLotByGUID(oldProxyGuid) : null;
                if (newLot?.Data != null && oldProxy?.Data != null)
                {
                    if ((newLot.Data.Companies == null || newLot.Data.Companies.Length == 0) &&
                        oldProxy.Data.Companies != null && oldProxy.Data.Companies.Length > 0)
                    {
                        newLot.Data.Companies = (ulong[])oldProxy.Data.Companies.Clone();
                        newLot.IsSaveDirty = true;
                        Plugin.Log.LogWarning($"[LotIntegrity] Restored {newLot.Data.Companies.Length} company binding(s) onto materialized lot {newLotGuid}.");
                    }

                    if (newLot.Data.LotTypeGUID == 0 && oldProxy.Data.LotTypeGUID != 0)
                    {
                        newLot.Data.LotTypeGUID = oldProxy.Data.LotTypeGUID;
                        newLot.IsSaveDirty = true;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[LotIntegrity] Error verifying company data on materialized lot {newLotGuid}: {ex.Message}");
            }

            CaptureAndAuditLotIntegrity(newLotGuid);

            if (migratedRabbitHoles > 0 || migratedWaiting > 0 || migratedTargets > 0)
            {
                Plugin.Log.LogInfo(
                    $"[LotIntegrity] Migrated proxy lot {oldLotGuid}/{oldProxyGuid} -> {newLotGuid}: " +
                    $"RabbitHole={migratedRabbitHoles}, WaitingToLoad={migratedWaiting}, AutonomyTarget={migratedTargets}.");
            }
        }

        /// <summary>
        /// Synchronizes and audits AssetLot.Data.Companies and LotTypeGUID against LotMultiPropertyData's
        /// preserved snapshot. Restores accidentally wiped company bindings automatically.
        /// </summary>
        public void CaptureAndAuditLotIntegrity(ulong lotGuid)
        {
            if (lotGuid == 0 || LotManager.Instance == null)
                return;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || !lots.TryGetValue(canonical, out var lotData) || lotData == null)
                return;

            ulong liveGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonical);
            var lotAsset = LotManager.Instance.GetLotByGUID(liveGuid != 0 ? liveGuid : canonical);
            if (lotAsset == null && liveGuid != 0 && liveGuid != canonical)
                lotAsset = LotManager.Instance.GetLotByGUID(canonical);

            if (lotAsset?.Data == null)
                return;

            lotData.PreservedCompanyGuids ??= new List<ulong>();

            var liveCompanies = lotAsset.Data.Companies;
            if (liveCompanies != null && liveCompanies.Length > 0)
            {
                // Keep snapshot in sync with live company bindings.
                var distinct = liveCompanies.Where(c => c != 0).Distinct().ToList();
                if (!distinct.SequenceEqual(lotData.PreservedCompanyGuids))
                {
                    lotData.PreservedCompanyGuids = distinct;
                }
            }
            else if (lotData.PreservedCompanyGuids.Count > 0)
            {
                // Unexpected wipe of AssetLot.Data.Companies: restore from snapshot!
                lotAsset.Data.Companies = lotData.PreservedCompanyGuids.ToArray();
                lotAsset.IsSaveDirty = true;
                Plugin.Log.LogWarning(
                    $"[LotIntegrity] Detected missing AssetLot.Data.Companies on lot {canonical}; " +
                    $"restored {lotData.PreservedCompanyGuids.Count} preserved company binding(s).");
            }

            if (lotAsset.Data.LotTypeGUID != 0)
            {
                if (lotData.OriginalLotTypeGuid == 0)
                    lotData.OriginalLotTypeGuid = lotAsset.Data.LotTypeGUID;
            }
            else if (lotData.OriginalLotTypeGuid != 0)
            {
                lotAsset.Data.LotTypeGUID = lotData.OriginalLotTypeGuid;
                lotAsset.IsSaveDirty = true;
                Plugin.Log.LogWarning(
                    $"[LotIntegrity] Restored missing LotTypeGUID {lotData.OriginalLotTypeGuid} on lot {canonical}.");
            }
        }

        public void AuditAllLoadedMultiPropertyLots()
        {
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return;

            foreach (ulong lotGuid in lots.Keys.ToList())
            {
                CaptureAndAuditLotIntegrity(lotGuid);
            }
        }

        /// <summary>
        /// Returns all Setting.Company GUIDs attached to the specified lot, checking live AssetLot.Data.Companies
        /// first and falling back to LotMultiPropertyData.PreservedCompanyGuids when unloaded/impostor.
        /// </summary>
        public List<ulong> GetLotCompanyGuids(ulong lotGuid)
        {
            var result = new List<ulong>();
            if (lotGuid == 0)
                return result;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            ulong liveGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonical);

            if (LotManager.Instance != null)
            {
                var lot = LotManager.Instance.GetLotByGUID(liveGuid != 0 ? liveGuid : canonical);
                if (lot == null && liveGuid != 0 && liveGuid != canonical)
                    lot = LotManager.Instance.GetLotByGUID(canonical);

                var liveCompanies = lot?.Data?.Companies;
                if (liveCompanies != null && liveCompanies.Length > 0)
                {
                    for (int i = 0; i < liveCompanies.Length; i++)
                    {
                        if (liveCompanies[i] != 0 && !result.Contains(liveCompanies[i]))
                            result.Add(liveCompanies[i]);
                    }
                }
            }

            if (result.Count == 0 &&
                Plugin.SaveService?.CurrentState?.Lots != null &&
                Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) &&
                lotData?.PreservedCompanyGuids != null)
            {
                for (int i = 0; i < lotData.PreservedCompanyGuids.Count; i++)
                {
                    ulong c = lotData.PreservedCompanyGuids[i];
                    if (c != 0 && !result.Contains(c))
                        result.Add(c);
                }
            }

            return result;
        }

        /// <summary>
        /// Returns human-readable company & rabbit-hole binding details (name, rabbit-hole flag, employee count)
        /// for UI badges and integrity checks.
        /// </summary>
        public List<CompanyBindingInfo> GetLotCompanySummary(ulong lotGuid)
        {
            var list = new List<CompanyBindingInfo>();
            var companyGuids = GetLotCompanyGuids(lotGuid);
            if (companyGuids.Count == 0)
                return list;

            Occupations? occSettings = null;
            try
            {
                occSettings = Settings.Get<Occupations>();
            }
            catch (Exception ex)
            {
                // Settings may not be initialized yet.
                Plugin.LogVerbose("LotIntegrityService", ex);
            }

            var characters = CharacterManager.Instance?.Characters;
            var occMgr = OccupationsManager.Instance;

            for (int i = 0; i < companyGuids.Count; i++)
            {
                ulong companyGuid = companyGuids[i];
                Company? company = null;
                try
                {
                    company = occSettings?.GetCompanyByGUID(companyGuid);
                }
                catch (Exception ex)
                {
                    Plugin.LogVerbose("LotIntegrityService", ex);
                }

                string name = GetLocalizedCompanyName(company, companyGuid);
                bool isRabbitHole = company != null && company.IsRabbitHole;

                int employees = 0;
                if (characters != null && occMgr != null)
                {
                    for (int c = 0; c < characters.Count; c++)
                    {
                        var ch = characters[c];
                        if (ch == null || ch.IsDummy)
                            continue;

                        if (occMgr.HasCharacterOccupationInCompany(ch, companyGuid, SchoolJobTypes.Job) ||
                            occMgr.HasCharacterOccupationInCompany(ch, companyGuid, SchoolJobTypes.School))
                        {
                            employees++;
                        }
                    }
                }

                list.Add(new CompanyBindingInfo(companyGuid, name, isRabbitHole, employees));
            }

            return list;
        }

        /// <summary>
        /// Returns true if the character is currently heading to work/school (OccupationIndexToGoTo,
        /// CurrentOccupationIndex, or TownAutonomyForcedOccupation) at a Setting.Company hosted on this lot.
        /// </summary>
        public bool IsCharacterHeadingToWorkAtLot(AssetCharacter? character, ulong lotGuid)
        {
            if (character?.Data == null || lotGuid == 0 || OccupationsManager.Instance == null)
                return false;

            var companies = GetLotCompanyGuids(lotGuid);
            if (companies.Count == 0)
                return false;

            var occMgr = OccupationsManager.Instance;
            int[] candidateIndices =
            {
                character.Data.OccupationIndexToGoTo,
                character.Data.CurrentOccupationIndex,
                character.Data.TownAutonomyForcedOccupation
            };

            for (int i = 0; i < candidateIndices.Length; i++)
            {
                int idx = candidateIndices[i];
                if (idx < 0)
                    continue;

                var occ = occMgr.GetOccupationByIndex(character, idx);
                if (occ != null && occ.Company != 0 && companies.Contains(occ.Company))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Resolves a guaranteed accessible, walkable world position on a multi-property workplace lot
        /// for an employee (including rabbit-hole workers):
        /// 1. Prefers an operational Commercial unit (prioritizing IsOfficeOrCompany units),
        /// 2. Falls back to a Common area (Public first, then ResidentsOnly),
        /// 3. Falls back to the lot's front perimeter / entrance point so the worker ALWAYS reaches the lot
        ///    and triggers rabbit-hole entry without ever targeting a locked Residential apartment.
        /// </summary>
        public bool TryGetWorkplaceOrEntrancePointOnLot(AssetCharacter? character, ulong lotGuid, out Vector3 worldPos)
        {
            worldPos = Vector3.zero;
            if (lotGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots != null &&
                lots.TryGetValue(canonical, out var lotData) &&
                lotData != null &&
                lotData.IsMultiPropertyEnabled)
            {
                // 1. Operational Commercial unit:
                //    - Prefer the exact unit hosting the worker's target Setting.Company (if bound via AssignedCompanyGuid),
                //    - Otherwise prefer IsOfficeOrCompany units, then any operational Commercial unit.
                ulong targetCompanyGuid = GetCharacterTargetCompanyOnLot(character, canonical);
                var commercialUnits = lotData.Units
                    .Where(u => u.Category == UnitCategory.Commercial && Plugin.MixedUse.IsCommercialUnitOperational(u))
                    .OrderByDescending(u => targetCompanyGuid != 0 && u.AssignedCompanyGuid == targetCompanyGuid)
                    .ThenByDescending(u => u.IsOfficeOrCompany)
                    .ToList();

                for (int i = 0; i < commercialUnits.Count; i++)
                {
                    if (AccessControlService.TryGetUnitInteriorPoint(canonical, commercialUnits[i], out worldPos))
                        return true;
                }

                // 2. Common area (Public first, then ResidentsOnly — employees are allowed in ResidentsOnly).
                var commonUnits = lotData.Units
                    .Where(u => u.Category == UnitCategory.Common)
                    .OrderBy(u => u.CommonAccess == CommonAccessScope.Public ? 0 : 1)
                    .ToList();

                for (int i = 0; i < commonUnits.Count; i++)
                {
                    if (AccessControlService.TryGetUnitInteriorPoint(canonical, commonUnits[i], out worldPos))
                        return true;
                }
            }

            // 3. Exterior front perimeter / entrance point on NavMesh (always accessible for rabbit holes).
            return TryGetLotFrontEntrancePoint(character, canonical, out worldPos);
        }

        /// <summary>
        /// Blocks bulldozing an entire lot in normal gameplay if it hosts active town companies with
        /// employed Parafolk, preventing accidental breakage of rabbit-hole careers.
        /// Bypassed in Sandbox Build Anywhere mode.
        /// </summary>
        public bool ShouldBlockBulldozeForActiveWorkplaces(ulong lotGuid, out string? reason)
        {
            reason = null;
            if (lotGuid == 0 || Plugin.BuildPermissions.SandboxBuildAnywhere)
                return false;

            var summary = GetLotCompanySummary(lotGuid);
            if (summary.Count == 0)
                return false;

            int totalEmployees = summary.Sum(s => s.EmployeeCount);
            if (totalEmployees <= 0 && !summary.Any(s => s.IsRabbitHole))
                return false;

            string names = string.Join(", ", summary.Select(s => s.DisplayName));
            reason = Loc.T("build.no_bulldoze_active_workplace", names);
            return true;
        }

        private static bool TryGetLotFrontEntrancePoint(AssetCharacter? character, ulong lotGuid, out Vector3 worldPos)
        {
            worldPos = Vector3.zero;
            if (ZoneManager.Instance == null)
                return false;

            ulong liveGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(lotGuid);
            var perim = ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(liveGuid != 0 ? liveGuid : lotGuid)
                ?? ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(lotGuid);

            if (perim == null)
                return false;

            Vector3 probe = perim.AveragePosition;
            if (PathfindingManager.Instance != null)
            {
                try
                {
                    Vector3 refPos = character?.Data != null ? character.Data.Position : perim.AveragePosition;
                    var (_, frontPos) = PathfindingManager.Instance.GetClosestFrontSegment(refPos, perim);
                    if (frontPos != Vector3.zero)
                    {
                        // Step slightly inward from the street edge so the character stands inside the lot perimeter
                        // (required for SetCurrentLotAsRabbitHoleProcessor / CharacterManager.GetLotForCharacter).
                        probe = Vector3.Lerp(frontPos, perim.AveragePosition, 0.15f);
                    }

                    var (navPos, valid) = PathfindingManager.Instance.GetClosestPositionOnNavMesh(probe);
                    if (valid && navPos != Vector3.zero)
                    {
                        worldPos = navPos;
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    // Fall through to Unity NavMesh.SamplePosition.
                    Plugin.LogVerbose("LotIntegrityService", ex);
                }
            }

            if (NavMesh.SamplePosition(probe, out var hit, 3.0f, NavMesh.AllAreas))
            {
                worldPos = hit.position;
                return true;
            }

            if (probe != Vector3.zero)
            {
                worldPos = probe;
                return true;
            }

            return false;
        }

        private static ulong GetCharacterTargetCompanyOnLot(AssetCharacter? character, ulong lotGuid)
        {
            if (character?.Data == null || OccupationsManager.Instance == null)
                return 0;

            var occMgr = OccupationsManager.Instance;
            int[] candidateIndices =
            {
                character.Data.OccupationIndexToGoTo,
                character.Data.CurrentOccupationIndex,
                character.Data.TownAutonomyForcedOccupation
            };

            for (int i = 0; i < candidateIndices.Length; i++)
            {
                int idx = candidateIndices[i];
                if (idx < 0)
                    continue;

                var occ = occMgr.GetOccupationByIndex(character, idx);
                if (occ != null && occ.Company != 0)
                    return occ.Company;
            }

            return 0;
        }

        private static bool MatchesOldGuid(ulong value, ulong oldLotGuid, ulong oldProxyGuid, ulong newLotGuid)
        {
            if (value == 0 || value == newLotGuid)
                return false;

            return (oldLotGuid != 0 && value == oldLotGuid) ||
                   (oldProxyGuid != 0 && value == oldProxyGuid);
        }
    }
}
