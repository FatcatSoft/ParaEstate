using System;
using System.Collections.Generic;
using ParaEstate.Models;
using ParaEstate.UI;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace ParaEstate.Services
{
    public enum DoorVisitActionKind
    {
        Visit = 0,
        EndVisit = 1
    }

    public sealed class DoorVisitOption
    {
        public ulong LotGuid;
        public string UnitId = string.Empty;
        public string UnitDisplayName = string.Empty;
        public ulong HostHouseholdGuid;
        public string HostHouseholdName = string.Empty;
        public DoorVisitActionKind ActionKind;
        public bool IsHostHome;
        public bool IsCondoEntrance;

        public bool IsDisabled => ActionKind == DoorVisitActionKind.Visit && !IsHostHome;
    }

    /// <summary>
    /// Evaluates Live Mode privacy, autonomy, and guest access rules for multi-property lots:
    /// - Common (Public): open to everyone.
    /// - Common (ResidentsOnly): open to unit owners/tenants on the lot and their invited guests.
    /// - Commercial: open to public/customers and owners (full opening hours in Phase 4).
    /// - Residential: open to unit owner/tenant and their guests (blocked for neighbors/strangers).
    /// </summary>
    public partial class AccessControlService
    {
        /// <summary>
        /// In-game minutes after leaving the lot (or leaving the visited apartment for same-lot neighbors)
        /// before a temporary guest pass automatically expires (60 in-game minutes = 1 in-game hour).
        /// </summary>
        public const double GuestPassExpirationMinutes = 60.0;

        private sealed class GuestPassState
        {
            public ulong LotGuid;
            public string UnitId = string.Empty;
            public ulong CharacterGuid;
            public double GrantedAtGameMinutes;
            public double LeftAtGameMinutes = -1.0;
            public bool HasArrived;
        }

        // Explicit temporary guest passes: key = (canonicalLotGuid, unitId, guestCharacterGuid).
        private readonly Dictionary<(ulong LotGuid, string UnitId, ulong CharacterGuid), GuestPassState> _explicitGuests = new();
        private double _lastGuestCheckGameMinutes = -1.0;

        // Evening return-home scheduling for NPC multi-property residents (18:30 - 06:00).
        private const float EveningReturnStartHour = 18.5f;
        private const float EveningReturnEndHour = 6.0f;
        private double _lastEveningReturnCheckMinutes = -1.0;
        private readonly Dictionary<ulong, double> _npcEveningReturnCooldownUntil = new();

        public void GrantGuestPass(ulong lotGuid, string unitId, ulong guestCharacterGuid)
        {
            if (lotGuid == 0 || string.IsNullOrEmpty(unitId) || guestCharacterGuid == 0)
                return;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            var key = (canonical, unitId, guestCharacterGuid);
            double now = ParaTime.TotalMinutes;

            if (_explicitGuests.TryGetValue(key, out var existing))
            {
                existing.GrantedAtGameMinutes = now;
                existing.LeftAtGameMinutes = -1.0;
                return;
            }

            _explicitGuests[key] = new GuestPassState
            {
                LotGuid = canonical,
                UnitId = unitId,
                CharacterGuid = guestCharacterGuid,
                GrantedAtGameMinutes = now,
                LeftAtGameMinutes = -1.0,
                HasArrived = false
            };
            RoomVisibilityService.Instance?.MarkDirty();
        }

        public void RevokeGuestPass(ulong lotGuid, string unitId, ulong guestCharacterGuid)
        {
            if (lotGuid == 0 || string.IsNullOrEmpty(unitId) || guestCharacterGuid == 0)
                return;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            _explicitGuests.Remove((canonical, unitId, guestCharacterGuid));
            RoomVisibilityService.Instance?.MarkDirty();
        }

        public void RevokeAllGuestPassesForCharacterOnLot(ulong lotGuid, ulong guestCharacterGuid)
        {
            if (lotGuid == 0 || guestCharacterGuid == 0 || _explicitGuests.Count == 0)
                return;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            List<(ulong, string, ulong)>? toRemove = null;
            foreach (var key in _explicitGuests.Keys)
            {
                if (key.LotGuid == canonical && key.CharacterGuid == guestCharacterGuid)
                {
                    toRemove ??= new List<(ulong, string, ulong)>();
                    toRemove.Add(key);
                }
            }

            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                    _explicitGuests.Remove(toRemove[i]);
            }
        }

        public void ClearAllGuestPasses()
        {
            _explicitGuests.Clear();
            _lastGuestCheckGameMinutes = -1.0;
            _lastEveningReturnCheckMinutes = -1.0;
            _npcEveningReturnCooldownUntil.Clear();
        }

        /// <summary>
        /// Copies currently active temporary guest passes into the save sidecar state before flushing to disk.
        /// </summary>
        public void SyncGuestPassesToSaveState(SaveMultiPropertyState? state)
        {
            if (state == null)
                return;

            state.ActiveGuestPasses ??= new List<PersistedGuestPass>();
            state.ActiveGuestPasses.Clear();

            foreach (var pass in _explicitGuests.Values)
            {
                if (pass.LotGuid == 0 || string.IsNullOrEmpty(pass.UnitId) || pass.CharacterGuid == 0)
                    continue;

                state.ActiveGuestPasses.Add(new PersistedGuestPass
                {
                    LotGuid = pass.LotGuid,
                    UnitId = pass.UnitId,
                    CharacterGuid = pass.CharacterGuid,
                    GrantedAtGameMinutes = pass.GrantedAtGameMinutes,
                    LeftAtGameMinutes = pass.LeftAtGameMinutes,
                    HasArrived = pass.HasArrived
                });
            }
        }

        /// <summary>
        /// Restores active temporary guest passes from the loaded save sidecar state so players
        /// who saved while visiting another apartment keep their access on reload.
        /// </summary>
        public void RestoreGuestPassesFromSaveState(SaveMultiPropertyState? state)
        {
            ClearAllGuestPasses();

            var persisted = state?.ActiveGuestPasses;
            if (persisted == null || persisted.Count == 0)
                return;

            for (int i = 0; i < persisted.Count; i++)
            {
                var p = persisted[i];
                if (p == null || p.LotGuid == 0 || string.IsNullOrEmpty(p.UnitId) || p.CharacterGuid == 0)
                    continue;

                ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(p.LotGuid);
                if (canonical == 0)
                    canonical = p.LotGuid;

                var key = (canonical, p.UnitId, p.CharacterGuid);
                _explicitGuests[key] = new GuestPassState
                {
                    LotGuid = canonical,
                    UnitId = p.UnitId,
                    CharacterGuid = p.CharacterGuid,
                    GrantedAtGameMinutes = p.GrantedAtGameMinutes,
                    LeftAtGameMinutes = p.LeftAtGameMinutes,
                    HasArrived = p.HasArrived
                };
            }

            if (_explicitGuests.Count > 0)
            {
                Plugin.Log.LogInfo($"[AccessControl] Restored {_explicitGuests.Count} active guest pass(es) from save sidecar.");
                RoomVisibilityService.Instance?.MarkDirty();
            }
        }

        /// <summary>
        /// Called periodically from AdvanceTime.Update. During evening/night hours (18:30 - 06:00),
        /// gently sends non-working NPC residents of loaded multi-property lots back to their own
        /// residential apartments so apartment buildings feel lived-in and neighbors are home to visit.
        /// </summary>
        public void ProcessNpcEveningReturnHome()
        {
            if (ParaTime.IsPaused || SavedGameManager.Instance == null || !SavedGameManager.Instance.HasLoadedSavedGame)
                return;

            double now = ParaTime.TotalMinutes;
            if (now <= 0.0)
                return;

            // Throttle to every 10 in-game minutes.
            if (_lastEveningReturnCheckMinutes >= 0.0 && Math.Abs(now - _lastEveningReturnCheckMinutes) < 10.0)
                return;

            _lastEveningReturnCheckMinutes = now;

            float hour = ParaTime.MinutesOfDay / 60f;
            bool isEveningOrNight = hour >= EveningReturnStartHour || hour < EveningReturnEndHour;
            if (!isEveningOrNight)
                return;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            var hhMgr = HouseholdManager.Instance;
            var charMgr = CharacterManager.Instance;
            var lotMgr = LotManager.Instance;
            if (lots == null || lots.Count == 0 || hhMgr == null || charMgr == null || lotMgr == null)
                return;

            ulong playerHhGuid = hhMgr.CurrentHouseholdGUID;
            ulong goHomeGuid = 0;
            try
            {
                goHomeGuid = global::Settings.Get<Setting.Interactions>()?.GoHomeInteraction ?? 0;
            }
            catch (Exception ex)
            {
                Plugin.LogVerbose("AccessControlService", ex);
            }

            foreach (var kvp in lots)
            {
                ulong canonicalLot = kvp.Key;
                var lotData = kvp.Value;
                if (lotData == null || !lotData.IsMultiPropertyEnabled)
                    continue;

                ulong liveLotGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalLot);
                if (liveLotGuid == 0)
                    liveLotGuid = canonicalLot;

                var assetLot = lotMgr.GetLotByGUID(liveLotGuid) ?? lotMgr.GetLotByGUID(canonicalLot);
                if (assetLot == null || assetLot.ReplacedByImpostor)
                    continue;

                for (int u = 0; u < lotData.Units.Count; u++)
                {
                    var unit = lotData.Units[u];
                    if (unit.Category != UnitCategory.Residential)
                        continue;

                    ulong hostHhGuid = unit.GetEffectiveControllerHouseholdGuid();
                    if (hostHhGuid == 0 || hostHhGuid == playerHhGuid)
                        continue;

                    var hh = hhMgr.GetHouseholdByGUID(hostHhGuid);
                    var members = hh?.Data?.Characters;
                    if (members == null || members.Count == 0)
                        continue;

                    for (int m = 0; m < members.Count; m++)
                    {
                        var ch = charMgr.GetCharacterByGUID(members[m]);
                        if (ch?.Data == null || ch.Data.IsDeadOrTakenAway || ch.Data.IsAtDaycare)
                            continue;

                        if (_npcEveningReturnCooldownUntil.TryGetValue(ch.GUID, out double cooldownUntil) && now < cooldownUntil)
                            continue;

                        // Already inside their own apartment.
                        if (IsCharacterInsideUnit(ch, canonicalLot, unit.UnitId))
                            continue;

                        // Do not interrupt work, school, evening shifts, or rabbit-hole activities.
                        if (IsCharacterWorkingOrScheduledSoon(ch))
                            continue;

                        // Do not pull an NPC out of an active social group with the player's household.
                        if (playerHhGuid != 0 && IsInSocialGroupWithHousehold(ch.GUID, playerHhGuid))
                            continue;

                        // Already heading home via GoHome interaction.
                        if (goHomeGuid != 0 && HasInteractionInQueue(ch, goHomeGuid))
                            continue;

                        if (!TryGetUnitInteriorPoint(canonicalLot, unit, out Vector3 homePos))
                            continue;

                        _npcEveningReturnCooldownUntil[ch.GUID] = now + 45.0;

                        try
                        {
                            // Keep TownAutonomy from immediately sending them back out to a fake home overnight.
                            bool wasOutOfTown =
                                ch.Data.TownAutonomyDestinationState == Setting.TownAutonomyDestinationState.OutOfTown ||
                                ch.Data.TownAutonomyDestinationState == Setting.TownAutonomyDestinationState.HeadingOutOfTown;

                            charMgr.ResetTownAutonomy(ch);
                            ch.Data.CurrentTownAutonomyTargetLot = liveLotGuid;
                            ch.Data.EndOfCurrentTownAutonomyAction = now + 360.0;

                            if (wasOutOfTown && charMgr.GetLoadedCharacterVisual(ch.GUID) == null)
                            {
                                // NPC was unloaded off-map in a fake home; place them home directly inside their unit.
                                ch.Data.CurrentInteractionsInQueue?.Clear();
                                PathfindingManager.Instance?.SetCharacterPathfindingDataToNull(ch);
                                ch.Data.Position = homePos;
                                Plugin.Log.LogInfo($"[AccessControl] Evening return: brought off-map NPC {ch.GUID} home to '{unit.DisplayName}' on lot {liveLotGuid}.");
                            }
                            else if (goHomeGuid != 0 && InteractionManager.Instance != null)
                            {
                                var newInteraction = new InteractionManager.NewInteractionValues
                                {
                                    InteractionSettingGUID = goHomeGuid,
                                    LotGUID = liveLotGuid,
                                    Target = new InteractionTarget { WorldPosition = homePos },
                                    Characters = new List<ulong> { ch.GUID },
                                    IsIdleAutonomous = true
                                };

                                InteractionManager.Instance.AddToInteractionQueueOfCharacter(
                                    ch,
                                    newInteraction,
                                    0,
                                    0,
                                    -1,
                                    -1,
                                    false,
                                    false);

                                Plugin.Log.LogInfo($"[AccessControl] Evening return: queued GoHome for NPC {ch.GUID} -> '{unit.DisplayName}' at {homePos}.");
                            }
                        }
                        catch (Exception ex)
                        {
                            Plugin.Log.LogWarning($"[AccessControl] Evening return skipped for {ch.GUID}: {ex.Message}");
                        }
                    }
                }
            }
        }

        private static bool HasInteractionInQueue(AssetCharacter ch, ulong interactionGuid)
        {
            var queue = ch.Data?.CurrentInteractionsInQueue;
            if (queue == null)
                return false;

            for (int i = 0; i < queue.Count; i++)
            {
                if (queue[i] != null && queue[i].InteractionSettingGUID == interactionGuid)
                    return true;
            }

            return false;
        }

        private static bool IsCharacterWorkingOrScheduledSoon(AssetCharacter ch)
        {
            if (ch.Data == null)
                return false;

            if (ch.Data.CurrentOccupationIndex >= 0 ||
                ch.Data.OccupationIndexToGoTo >= 0 ||
                ch.Data.TownAutonomyForcedOccupation >= 0 ||
                ch.Data.CurrentRabbitHole != 0)
            {
                return true;
            }

            var occMgr = OccupationsManager.Instance;
            var occupations = ch.Data.Occupations;
            if (occMgr == null || occupations == null || occupations.Count == 0)
                return false;

            int dayOfWeek = ParaTime.DayOfWeek;
            float minutesNow = ParaTime.MinutesOfDay;
            float minutesSoon = (minutesNow + 60f) % 1440f;
            int daySoon = minutesNow + 60f >= 1440f ? (dayOfWeek + 1) % 7 : dayOfWeek;

            for (int i = 0; i < occupations.Count; i++)
            {
                if (occMgr.ShouldBeWorkingNow(ch, i))
                    return true;

                try
                {
                    var soon = occMgr.CheckIfInSchedule(ch, i, daySoon, minutesSoon, true, false);
                    if (soon.Item1)
                        return true;
                }
                catch (Exception ex)
                {
                    Plugin.LogVerbose("AccessControlService", ex);
                }
            }

            return false;
        }

        /// <summary>
        /// Periodically called from AdvanceTime.Update to expire guest passes 1 in-game hour
        /// after the guest leaves the lot (or leaves the visited unit if they live on the same lot).
        /// </summary>
        public void ProcessGuestPassExpirations()
        {
            if (_explicitGuests.Count == 0 || ParaTime.IsPaused)
                return;

            double now = ParaTime.TotalMinutes;
            if (now <= 0.0)
                return;

            // Throttle to once per in-game minute.
            if (_lastGuestCheckGameMinutes >= 0.0 && Math.Abs(now - _lastGuestCheckGameMinutes) < 1.0)
                return;

            _lastGuestCheckGameMinutes = now;

            var charMgr = CharacterManager.Instance;
            if (charMgr == null)
                return;

            List<GuestPassState>? expired = null;

            foreach (var state in _explicitGuests.Values)
            {
                var ch = charMgr.GetCharacterByGUID(state.CharacterGuid);
                if (ch?.Data == null || ch.Data.IsDeadOrTakenAway)
                {
                    expired ??= new List<GuestPassState>();
                    expired.Add(state);
                    continue;
                }

                ulong charHh = GetCharacterHouseholdGuid(ch);
                bool isSameLotResident = charHh != 0 &&
                    Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(state.LotGuid, charHh);

                bool isPresent;
                if (isSameLotResident)
                {
                    isPresent = IsCharacterInsideUnit(ch, state.LotGuid, state.UnitId);
                }
                else
                {
                    isPresent = IsCharacterOnLot(ch, state.LotGuid);
                }

                if (isPresent)
                {
                    state.HasArrived = true;
                    state.LeftAtGameMinutes = -1.0;
                }
                else
                {
                    if (state.HasArrived)
                    {
                        if (state.LeftAtGameMinutes < 0.0)
                        {
                            state.LeftAtGameMinutes = now;
                        }
                        else if (now - state.LeftAtGameMinutes >= GuestPassExpirationMinutes)
                        {
                            expired ??= new List<GuestPassState>();
                            expired.Add(state);
                        }
                    }
                    else if (now - state.GrantedAtGameMinutes >= GuestPassExpirationMinutes)
                    {
                        // Guest never arrived within 1 in-game hour of being granted access.
                        expired ??= new List<GuestPassState>();
                        expired.Add(state);
                    }
                }
            }

            if (expired == null)
                return;

            ulong currentPlayerHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            HashSet<(ulong LotGuid, string UnitId)>? notifiedUnits = null;

            for (int i = 0; i < expired.Count; i++)
            {
                var st = expired[i];
                _explicitGuests.Remove((st.LotGuid, st.UnitId, st.CharacterGuid));
                Plugin.Log.LogInfo($"[AccessControl] Guest pass expired for character {st.CharacterGuid} on lot {st.LotGuid} unit '{st.UnitId}'.");

                if (currentPlayerHh != 0)
                {
                    var ch = charMgr.GetCharacterByGUID(st.CharacterGuid);
                    if (ch != null && GetCharacterHouseholdGuid(ch) == currentPlayerHh)
                    {
                        notifiedUnits ??= new HashSet<(ulong, string)>();
                        if (notifiedUnits.Add((st.LotGuid, st.UnitId)))
                        {
                            string hostName = ResolveUnitHostName(st.LotGuid, st.UnitId);
                            UnitEditorWindow.Instance?.ShowNotificationToast(Loc.T("visit.expired", hostName));
                        }
                    }
                }
            }
        }

        private static string ResolveUnitHostName(ulong lotGuid, string unitId)
        {
            if (Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out var lotData) && lotData != null)
            {
                var unit = lotData.Units.Find(u => u.UnitId == unitId);
                if (unit != null)
                {
                    ulong controller = unit.GetEffectiveControllerHouseholdGuid();
                    if (controller != 0)
                        return Plugin.Ownership.GetHouseholdDisplayName(controller);
                    return unit.DisplayName;
                }
            }

            return unitId;
        }

        private static bool IsCharacterInsideUnit(AssetCharacter character, ulong canonicalLotGuid, string unitId)
        {
            if (character?.Data == null)
                return false;

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonicalLotGuid, out var lotData) || lotData == null)
                return false;

            var unit = lotData.Units.Find(u => u.UnitId == unitId);
            if (unit == null)
                return false;

            if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(character.Data.Position, out ulong foundLot, out var zone, canonicalLotGuid) &&
                foundLot == canonicalLotGuid &&
                zone != null &&
                unit.ZoneInstanceIds.Contains(zone.InstanceID))
            {
                return true;
            }

            return false;
        }

        private static bool IsCharacterOnLot(AssetCharacter character, ulong canonicalLotGuid)
        {
            if (character?.Data == null || canonicalLotGuid == 0)
                return false;

            if (CharacterManager.Instance != null)
            {
                ulong curLot = CharacterManager.Instance.GetLotForCharacter(character, false);
                if (curLot != 0 && Plugin.ZoneRegistry.ResolveCanonicalLotGuid(curLot) == canonicalLotGuid)
                    return true;
            }

            var perim = character.Data.OnLotPerimeterZone;
            if (perim != null)
            {
                ulong perimLot = perim.RealLotGUID != 0 ? perim.RealLotGUID : perim.LotGUID;
                if (perimLot != 0 && Plugin.ZoneRegistry.ResolveCanonicalLotGuid(perimLot) == canonicalLotGuid)
                    return true;
            }

            if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(character.Data.Position, out ulong foundLot, out _, canonicalLotGuid) &&
                foundLot == canonicalLotGuid)
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// Returns true if at least one member of the specified household is currently physically present
        /// on the given lot (not dead, not at daycare, and not inside a rabbit hole).
        /// </summary>
        public bool IsAnyHouseholdMemberOnLot(ulong lotGuid, ulong householdGuid)
        {
            if (lotGuid == 0 || householdGuid == 0)
                return false;

            var hh = HouseholdManager.Instance?.GetHouseholdByGUID(householdGuid);
            var memberGuids = hh?.Data?.Characters;
            var charMgr = CharacterManager.Instance;
            if (memberGuids == null || memberGuids.Count == 0 || charMgr == null)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);

            for (int i = 0; i < memberGuids.Count; i++)
            {
                var member = charMgr.GetCharacterByGUID(memberGuids[i]);
                if (member?.Data == null || member.Data.IsDeadOrTakenAway || member.Data.IsAtDaycare)
                    continue;

                if (member.Data.CurrentRabbitHole != 0)
                    continue;

                if (IsCharacterOnLot(member, canonical))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Zero-allocation pre-filter for Live Mode hover checks (InteractionManager.ItemHasInteractions)
        /// that rejects non-wall items, vanilla lots, and interior walls BEFORE calling
        /// GetComponentInChildren&lt;ItemObjectDoor&gt;() or allocating character/option lists.
        /// </summary>
        public bool CouldBeVisitDoor(ItemObjectRoot? item)
        {
            if (item == null)
                return false;

            var wall = item.WallSectionPlacedOn?.Wall;
            if (wall == null || wall.LotPlacedOnGUID == 0)
                return false;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
                return false;

            ulong canonicalLot = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(wall.LotPlacedOnGUID);
            if (!lots.TryGetValue(canonicalLot, out var lotData) ||
                lotData == null ||
                !lotData.IsMultiPropertyEnabled)
            {
                return false;
            }

            if (!Plugin.ZoneRegistry.TryGetWallSides(canonicalLot, wall.InstanceID, out var sides) || sides == null)
                return false;

            PropertyUnit? unitA = sides.ZoneOnSideA.HasValue ? lotData.FindUnitByZoneId(sides.ZoneOnSideA.Value) : null;
            PropertyUnit? unitB = sides.ZoneOnSideB.HasValue ? lotData.FindUnitByZoneId(sides.ZoneOnSideB.Value) : null;
            return unitA != unitB;
        }

        /// <summary>
        /// Inspects a clicked item to determine whether it is a condo entrance door (leading into a ResidentsOnly
        /// Common area) or a residential apartment entry door on a multi-property lot, and builds the list of
        /// Visit / End Visit options available for the selected characters.
        /// </summary>
        public bool TryGetDoorVisitOptions(
            ItemObjectRoot? item,
            IReadOnlyList<AssetCharacter>? selectedCharacters,
            out List<DoorVisitOption> options)
        {
            options = null!;
            if (item == null || selectedCharacters == null || selectedCharacters.Count == 0)
                return false;

            var wall = item.WallSectionPlacedOn?.Wall;
            if (wall == null || wall.LotPlacedOnGUID == 0)
                return false;

            ulong canonicalLot = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(wall.LotPlacedOnGUID);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonicalLot, out var lotData) ||
                lotData == null ||
                !lotData.IsMultiPropertyEnabled)
            {
                return false;
            }

            if (!Plugin.ZoneRegistry.TryGetWallSides(canonicalLot, wall.InstanceID, out var sides) || sides == null)
                return false;

            PropertyUnit? unitA = sides.ZoneOnSideA.HasValue ? lotData.FindUnitByZoneId(sides.ZoneOnSideA.Value) : null;
            PropertyUnit? unitB = sides.ZoneOnSideB.HasValue ? lotData.FindUnitByZoneId(sides.ZoneOnSideB.Value) : null;

            // Ignore interior doors inside the same unit (or between two unassigned rooms).
            if (unitA == unitB)
                return false;

            if (item.GetComponentInChildren<ItemObjectDoor>() == null)
                return false;

            options = new List<DoorVisitOption>();

            // Collect households of the selected characters so we never offer to "Visit" their own unit.
            var selectedHouseholds = new HashSet<ulong>();
            for (int i = 0; i < selectedCharacters.Count; i++)
            {
                var ch = selectedCharacters[i];
                if (ch == null)
                    continue;
                ulong hhGuid = GetCharacterHouseholdGuid(ch);
                if (hhGuid != 0)
                    selectedHouseholds.Add(hhGuid);
            }

            bool isCondoDoor = false;
            var candidateUnits = new List<PropertyUnit>();

            bool aIsRes = unitA != null && unitA.Category == UnitCategory.Residential && unitA.GetEffectiveControllerHouseholdGuid() != 0;
            bool bIsRes = unitB != null && unitB.Category == UnitCategory.Residential && unitB.GetEffectiveControllerHouseholdGuid() != 0;

            if (aIsRes || bIsRes)
            {
                // Individual apartment door (facing outside, common hallway, or another unit).
                if (aIsRes && unitA != null)
                    candidateUnits.Add(unitA);
                if (bIsRes && unitB != null && unitB != unitA)
                    candidateUnits.Add(unitB);
            }
            else
            {
                // Condo / building entrance door: one side is Common (ResidentsOnly) and the other is outside or Common (Public).
                bool aIsResOnlyCommon = unitA != null && unitA.Category == UnitCategory.Common && unitA.CommonAccess == CommonAccessScope.ResidentsOnly;
                bool bIsResOnlyCommon = unitB != null && unitB.Category == UnitCategory.Common && unitB.CommonAccess == CommonAccessScope.ResidentsOnly;
                bool aIsOuter = unitA == null || (unitA.Category == UnitCategory.Common && unitA.CommonAccess == CommonAccessScope.Public);
                bool bIsOuter = unitB == null || (unitB.Category == UnitCategory.Common && unitB.CommonAccess == CommonAccessScope.Public);

                if ((aIsResOnlyCommon && bIsOuter) || (bIsResOnlyCommon && aIsOuter))
                {
                    isCondoDoor = true;
                    for (int i = 0; i < lotData.Units.Count; i++)
                    {
                        var u = lotData.Units[i];
                        if (u.Category == UnitCategory.Residential && u.GetEffectiveControllerHouseholdGuid() != 0)
                            candidateUnits.Add(u);
                    }
                }
            }

            if (candidateUnits.Count == 0)
                return false;

            for (int i = 0; i < candidateUnits.Count; i++)
            {
                var unit = candidateUnits[i];
                ulong hostHh = unit.GetEffectiveControllerHouseholdGuid();
                if (hostHh == 0)
                    continue;

                // Skip units controlled by all selected characters' households.
                bool allOwnThisUnit = true;
                for (int c = 0; c < selectedCharacters.Count; c++)
                {
                    var ch = selectedCharacters[c];
                    if (ch != null && GetCharacterHouseholdGuid(ch) != hostHh)
                    {
                        allOwnThisUnit = false;
                        break;
                    }
                }

                if (allOwnThisUnit)
                    continue;

                bool anyHasPass = false;
                for (int c = 0; c < selectedCharacters.Count; c++)
                {
                    var ch = selectedCharacters[c];
                    if (ch != null && HasExplicitGuestPass(canonicalLot, unit.UnitId, ch.GUID))
                    {
                        anyHasPass = true;
                        break;
                    }
                }

                string hostName = Plugin.Ownership.GetHouseholdDisplayName(hostHh);
                bool isHostHome = anyHasPass || IsAnyHouseholdMemberOnLot(canonicalLot, hostHh);

                options.Add(new DoorVisitOption
                {
                    LotGuid = canonicalLot,
                    UnitId = unit.UnitId,
                    UnitDisplayName = unit.DisplayName,
                    HostHouseholdGuid = hostHh,
                    HostHouseholdName = hostName,
                    ActionKind = anyHasPass ? DoorVisitActionKind.EndVisit : DoorVisitActionKind.Visit,
                    IsHostHome = isHostHome,
                    IsCondoEntrance = isCondoDoor
                });
            }

            return options.Count > 0;
        }

        /// <summary>
        /// Executes a Visit or End Visit option chosen from a door's interaction menu.
        /// </summary>
        public void ExecuteDoorVisitOption(
            DoorVisitOption option,
            IReadOnlyList<AssetCharacter> selectedCharacters,
            int playerIndex)
        {
            if (option == null || selectedCharacters == null || selectedCharacters.Count == 0)
                return;

            if (option.ActionKind == DoorVisitActionKind.EndVisit)
            {
                for (int i = 0; i < selectedCharacters.Count; i++)
                {
                    var ch = selectedCharacters[i];
                    if (ch != null)
                        RevokeGuestPass(option.LotGuid, option.UnitId, ch.GUID);
                }

                Plugin.Log.LogInfo($"[AccessControl] Ended visit for {selectedCharacters.Count} character(s) at '{option.UnitDisplayName}' ({option.HostHouseholdName}).");
                UnitEditorWindow.Instance?.ShowNotificationToast(Loc.T("visit.ended", option.HostHouseholdName));
                return;
            }

            // Re-verify that someone from the host household is still on the lot.
            if (!IsAnyHouseholdMemberOnLot(option.LotGuid, option.HostHouseholdGuid))
            {
                UnitEditorWindow.Instance?.ShowAccessToast(Loc.T("visit.nobody_home_toast", option.HostHouseholdName));
                return;
            }

            for (int i = 0; i < selectedCharacters.Count; i++)
            {
                var ch = selectedCharacters[i];
                if (ch == null)
                    continue;
                if (GetCharacterHouseholdGuid(ch) == option.HostHouseholdGuid)
                    continue;

                GrantGuestPass(option.LotGuid, option.UnitId, ch.GUID);
            }

            Plugin.Log.LogInfo($"[AccessControl] Granted guest pass for {selectedCharacters.Count} character(s) to visit '{option.UnitDisplayName}' ({option.HostHouseholdName}) on lot {option.LotGuid}.");
            UnitEditorWindow.Instance?.ShowNotificationToast(Loc.T("visit.started", option.HostHouseholdName, option.UnitDisplayName));

            // Ensure host residents currently home on this lot have their 3D visuals loaded and visible
            // (Paralives normally unloads NPC visuals inside unowned lots unless they step outside).
            EnsureHostVisualsLoadedForVisit(option.LotGuid, option.HostHouseholdGuid);

            // Walk the visiting character(s) inside the visited apartment's entry room if possible.
            TryWalkSelectedCharactersToVisitedUnit(option, playerIndex);
        }

        /// <summary>
        /// Returns true if any member of the active player household currently holds an active guest pass
        /// for a unit controlled by the given character's household (used to prevent Paralives from unloading
        /// a host NPC's 3D visual while the player is visiting their apartment).
        /// </summary>
        public bool IsCharacterProtectedHostOfActiveVisit(AssetCharacter? character)
        {
            if (character?.Data == null || _explicitGuests.Count == 0)
                return false;

            ulong charHh = GetCharacterHouseholdGuid(character);
            if (charHh == 0)
                return false;

            ulong playerHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            if (playerHh == 0 || charHh == playerHh)
                return false;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null)
                return false;

            foreach (var st in _explicitGuests.Values)
            {
                if (!lots.TryGetValue(st.LotGuid, out var lotData) || lotData == null)
                    continue;

                var unit = lotData.Units.Find(u => u.UnitId == st.UnitId);
                if (unit != null && unit.GetEffectiveControllerHouseholdGuid() == charHh)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Called right after Paralives' UpdateCharacterVisualLoaded.Update() so host residents of an
        /// actively visited apartment do not get their DoNotLoadVisual flag flipped back to true by
        /// vanilla unowned-lot NPC hiding logic. Zero-cost when no visit is active.
        /// </summary>
        public void MaintainActiveVisitHostVisuals()
        {
            if (_explicitGuests.Count == 0)
                return;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null)
                return;

            foreach (var st in _explicitGuests.Values)
            {
                if (!lots.TryGetValue(st.LotGuid, out var lotData) || lotData == null)
                    continue;

                var unit = lotData.Units.Find(u => u.UnitId == st.UnitId);
                if (unit == null)
                    continue;

                ulong hostHh = unit.GetEffectiveControllerHouseholdGuid();
                if (hostHh != 0)
                    EnsureHostVisualsLoadedForVisit(st.LotGuid, hostHh);
            }
        }

        private void EnsureHostVisualsLoadedForVisit(ulong canonicalLotGuid, ulong hostHouseholdGuid)
        {
            var hh = HouseholdManager.Instance?.GetHouseholdByGUID(hostHouseholdGuid);
            var charMgr = CharacterManager.Instance;
            var members = hh?.Data?.Characters;
            if (members == null || charMgr == null)
                return;

            for (int i = 0; i < members.Count; i++)
            {
                var member = charMgr.GetCharacterByGUID(members[i]);
                if (member?.Data == null || member.Data.IsDeadOrTakenAway || member.Data.IsAtDaycare || member.Data.CurrentRabbitHole != 0)
                    continue;

                if (!IsCharacterOnLot(member, canonicalLotGuid))
                    continue;

                try
                {
                    if (member.DoNotLoadVisual)
                        member.DoNotLoadVisual = false;
                    if (member.IsInImpostorLot)
                        member.IsInImpostorLot = false;

                    var vis = charMgr.GetLoadedCharacterVisual(member.GUID);
                    if (vis == null)
                    {
                        vis = charMgr.LoadCharacterVisual(member.GUID);
                    }

                    if (vis != null && !vis.IsVisible && !RoomVisibilityService.IsCharacterHidden(member.GUID))
                    {
                        vis.SetVisibility(true);
                        vis.IsVisibilityDirty = true;
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogVerbose("AccessControlService", ex);
                }
            }
        }

        private static void TryWalkSelectedCharactersToVisitedUnit(DoorVisitOption option, int playerIndex)
        {
            try
            {
                if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(option.LotGuid, out var lotData) || lotData == null)
                    return;

                var unit = lotData.Units.Find(u => u.UnitId == option.UnitId);
                if (unit == null)
                    return;

                if (!TryGetUnitInteriorPoint(option.LotGuid, unit, out Vector3 entryPos))
                    return;

                var interactionSettings = global::Settings.Get<Setting.Interactions>();
                if (interactionSettings == null || interactionSettings.FloorInteractions == 0)
                    return;

                var floorGroup = interactionSettings.GetInteractionGroupByGUID(interactionSettings.FloorInteractions);
                if (floorGroup?.ChildrenInteractionAndGroups == null)
                    return;

                ulong walkInteractionGuid = 0;
                for (int i = 0; i < floorGroup.ChildrenInteractionAndGroups.Length; i++)
                {
                    var child = floorGroup.ChildrenInteractionAndGroups[i];
                    if (child == null || child.Interaction == 0)
                        continue;

                    var unitDef = interactionSettings.GetInteractionByGUID(child.Interaction);
                    if (unitDef != null &&
                        !string.IsNullOrEmpty(unitDef.DisplayName) &&
                        (unitDef.DisplayName.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         unitDef.DisplayName.IndexOf("Go", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        walkInteractionGuid = child.Interaction;
                        break;
                    }

                    if (walkInteractionGuid == 0)
                        walkInteractionGuid = child.Interaction;
                }

                if (walkInteractionGuid == 0 || InteractionManager.Instance == null)
                    return;

                ulong liveLotGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(option.LotGuid);
                if (liveLotGuid == 0)
                    liveLotGuid = option.LotGuid;

                var target = new InteractionTarget
                {
                    WorldPosition = entryPos
                };

                InteractionManager.Instance.AddToInteractionQueueOfSelectedCharactersFromPlayerInput(
                    playerIndex,
                    walkInteractionGuid,
                    target,
                    liveLotGuid,
                    0);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[AccessControl] Auto-walk on visit skipped: {ex.Message}");
            }
        }

        /// <summary>
        /// Resolves the actual residential home position for a character when "Go Home" is triggered:
        /// Respects the household's primary OwnedLots order (so a vanilla primary home in OwnedLots[0] is respected),
        /// skips units rented out to other tenants, and guarantees a walkable NavMesh point inside the character's
        /// actual Residential unit (whether owner-occupied or rented as tenant).
        /// </summary>
        public bool TryResolveCharacterHomePosition(
            AssetCharacter? character,
            ulong hintLotGuid,
            out ulong homeLotGuid,
            out Vector3 homeWorldPos)
        {
            homeLotGuid = 0;
            homeWorldPos = Vector3.zero;

            if (character == null)
                return false;

            ulong householdGuid = GetCharacterHouseholdGuid(character);
            if (householdGuid == 0)
                return false;

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            var hh = HouseholdManager.Instance?.GetHouseholdByGUID(householdGuid);
            var ownedLots = hh?.Data?.OwnedLots;

            // 0. Explicit Primary Home chosen by the player (persisted in SaveMultiPropertyState.PrimaryHomes).
            var primaryHomes = Plugin.SaveService?.CurrentState?.PrimaryHomes;
            if (primaryHomes != null &&
                primaryHomes.TryGetValue(householdGuid, out var pref) &&
                pref != null &&
                Plugin.Ownership.IsPrimaryHomeRefStillValid(householdGuid, pref))
            {
                ulong prefCanonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(pref.LotGuid);
                if (!string.IsNullOrEmpty(pref.UnitId) &&
                    lots != null &&
                    lots.TryGetValue(prefCanonical, out var prefLotData) &&
                    prefLotData != null &&
                    prefLotData.IsMultiPropertyEnabled)
                {
                    var prefUnit = prefLotData.Units.Find(u => u.UnitId == pref.UnitId);
                    if (prefUnit != null && TryGetUnitInteriorPoint(prefCanonical, prefUnit, out homeWorldPos))
                    {
                        homeLotGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(prefCanonical);
                        if (homeLotGuid == 0)
                            homeLotGuid = prefCanonical;
                        return true;
                    }
                }
                else if (string.IsNullOrEmpty(pref.UnitId))
                {
                    Vector3 lotPos = ResolveVanillaLotCenter(prefCanonical);
                    if (lotPos != Vector3.zero)
                    {
                        homeLotGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(prefCanonical);
                        if (homeLotGuid == 0)
                            homeLotGuid = prefCanonical;
                        homeWorldPos = lotPos;
                        return true;
                    }
                }
            }

            // 1. Follow Household.Data.OwnedLots in order (OwnedLots[0] is Paralives' primary home lot).
            if (ownedLots != null && ownedLots.Count > 0)
            {
                for (int i = 0; i < ownedLots.Count; i++)
                {
                    ulong ownedGuid = ownedLots[i];
                    if (ownedGuid == 0)
                        continue;

                    ulong canonicalOwned = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(ownedGuid);
                    LotMultiPropertyData? ld = null;
                    bool isMulti = lots != null &&
                                   lots.TryGetValue(canonicalOwned, out ld) &&
                                   ld != null &&
                                   ld.IsMultiPropertyEnabled;

                    if (isMulti && ld != null)
                    {
                        if (TryPickUnitHomePosition(canonicalOwned, ld, householdGuid, UnitCategory.Residential, out homeWorldPos))
                        {
                            homeLotGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalOwned);
                            if (homeLotGuid == 0)
                                homeLotGuid = ownedGuid;
                            return true;
                        }
                    }
                    else
                    {
                        Vector3 lotPos = ResolveVanillaLotCenter(ownedGuid);
                        if (lotPos != Vector3.zero)
                        {
                            homeLotGuid = ownedGuid;
                            homeWorldPos = lotPos;
                            return true;
                        }
                    }
                }
            }

            // 2. Fallback: scan all multi-property lots for any Residential unit controlled by this household
            //    (covers tenants whose OwnedLots hasn't been refreshed yet).
            if (lots != null && lots.Count > 0)
            {
                ulong canonicalHint = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(hintLotGuid);
                if (canonicalHint != 0 &&
                    lots.TryGetValue(canonicalHint, out var hintLotData) &&
                    hintLotData != null &&
                    hintLotData.IsMultiPropertyEnabled &&
                    TryPickUnitHomePosition(canonicalHint, hintLotData, householdGuid, UnitCategory.Residential, out homeWorldPos))
                {
                    homeLotGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalHint);
                    if (homeLotGuid == 0)
                        homeLotGuid = canonicalHint;
                    return true;
                }

                foreach (var kvp in lots)
                {
                    var lotData = kvp.Value;
                    if (lotData == null || !lotData.IsMultiPropertyEnabled)
                        continue;

                    if (TryPickUnitHomePosition(kvp.Key, lotData, householdGuid, UnitCategory.Residential, out homeWorldPos))
                    {
                        homeLotGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(kvp.Key);
                        if (homeLotGuid == 0)
                            homeLotGuid = kvp.Key;
                        return true;
                    }
                }

                // 3. Last resort: Commercial unit controlled by this household.
                foreach (var kvp in lots)
                {
                    var lotData = kvp.Value;
                    if (lotData == null || !lotData.IsMultiPropertyEnabled)
                        continue;

                    if (TryPickUnitHomePosition(kvp.Key, lotData, householdGuid, UnitCategory.Commercial, out homeWorldPos))
                    {
                        homeLotGuid = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(kvp.Key);
                        if (homeLotGuid == 0)
                            homeLotGuid = kvp.Key;
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Returns true if the character is currently standing inside a Residential unit controlled by their household
        /// on the given multi-property lot (used so IsInOwnedLotEvaluator does not treat being in the street, hallway,
        /// downstairs shop, or a rented-out unit as "already home").
        /// </summary>
        public bool IsCharacterInsideOwnResidentialUnitOnLot(AssetCharacter? character, ulong lotGuid)
        {
            if (character?.Data == null || lotGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(canonical, out var lotData) ||
                lotData == null ||
                !lotData.IsMultiPropertyEnabled)
            {
                return true; // Vanilla lot: defer to vanilla evaluator result.
            }

            ulong hhGuid = GetCharacterHouseholdGuid(character);
            if (hhGuid == 0)
                return false;

            if (!Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(character.Data.Position, out _, out var zone, canonical) ||
                zone == null)
            {
                return false;
            }

            var unit = lotData.FindUnitByZoneId(zone.InstanceID);
            if (unit == null ||
                unit.Category != UnitCategory.Residential ||
                unit.GetEffectiveControllerHouseholdGuid() != hhGuid)
            {
                return false;
            }

            // If this household has a designated Primary Home on this lot (or another lot),
            // only standing inside their Primary Home counts as "already home" — not a secondary
            // vacant/investment apartment on the same building.
            bool hasPrimaryOnThisLot = lotData.Units.Exists(u =>
                u.Category == UnitCategory.Residential &&
                u.GetEffectiveControllerHouseholdGuid() == hhGuid &&
                Plugin.Ownership.IsPrimaryHome(hhGuid, canonical, u.UnitId));

            if (hasPrimaryOnThisLot)
                return Plugin.Ownership.IsPrimaryHome(hhGuid, canonical, unit.UnitId);

            return true;
        }

        private static bool TryPickUnitHomePosition(
            ulong lotGuid,
            LotMultiPropertyData lotData,
            ulong householdGuid,
            UnitCategory category,
            out Vector3 worldPos)
        {
            worldPos = Vector3.zero;
            for (int i = 0; i < lotData.Units.Count; i++)
            {
                var unit = lotData.Units[i];
                if (unit.Category != category)
                    continue;

                if (unit.GetEffectiveControllerHouseholdGuid() != householdGuid)
                    continue;

                if (TryGetUnitInteriorPoint(lotGuid, unit, out worldPos))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Resolves a guaranteed walkable, same-floor NavMesh point inside the character's Residential unit
        /// on the specified multi-property lot (preferring their PrimaryHome unit if on this lot).
        /// Never returns a Commercial venue or a unit rented out to another household.
        /// </summary>
        public bool TryGetGuestInvitedUnitPointOnLot(
            AssetCharacter? character,
            ulong lotGuid,
            out Vector3 worldPos)
        {
            worldPos = Vector3.zero;
            if (character == null || lotGuid == 0 || _explicitGuests.Count == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || !lots.TryGetValue(canonical, out var lotData) || lotData == null || !lotData.IsMultiPropertyEnabled)
                return false;

            GuestPassState? bestPass = null;
            PropertyUnit? bestUnit = null;
            foreach (var kvp in _explicitGuests)
            {
                var pass = kvp.Value;
                if (pass == null || pass.LotGuid != canonical || pass.CharacterGuid != character.GUID)
                    continue;

                var unit = lotData.Units.Find(u => u.UnitId == pass.UnitId);
                if (unit == null)
                    continue;

                bool preferThis =
                    bestPass == null ||
                    (bestUnit != null && bestUnit.Category != UnitCategory.Residential && unit.Category == UnitCategory.Residential) ||
                    (bestUnit != null && bestUnit.Category == unit.Category && pass.GrantedAtGameMinutes > bestPass.GrantedAtGameMinutes);

                if (preferThis)
                {
                    bestPass = pass;
                    bestUnit = unit;
                }
            }

            return bestUnit != null && TryGetUnitInteriorPoint(canonical, bestUnit, out worldPos);
        }

        public bool TryGetCharacterResidentialHomePointOnLot(
            AssetCharacter? character,
            ulong lotGuid,
            out Vector3 worldPos)
        {
            worldPos = Vector3.zero;
            if (character == null || lotGuid == 0)
                return false;

            ulong householdGuid = GetCharacterHouseholdGuid(character);
            if (householdGuid == 0)
                return false;

            ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || !lots.TryGetValue(canonical, out var lotData) || lotData == null || !lotData.IsMultiPropertyEnabled)
                return false;

            // 1. Prefer the designated PrimaryHome unit if it resides on this lot.
            var primaryHomes = Plugin.SaveService?.CurrentState?.PrimaryHomes;
            if (primaryHomes != null &&
                primaryHomes.TryGetValue(householdGuid, out var pref) &&
                pref != null &&
                !string.IsNullOrEmpty(pref.UnitId) &&
                Plugin.ZoneRegistry.ResolveCanonicalLotGuid(pref.LotGuid) == canonical)
            {
                var prefUnit = lotData.Units.Find(u =>
                    u.UnitId == pref.UnitId &&
                    u.Category == UnitCategory.Residential &&
                    u.GetEffectiveControllerHouseholdGuid() == householdGuid);
                if (prefUnit != null && TryGetUnitInteriorPoint(canonical, prefUnit, out worldPos))
                    return true;
            }

            // 2. Otherwise pick any Residential unit on this lot controlled by the character's household.
            return TryPickUnitHomePosition(canonical, lotData, householdGuid, UnitCategory.Residential, out worldPos);
        }

        internal static bool TryGetUnitInteriorPoint(ulong lotGuid, PropertyUnit unit, out Vector3 worldPos)
        {
            worldPos = Vector3.zero;

            var zones = Plugin.ZoneRegistry.GetLotWallZones(lotGuid);
            if (zones.Count > 0 && unit.ZoneInstanceIds.Count > 0)
            {
                // Order rooms in this unit largest-first and find a guaranteed walkable NavMesh point
                // strictly on the SAME floor elevation (|hit.y - floorY| <= 0.65m so it NEVER snaps to a shop below).
                var unitZones = new List<ZoneWallObject>();
                for (int i = 0; i < zones.Count; i++)
                {
                    var z = zones[i];
                    if (z != null && unit.ZoneInstanceIds.Contains(z.InstanceID))
                        unitZones.Add(z);
                }

                unitZones.Sort((a, b) => b.SurfaceArea.CompareTo(a.SurfaceArea));

                // 1. Prefer the entry room directly behind the unit's front door (a wall with a door
                //    facing a Common area or the outside), landing just inside that entry room rather than
                //    in an adjacent bathroom or bedroom.
                if (TryGetUnitEntryRoomPoint(lotGuid, unit, unitZones, out worldPos))
                    return true;

                Vector3? fallbackCenter = null;

                foreach (var zone in unitZones)
                {
                    float floorY = ZoneRegistryService.GetZoneFloorWorldY(zone);
                    Vector3 center = new(zone.AveragePosition.x, floorY, zone.AveragePosition.z);

                    if (TrySampleSameFloorNavMesh(lotGuid, unit, zone, center, floorY, 1.5f, out worldPos))
                        return true;

                    // Try inset points around the room perimeter in case the room is L-shaped or has furniture at its centroid.
                    if (zone.Segments != null)
                    {
                        for (int s = 0; s < zone.Segments.Count; s++)
                        {
                            var node = zone.Segments[s]?.FirstNode;
                            if (node == null)
                                continue;

                            Vector3 nodePos = new(node.Position.x, floorY, node.Position.z);
                            for (float t = 0.25f; t <= 0.75f; t += 0.25f)
                            {
                                Vector3 candidate = Vector3.Lerp(nodePos, center, t);
                                if (TrySampleSameFloorNavMesh(lotGuid, unit, zone, candidate, floorY, 1.0f, out worldPos))
                                    return true;
                            }
                        }
                    }

                    // Remember the first room center as a last-resort fallback ONLY after trying all rooms for NavMesh.
                    fallbackCenter ??= center;
                }

                if (fallbackCenter.HasValue)
                {
                    worldPos = fallbackCenter.Value;
                    return true;
                }
            }

            if (unit.FallbackAnchors != null && unit.FallbackAnchors.Count > 0)
            {
                var a = unit.FallbackAnchors[0];
                Vector3 anchorPos = new(a.X, a.Y, a.Z);
                if (UnityEngine.AI.NavMesh.SamplePosition(anchorPos, out var hit, 1.5f, UnityEngine.AI.NavMesh.AllAreas) &&
                    Mathf.Abs(hit.position.y - a.Y) <= 0.65f)
                {
                    worldPos = hit.position;
                    return true;
                }

                worldPos = anchorPos;
                return true;
            }

            return false;
        }

        private static bool TryGetUnitEntryRoomPoint(
            ulong lotGuid,
            PropertyUnit unit,
            List<ZoneWallObject> unitZones,
            out Vector3 worldPos)
        {
            worldPos = Vector3.zero;
            if (unitZones.Count == 0)
                return false;

            Plugin.SaveService.CurrentState.Lots.TryGetValue(lotGuid, out var lotData);

            for (int i = 0; i < unitZones.Count; i++)
            {
                var zone = unitZones[i];
                if (zone?.Segments == null)
                    continue;

                for (int s = 0; s < zone.Segments.Count; s++)
                {
                    if (zone.Segments[s]?.Segment is not SegmentWallObject wall || wall.WallSections == null)
                        continue;

                    if (!Plugin.ZoneRegistry.TryGetWallSides(lotGuid, wall.InstanceID, out var sides) || sides == null)
                        continue;

                    int? otherZoneId = sides.ZoneOnSideA == zone.InstanceID
                        ? sides.ZoneOnSideB
                        : (sides.ZoneOnSideB == zone.InstanceID ? sides.ZoneOnSideA : null);

                    // Entry wall must face either the exterior (null) or a Common area (hallway/stairs/lobby).
                    bool facesCommonOrOutside = !otherZoneId.HasValue;
                    if (otherZoneId.HasValue && lotData != null)
                    {
                        var otherUnit = lotData.FindUnitByZoneId(otherZoneId.Value);
                        facesCommonOrOutside = otherUnit == null || otherUnit.Category == UnitCategory.Common;
                    }

                    if (!facesCommonOrOutside)
                        continue;

                    // Check whether this boundary wall hosts an entry door.
                    Vector3? doorWorldPos = null;
                    for (int ws = 0; ws < wall.WallSections.Count; ws++)
                    {
                        var items = wall.WallSections[ws]?.ItemsOnThis;
                        if (items == null)
                            continue;

                        for (int k = 0; k < items.Count; k++)
                        {
                            var item = items[k];
                            if (item != null && item.GetComponentInChildren<ItemObjectDoor>() != null)
                            {
                                doorWorldPos = item.transform.position;
                                break;
                            }
                        }

                        if (doorWorldPos.HasValue)
                            break;
                    }

                    if (!doorWorldPos.HasValue)
                        continue;

                    // Found the entry room and its entry door! Sample a walkable NavMesh point strictly
                    // inside this entry room, starting ~1-2m past the door into the room.
                    float floorY = ZoneRegistryService.GetZoneFloorWorldY(zone);
                    Vector3 doorAtFloor = new(doorWorldPos.Value.x, floorY, doorWorldPos.Value.z);
                    Vector3 roomCenter = new(zone.AveragePosition.x, floorY, zone.AveragePosition.z);

                    // First try stepping perpendicular to the door wall into the entry room (handles L-shaped rooms cleanly).
                    if (wall.NodeA != null && wall.NodeB != null)
                    {
                        Vector3 wallDir = wall.NodeB.Position - wall.NodeA.Position;
                        wallDir.y = 0f;
                        if (wallDir.sqrMagnitude > 0.001f)
                        {
                            wallDir.Normalize();
                            Vector3 perpA = new(-wallDir.z, 0f, wallDir.x);
                            Vector3 perpB = -perpA;

                            foreach (float dist in new[] { 1.1f, 1.7f, 0.75f })
                            {
                                Vector3 pA = doorAtFloor + perpA * dist;
                                if (ZoneRegistryService.IsPointInsideZoneXZ(zone, pA.x, pA.z) &&
                                    TrySampleSameFloorNavMesh(lotGuid, unit, zone, pA, floorY, 0.7f, out worldPos))
                                {
                                    return true;
                                }

                                Vector3 pB = doorAtFloor + perpB * dist;
                                if (ZoneRegistryService.IsPointInsideZoneXZ(zone, pB.x, pB.z) &&
                                    TrySampleSameFloorNavMesh(lotGuid, unit, zone, pB, floorY, 0.7f, out worldPos))
                                {
                                    return true;
                                }
                            }
                        }
                    }

                    // Next try interpolating from the entry door toward the room centroid.
                    foreach (float t in new[] { 0.30f, 0.50f, 0.75f, 1.0f })
                    {
                        Vector3 probe = Vector3.Lerp(doorAtFloor, roomCenter, t);
                        if (TrySampleSameFloorNavMesh(lotGuid, unit, zone, probe, floorY, 0.9f, out worldPos))
                            return true;
                    }
                }
            }

            return false;
        }

        private static bool TrySampleSameFloorNavMesh(
            ulong lotGuid,
            PropertyUnit unit,
            ZoneWallObject zone,
            Vector3 probe,
            float floorY,
            float maxRadius,
            out Vector3 validPos)
        {
            validPos = Vector3.zero;
            if (!UnityEngine.AI.NavMesh.SamplePosition(probe, out var hit, maxRadius, UnityEngine.AI.NavMesh.AllAreas))
                return false;

            if (Mathf.Abs(hit.position.y - floorY) > 0.65f)
                return false;

            if (!ZoneRegistryService.IsPointInsideZoneXZ(zone, hit.position.x, hit.position.z))
                return false;

            // Ensure the snapped NavMesh point actually resolves back to this same unit
            // (prevents crawlspace/foundation rooms from snapping vertically into an apartment above/below).
            if (Plugin.ZoneRegistry.TryFindZoneAtWorldPosition(hit.position, out _, out var resolvedZone, lotGuid) &&
                resolvedZone != null &&
                !unit.ZoneInstanceIds.Contains(resolvedZone.InstanceID))
            {
                return false;
            }

            validPos = hit.position;
            return true;
        }

        private static Vector3 ResolveVanillaLotCenter(ulong lotGuid)
        {
            if (ZoneManager.Instance != null)
            {
                var perim = ZoneManager.Instance.GetLotPerimeterZoneObjectByGUID(lotGuid);
                if (perim != null && perim.AveragePosition != Vector3.zero)
                    return perim.AveragePosition;
            }

            if (LotManager.Instance != null)
            {
                Vector3 pos = LotManager.Instance.GetLotPosition(lotGuid);
                if (pos != Vector3.zero)
                    return pos;
            }

            return Vector3.zero;
        }
    }
}
