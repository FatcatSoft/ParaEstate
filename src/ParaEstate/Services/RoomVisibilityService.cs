using System;
using System.Collections.Generic;
using ParaEstate.Core;
using ParaEstate.Models;
using UnityEngine;
using UnityEngine.Rendering;

namespace ParaEstate.Services
{
    /// <summary>
    /// Obscures inaccessible closed indoor rooms on multi-property lots (excluding open balconies,
    /// fenced terraces, and uncovered courtyards) with smooth fade transitions.
    /// Zero-raycast architecture: walks only platforms/wall-sections of darkened zones directly.
    /// </summary>
    public class RoomVisibilityService : MonoBehaviour
    {
        public static RoomVisibilityService? Instance { get; private set; }

        private const float EvaluationIntervalSeconds = 1.5f;
        private const float SteadyEnforceIntervalSeconds = 0.25f;
        private const float FadeSpeed = 3.2f; // ~0.31s full transition

        private static readonly int PropBaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int PropColor = Shader.PropertyToID("_Color");
        private static readonly int PropColor0 = Shader.PropertyToID("_Color0");
        private static readonly int PropColor1 = Shader.PropertyToID("_Color1");
        private static readonly int PropColor2 = Shader.PropertyToID("_Color2");
        private static readonly int PropColor3 = Shader.PropertyToID("_Color3");
        private static readonly int PropColor4 = Shader.PropertyToID("_Color4");
        private static readonly int PropEmissionColor = Shader.PropertyToID("_EmissionColor");
        private static readonly int PropEmissive1 = Shader.PropertyToID("_Emissive1");
        private static readonly int PropEmissive2 = Shader.PropertyToID("_Emissive2");
        private static readonly int PropEmissive3 = Shader.PropertyToID("_Emissive3");
        private static readonly int PropEmissive4 = Shader.PropertyToID("_Emissive4");
        private static readonly int PropSmoothness = Shader.PropertyToID("_Smoothness");
        private static readonly int PropMetallic = Shader.PropertyToID("_Metallic");
        private static readonly int PropGlassObjectColor = Shader.PropertyToID("_GlassObjectColor");
        private static readonly int PropGlassPaneColor1 = Shader.PropertyToID("_GlassPaneColor1");
        private static readonly int PropGlassPaneColor2 = Shader.PropertyToID("_GlassPaneColor2");
        private static readonly int PropGlassSpecularColor = Shader.PropertyToID("_GlassSpecularColor");

        private static readonly int[] ColorPropIds =
        {
            PropBaseColor, PropColor, PropColor0, PropColor1, PropColor2, PropColor3, PropColor4,
            PropGlassObjectColor, PropGlassPaneColor1, PropGlassPaneColor2, PropGlassSpecularColor
        };

        private static readonly int[] EmissiveFloatPropIds =
        {
            PropEmissive1, PropEmissive2, PropEmissive3, PropEmissive4
        };

        private sealed class DarkenedZoneState
        {
            public ulong CanonicalLotGuid;
            public ulong LiveLotGuid;
            public ZoneWallObject Zone = null!;
            public float FloorY;
            public float RoomHeight;
            public float CurrentDarkness;
            public float TargetDarkness;
            public int LastSeenEvalId;
            public GameObject? OverlayGo;
            public MeshFilter? OverlayFilter;
            public MeshRenderer? OverlayRenderer;
            public Mesh? CachedSourceMesh;
            public Vector3 LastOverlayPos;
            public Quaternion LastOverlayRot;
            public Vector3 LastOverlayScale;
            public bool OverlayTransformInitialized;
            public float LastOverlayAlpha = -1f;
        }

        private sealed class MaterialOriginalProps
        {
            public Dictionary<int, Color> Colors = new(4);
            public bool HasEmissionColor;
            public Color EmissionColor;
            public Dictionary<int, float> Floats = new(4);
        }

        private sealed class CachedItemVisuals
        {
            public ItemObjectRoot Item = null!;
            public Renderer[] Renderers = Array.Empty<Renderer>();
            public bool[] IsMirrorGlass = Array.Empty<bool>();
            public Light[] Lights = Array.Empty<Light>();
            public bool IsDoor;
            public bool IsDoorResolved;
        }

        private sealed class DarkenedRendererState
        {
            public Renderer Renderer = null!;
            public int ZoneInstanceId;
            public ItemObjectRoot? OwnerItem;
            public bool IsItemRenderer;
            public bool IsWallSurface;
            public bool IsMirrorGlass;
            public bool HadPropertyBlock;
            public Material[]? OriginalSharedMaterials;
            public bool SwappedToBlackoutMaterial;
            public Dictionary<int, Color> OriginalColors = null!;
            public bool HasEmissionColor;
            public Color OriginalEmissionColor;
            public Dictionary<int, float> OriginalFloats = null!;
            public float LastAppliedDarkness = -1f;
            public RoomDarkeningMode LastAppliedMode = RoomDarkeningMode.Off;
            public bool CulledByUs;
            public int LastSeenEvalId;
        }

        private readonly Dictionary<int, DarkenedZoneState> _zones = new();
        private readonly HashSet<ulong> _darkenedLots = new();
        private readonly HashSet<ulong> _darkenedLiveLots = new();
        private readonly Dictionary<int, DarkenedRendererState> _renderers = new();
        private readonly Dictionary<int, MaterialOriginalProps> _sharedMaterialPropsCache = new();
        private readonly Dictionary<int, CachedItemVisuals> _itemVisualCache = new();
        private readonly Dictionary<ulong, int> _lastLotLayers = new();
        private readonly Dictionary<int, Light> _suppressedLights = new();
        private readonly Dictionary<int, MeshRenderer> _suppressedSunbeams = new();
        private readonly Dictionary<ulong, CharacterVisual> _hiddenCharacters = new();
        private static readonly HashSet<ulong> HiddenCharacterGuids = new();
        private readonly Dictionary<int, (ItemObjectRoot Item, bool OriginalAlwaysVisible)> _trackedEntryDoors = new();
        private static readonly HashSet<int> AlwaysVisibleEntryDoorIds = new();

        public static bool IsTrackedEntryDoor(int itemInstanceId) =>
            AlwaysVisibleEntryDoorIds.Contains(itemInstanceId);

        public static bool IsCharacterHidden(ulong charGuid) =>
            charGuid != 0 && HiddenCharacterGuids.Contains(charGuid);

        // Reusable scratch buffers to avoid GC allocations.
        private readonly MaterialPropertyBlock _scratchMpb = new();
        private readonly List<int> _staleIntKeys = new();
        private readonly List<ulong> _staleUlongKeys = new();
        private readonly HashSet<int> _visitedItemIds = new();
        private readonly HashSet<int> _visitedWallIds = new();
        private readonly HashSet<int> _activeDoorIds = new();
        private readonly HashSet<int> _activeLightIds = new();
        private readonly HashSet<int> _activeSunbeamIds = new();
        private readonly HashSet<ulong> _activeHiddenCharIds = new();
        private readonly List<AssetCharacter> _scratchActiveMembers = new(8);
        private readonly List<Renderer> _scratchRenderers = new();
        private readonly List<ItemObjectLight> _scratchLights = new();

        private GameObject? _capsRootGo;
        private Material? _overlayMaterial;
        private Material? _blackoutWallMaterial;

        private bool _dirty = true;
        private bool _hasActiveFades = true;
        private bool _loggedFirstDiagnostic;
        private float _nextEvalTime;
        private float _nextSteadyEnforceTime;
        private int _evalId;
        private GameStates _lastPlayerState = GameStates.LiveMode;
        private bool _lastEditingTown;
        private ulong _lastActiveHouseholdGuid;
        private RoomDarkeningMode _lastMode = RoomDarkeningMode.Off;

        private void Awake()
        {
            Instance = this;
            if (Plugin.Settings != null)
            {
                Plugin.Settings.RoomDarkening.SettingChanged += OnConfigChanged;
                Plugin.Settings.SilhouetteDarkness.SettingChanged += OnConfigChanged;
            }
        }

        private void OnDestroy()
        {
            if (Plugin.Settings != null)
            {
                Plugin.Settings.RoomDarkening.SettingChanged -= OnConfigChanged;
                Plugin.Settings.SilhouetteDarkness.SettingChanged -= OnConfigChanged;
            }

            ResetAll();
            if (_overlayMaterial != null)
            {
                Destroy(_overlayMaterial);
                _overlayMaterial = null;
            }

            if (_blackoutWallMaterial != null)
            {
                Destroy(_blackoutWallMaterial);
                _blackoutWallMaterial = null;
            }

            if (_capsRootGo != null)
            {
                Destroy(_capsRootGo);
                _capsRootGo = null;
            }

            if (Instance == this)
                Instance = null;
        }

        private void OnConfigChanged(object sender, EventArgs e)
        {
            MarkDirty();
        }

        public void MarkDirty()
        {
            _dirty = true;
            _hasActiveFades = true;
        }

        /// <summary>
        /// Immediately restores all darkened renderers, lights, sunbeams, NPC visuals, and destroys overlay meshes.
        /// </summary>
        public void ResetAll()
        {
            foreach (var kvp in _renderers)
                RestoreRenderer(kvp.Value);
            _renderers.Clear();
            _sharedMaterialPropsCache.Clear();
            _itemVisualCache.Clear();
            _lastLotLayers.Clear();

            foreach (var kvp in _suppressedLights)
            {
                if (kvp.Value != null)
                    kvp.Value.enabled = true;
            }
            _suppressedLights.Clear();

            foreach (var kvp in _suppressedSunbeams)
            {
                if (kvp.Value != null)
                    kvp.Value.enabled = true;
            }
            _suppressedSunbeams.Clear();

            HiddenCharacterGuids.Clear();
            foreach (var kvp in _hiddenCharacters)
            {
                if (kvp.Value != null)
                {
                    kvp.Value.SetVisibility(true);
                    kvp.Value.IsVisibilityDirty = true;
                }
            }
            _hiddenCharacters.Clear();

            RestoreAllTrackedEntryDoors();

            foreach (var kvp in _zones)
            {
                if (kvp.Value.OverlayGo != null)
                    Destroy(kvp.Value.OverlayGo);
            }
            _zones.Clear();
            _darkenedLots.Clear();
            _darkenedLiveLots.Clear();

            _dirty = true;
            _hasActiveFades = true;
            _loggedFirstDiagnostic = false;
        }

        private void LateUpdate()
        {
            if (Plugin.Settings == null || Plugin.PatchHealth.IsSafeModeActive)
                return;

            var mode = Plugin.Settings.RoomDarkening.Value;
            if (mode == RoomDarkeningMode.Off ||
                SavedGameManager.Instance == null ||
                !SavedGameManager.Instance.HasLoadedSavedGame)
            {
                if (_zones.Count > 0 || _renderers.Count > 0 || _suppressedLights.Count > 0 ||
                    _suppressedSunbeams.Count > 0 || _hiddenCharacters.Count > 0)
                {
                    ResetAll();
                }

                _lastMode = mode;
                return;
            }

            var player = BuildPermissionService.ResolvePlayer(0);
            GameStates currentState = player != null ? player.State : GameStates.LiveMode;
            bool isEditingTown = player != null && player.IsEditingTown;
            ulong activeHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;

            if (mode != _lastMode ||
                currentState != _lastPlayerState ||
                isEditingTown != _lastEditingTown ||
                activeHh != _lastActiveHouseholdGuid)
            {
                _lastMode = mode;
                _lastPlayerState = currentState;
                _lastEditingTown = isEditingTown;
                _lastActiveHouseholdGuid = activeHh;
                _dirty = true;
            }

            if (_dirty || Time.unscaledTime >= _nextEvalTime)
            {
                _dirty = false;
                _nextEvalTime = Time.unscaledTime + EvaluationIntervalSeconds;
                EvaluateAllLots(player, currentState, isEditingTown, activeHh, mode);
                _hasActiveFades = true;
            }

            if (_zones.Count > 0 || _renderers.Count > 0 || _hiddenCharacters.Count > 0 ||
                _suppressedLights.Count > 0 || _suppressedSunbeams.Count > 0)
            {
                if (_darkenedLots.Count > 0 || _hiddenCharacters.Count > 0)
                {
                    ReconcileHiddenCharacters(activeHh);
                }

                bool layerChanged = DidAnyDarkenedLotLayerChange(player);
                if (_hasActiveFades || layerChanged || Time.unscaledTime >= _nextSteadyEnforceTime)
                {
                    _nextSteadyEnforceTime = Time.unscaledTime + SteadyEnforceIntervalSeconds;
                    TickAnimationsAndEnforce(player, mode);
                }
            }
        }

        private bool DidAnyDarkenedLotLayerChange(Player? player)
        {
            if (player == null || _darkenedLiveLots.Count == 0)
                return false;

            bool changed = false;
            foreach (ulong liveLot in _darkenedLiveLots)
            {
                int currentLayer = player.GetLotLayer(liveLot);
                if (!_lastLotLayers.TryGetValue(liveLot, out int prevLayer) || prevLayer != currentLayer)
                {
                    _lastLotLayers[liveLot] = currentLayer;
                    changed = true;
                }
            }

            return changed;
        }

        // -------------------------------------------------------------------------
        // Evaluation (fast: only touches loaded multi-property lots and their zones)
        // -------------------------------------------------------------------------

        private void EvaluateAllLots(
            Player? player,
            GameStates playerState,
            bool isEditingTown,
            ulong activeHouseholdGuid,
            RoomDarkeningMode mode)
        {
            _evalId++;
            _darkenedLots.Clear();
            _darkenedLiveLots.Clear();

            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0 ||
                Plugin.BuildPermissions.SandboxBuildAnywhere ||
                isEditingTown ||
                activeHouseholdGuid == 0)
            {
                FadeOutAllTrackedZones();
                ReconcileVisualTargets(mode);
                return;
            }

            bool isBuildMode = IsBuildGameState(playerState);
            List<AssetCharacter>? activeMembers = null;
            if (!isBuildMode)
                activeMembers = CollectActiveHouseholdMembers(activeHouseholdGuid);

            var lotMgr = LotManager.Instance;
            int diagCheckedZones = 0;
            int diagSkippedOpen = 0;
            int diagDarkened = 0;

            foreach (var kvp in lots)
            {
                ulong canonicalLot = kvp.Key;
                var lotData = kvp.Value;
                if (lotData == null || !lotData.IsMultiPropertyEnabled || lotData.Units.Count == 0)
                    continue;

                ulong liveLot = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalLot);
                if (liveLot == 0)
                    liveLot = canonicalLot;

                if (lotMgr != null)
                {
                    var assetLot = lotMgr.GetLotByGUID(liveLot) ?? lotMgr.GetLotByGUID(canonicalLot);
                    if (assetLot == null || assetLot.ReplacedByImpostor)
                        continue;
                }

                var wallZones = Plugin.ZoneRegistry.GetLotWallZones(canonicalLot);
                if (wallZones.Count == 0)
                    continue;

                for (int i = 0; i < wallZones.Count; i++)
                {
                    var zone = wallZones[i];
                    if (zone == null || zone.IsGlobal)
                        continue;

                    var unit = lotData.FindUnitByZoneId(zone.InstanceID);
                    if (unit == null)
                        continue;

                    diagCheckedZones++;

                    if (!IsZoneClosedInterior(canonicalLot, lotData, unit, zone, wallZones))
                    {
                        diagSkippedOpen++;
                        if (_zones.TryGetValue(zone.InstanceID, out var openExisting))
                        {
                            openExisting.TargetDarkness = 0f;
                            openExisting.LastSeenEvalId = _evalId;
                        }
                        continue;
                    }

                    bool shouldDarken = ShouldDarkenZoneByAccess(
                        canonicalLot,
                        lotData,
                        unit,
                        zone,
                        isBuildMode,
                        activeHouseholdGuid,
                        activeMembers);

                    if (shouldDarken)
                    {
                        diagDarkened++;
                        _darkenedLots.Add(canonicalLot);
                        _darkenedLots.Add(liveLot);
                        _darkenedLiveLots.Add(liveLot);

                        if (!_zones.TryGetValue(zone.InstanceID, out var zState))
                        {
                            float floorY = ZoneRegistryService.GetZoneFloorWorldY(zone);
                            float roomH = ZoneRegistryService.GetZoneRoomHeight(zone, floorY);
                            zState = new DarkenedZoneState
                            {
                                CanonicalLotGuid = canonicalLot,
                                LiveLotGuid = liveLot,
                                Zone = zone,
                                FloorY = floorY,
                                RoomHeight = roomH,
                                CurrentDarkness = 0f,
                                TargetDarkness = 1f,
                                LastSeenEvalId = _evalId
                            };
                            _zones[zone.InstanceID] = zState;
                        }
                        else
                        {
                            zState.CanonicalLotGuid = canonicalLot;
                            zState.LiveLotGuid = liveLot;
                            zState.Zone = zone;
                            zState.TargetDarkness = 1f;
                            zState.LastSeenEvalId = _evalId;
                        }
                    }
                    else if (_zones.TryGetValue(zone.InstanceID, out var existing))
                    {
                        existing.TargetDarkness = 0f;
                        existing.LastSeenEvalId = _evalId;
                    }
                }
            }

            // Clean up destroyed zones; fade out zones no longer in active lots.
            _staleIntKeys.Clear();
            foreach (var kvp in _zones)
            {
                var st = kvp.Value;
                if (st.Zone == null)
                {
                    if (st.OverlayGo != null)
                        Destroy(st.OverlayGo);
                    _staleIntKeys.Add(kvp.Key);
                }
                else if (st.LastSeenEvalId != _evalId)
                {
                    st.TargetDarkness = 0f;
                }
            }
            for (int i = 0; i < _staleIntKeys.Count; i++)
                _zones.Remove(_staleIntKeys[i]);

            ReconcileVisualTargets(mode);
            ReconcileAlwaysVisibleEntryDoors();

            if (!_loggedFirstDiagnostic && diagCheckedZones > 0)
            {
                _loggedFirstDiagnostic = true;
                string sampleShader = "none";
                foreach (var kvp in _renderers)
                {
                    var mat = kvp.Value.Renderer != null ? kvp.Value.Renderer.sharedMaterial : null;
                    if (mat != null && mat.shader != null)
                    {
                        sampleShader = $"{mat.shader.name} (origColors={kvp.Value.OriginalColors.Count})";
                        break;
                    }
                }
                Plugin.Log.LogInfo(
                    $"[RoomVisibility] Mode={mode}, checked={diagCheckedZones}, darkened={diagDarkened}, skippedOpen={diagSkippedOpen}, renderers={_renderers.Count}, lights={_suppressedLights.Count}, sampleShader={sampleShader}");
            }
        }

        private void FadeOutAllTrackedZones()
        {
            _staleIntKeys.Clear();
            foreach (var kvp in _zones)
            {
                if (kvp.Value.Zone == null)
                {
                    if (kvp.Value.OverlayGo != null)
                        Destroy(kvp.Value.OverlayGo);
                    _staleIntKeys.Add(kvp.Key);
                }
                else
                {
                    kvp.Value.TargetDarkness = 0f;
                }
            }
            for (int i = 0; i < _staleIntKeys.Count; i++)
                _zones.Remove(_staleIntKeys[i]);
        }

        private static bool IsBuildGameState(GameStates state)
        {
            return state == GameStates.BuildMode ||
                   state == GameStates.Painting ||
                   state == GameStates.PlaceSegment ||
                   state == GameStates.Bulldozer ||
                   state == GameStates.Molding ||
                   state == GameStates.Pipette ||
                   state == GameStates.ReplaceWallWithFence ||
                   state == GameStates.Terrain;
        }

        private List<AssetCharacter> CollectActiveHouseholdMembers(ulong householdGuid)
        {
            _scratchActiveMembers.Clear();
            var hh = HouseholdManager.Instance?.GetHouseholdByGUID(householdGuid);
            var charMgr = CharacterManager.Instance;
            var ids = hh?.Data?.Characters;
            if (ids == null || charMgr == null)
                return _scratchActiveMembers;

            for (int i = 0; i < ids.Count; i++)
            {
                var ch = charMgr.GetCharacterByGUID(ids[i]);
                if (ch?.Data != null && !ch.Data.IsDeadOrTakenAway)
                    _scratchActiveMembers.Add(ch);
            }

            return _scratchActiveMembers;
        }

        private static bool ShouldDarkenZoneByAccess(
            ulong canonicalLot,
            LotMultiPropertyData lotData,
            PropertyUnit unit,
            ZoneWallObject zone,
            bool isBuildMode,
            ulong activeHouseholdGuid,
            List<AssetCharacter>? activeMembers)
        {
            if (isBuildMode)
            {
                if (lotData.OwnsAllPrivateUnits(activeHouseholdGuid))
                    return false;

                if (unit.Category == UnitCategory.Common)
                {
                    if (unit.CommonAccess == CommonAccessScope.Public)
                        return false;

                    if (Plugin.Ownership.DoesHouseholdControlAnyUnitOnLot(canonicalLot, activeHouseholdGuid) ||
                        DoesHouseholdOwnAnyUnitOnLot(lotData, activeHouseholdGuid))
                    {
                        return false;
                    }

                    return true;
                }

                if (unit.OwnerHouseholdGuid == activeHouseholdGuid ||
                    unit.GetEffectiveControllerHouseholdGuid() == activeHouseholdGuid)
                {
                    return false;
                }

                return true;
            }

            // Live Mode: visible only if at least one living member of the active household currently has access.
            if (activeMembers != null && activeMembers.Count > 0)
            {
                for (int i = 0; i < activeMembers.Count; i++)
                {
                    if (Plugin.AccessControl.CanCharacterAccessUnit(canonicalLot, unit, activeMembers[i], zone.InstanceID))
                        return false;
                }

                return true;
            }

            if (unit.Category == UnitCategory.Common && unit.CommonAccess == CommonAccessScope.Public)
                return false;

            return unit.GetEffectiveControllerHouseholdGuid() != activeHouseholdGuid;
        }

        private static bool DoesHouseholdOwnAnyUnitOnLot(LotMultiPropertyData lotData, ulong householdGuid)
        {
            if (householdGuid == 0)
                return false;

            for (int i = 0; i < lotData.Units.Count; i++)
            {
                var u = lotData.Units[i];
                if (u.Category != UnitCategory.Common && u.OwnerHouseholdGuid == householdGuid)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Returns true only for enclosed, covered indoor rooms.
        /// Excludes balconies, fenced terraces, and uncovered courtyards.
        /// </summary>
        private static bool IsZoneClosedInterior(
            ulong canonicalLot,
            LotMultiPropertyData lotData,
            PropertyUnit unit,
            ZoneWallObject zone,
            List<ZoneWallObject> allLotZones)
        {
            if (zone.IsGlobal || zone.Segments == null || zone.Segments.Count < 3)
                return false;

            // 1. Check overhead cover: must have an active ceiling platform OR a room directly above on Layer + 1.
            bool hasCover = false;
            if (zone.Platforms != null)
            {
                for (int i = 0; i < zone.Platforms.Count; i++)
                {
                    var plat = zone.Platforms[i];
                    if (plat != null && plat.IsCeiling && !plat.DisabledByUser)
                    {
                        hasCover = true;
                        break;
                    }
                }
            }

            if (!hasCover)
            {
                for (int i = 0; i < allLotZones.Count; i++)
                {
                    var above = allLotZones[i];
                    if (above != null && !above.IsGlobal && above.Layer == zone.Layer + 1 &&
                        ZoneRegistryService.IsPointInsideZoneXZ(above, zone.AveragePosition.x, zone.AveragePosition.z))
                    {
                        hasCover = true;
                        break;
                    }
                }
            }

            if (!hasCover)
                return false;

            // 2. Exclude zones bounded by EXTERIOR fences/railings (balconies, porches, patios) or disabled exterior walls.
            //    Interior railings (e.g. wooden stair railings inside a closed condo stairwell) do NOT make the room open!
            for (int i = 0; i < zone.Segments.Count; i++)
            {
                if (zone.Segments[i]?.Segment is not SegmentWallObject wall)
                    continue;

                bool hasFence = wall.IsFence();
                if (!hasFence && wall.WallSections != null)
                {
                    for (int s = 0; s < wall.WallSections.Count; s++)
                    {
                        var sec = wall.WallSections[s];
                        if (sec != null && sec.IsFence)
                        {
                            hasFence = true;
                            break;
                        }
                    }
                }

                if (!hasFence && !wall.IsDisabledByUser())
                    continue;

                // Only disqualify if this fence or disabled wall faces OUTSIDE (no zone on the other side)
                // or faces a Public common area (e.g. open balcony/patio overlooking the street/plaza).
                bool facesOutsideOrPublic = true;
                if (Plugin.ZoneRegistry.TryGetWallSides(canonicalLot, wall.InstanceID, out var sides) && sides != null)
                {
                    int? otherZoneId = sides.ZoneOnSideA == zone.InstanceID
                        ? sides.ZoneOnSideB
                        : (sides.ZoneOnSideB == zone.InstanceID ? sides.ZoneOnSideA : null);

                    if (otherZoneId.HasValue)
                    {
                        var otherUnit = lotData.FindUnitByZoneId(otherZoneId.Value);
                        if (otherUnit != null &&
                            (otherUnit.UnitId == unit.UnitId ||
                             !(otherUnit.Category == UnitCategory.Common && otherUnit.CommonAccess == CommonAccessScope.Public)))
                        {
                            facesOutsideOrPublic = false;
                        }
                    }
                }

                if (facesOutsideOrPublic)
                    return false;
            }

            return true;
        }

        // -------------------------------------------------------------------------
        // Zero-raycast visual target reconciliation (walks ONLY darkened zones!)
        // -------------------------------------------------------------------------

        private void ReconcileVisualTargets(RoomDarkeningMode mode)
        {
            if (_zones.Count == 0)
            {
                if (_renderers.Count > 0 || _suppressedLights.Count > 0 ||
                    _suppressedSunbeams.Count > 0 || _hiddenCharacters.Count > 0)
                {
                    RestoreAllNonZoneResources();
                }
                return;
            }

            _visitedItemIds.Clear();
            _activeLightIds.Clear();
            _activeSunbeamIds.Clear();
            _activeHiddenCharIds.Clear();

            // 1. Walk ONLY darkened zones -> floors, inner wall faces, floor/ceiling items, wall items, and their lights!
            foreach (var kvp in _zones)
            {
                var zState = kvp.Value;
                if (zState.Zone == null)
                    continue;

                var zone = zState.Zone;
                int zoneId = zone.InstanceID;
                bool suppressLightsHere = zState.CurrentDarkness >= 0.2f || zState.TargetDarkness >= 0.5f;

                // 1a. Platforms (floor renderer + floor/ceiling ItemsOnThis)
                if (zone.Platforms != null)
                {
                    for (int p = 0; p < zone.Platforms.Count; p++)
                    {
                        var plat = zone.Platforms[p];
                        if (plat == null)
                            continue;

                        if (!plat.IsCeiling && plat.TopRenderer?.MeshRenderer != null)
                            RegisterOrTouchRenderer(plat.TopRenderer.MeshRenderer, zoneId, ownerItem: null, isItemRenderer: false);

                        if (plat.ItemsOnThis != null)
                        {
                            for (int k = 0; k < plat.ItemsOnThis.Count; k++)
                            {
                                var platItem = plat.ItemsOnThis[k];
                                if (platItem == null)
                                    continue;

                                // Ceiling items attached to the underside of a floor platform belong to the room
                                // BELOW, not to this floor's zone (handled via spatial probe in 1c/1d).
                                if (!plat.IsCeiling && platItem.IsCeilingItem)
                                    continue;

                                CollectItemRecursive(platItem, zoneId, suppressLightsHere, depth: 0);
                            }
                        }
                    }
                }

                // 1b. Segments (inner wall face renderers + interior wall-mounted ItemsOnThis)
                if (zone.Segments != null)
                {
                    for (int s = 0; s < zone.Segments.Count; s++)
                    {
                        if (zone.Segments[s]?.Segment is not SegmentWallObject wall || wall.WallSections == null)
                            continue;

                        bool darkenSideA = false;
                        bool darkenSideB = false;
                        bool bothSidesDarkened = false;

                        if (Plugin.ZoneRegistry.TryGetWallSides(zState.CanonicalLotGuid, wall.InstanceID, out var sides) && sides != null)
                        {
                            darkenSideA = sides.ZoneOnSideA == zoneId;
                            darkenSideB = sides.ZoneOnSideB == zoneId;
                            bothSidesDarkened =
                                sides.ZoneOnSideA.HasValue && sides.ZoneOnSideB.HasValue &&
                                _zones.ContainsKey(sides.ZoneOnSideA.Value) &&
                                _zones.ContainsKey(sides.ZoneOnSideB.Value);
                        }

                        // Fallback for split-level / stairwell walls where ZoneRegistry didn't map this zoneId to either side.
                        if (!darkenSideA && !darkenSideB)
                        {
                            TryResolveInnerWallSideFallback(wall, zone, out darkenSideA, out darkenSideB);
                        }

                        if (!darkenSideA && !darkenSideB)
                            continue;

                        for (int ws = 0; ws < wall.WallSections.Count; ws++)
                        {
                            var sec = wall.WallSections[ws];
                            if (sec == null)
                                continue;

                            if (darkenSideA && sec.SideA?.MeshRenderer != null)
                                RegisterOrTouchRenderer(sec.SideA.MeshRenderer, zoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);

                            if (darkenSideB && sec.SideB?.MeshRenderer != null)
                                RegisterOrTouchRenderer(sec.SideB.MeshRenderer, zoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);

                            // Darken cutaway wall top caps on interior partitions inside a darkened apartment
                            // so they don't pop out as bright white strips when walls are lowered/cutaway.
                            if (bothSidesDarkened && sec.Top?.MeshRenderer != null)
                                RegisterOrTouchRenderer(sec.Top.MeshRenderer, zoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);

                            // Darken/cull interior fence/railing segments (e.g. stair railings inside a closed stairwell).
                            if (sec.Fence?.MeshRenderer != null && (bothSidesDarkened || wall.IsFence() || sec.IsFence))
                                RegisterOrTouchRenderer(sec.Fence.MeshRenderer, zoneId, ownerItem: null, isItemRenderer: true);

                            if (sec.ItemsOnThis == null)
                                continue;

                            for (int k = 0; k < sec.ItemsOnThis.Count; k++)
                            {
                                var item = sec.ItemsOnThis[k];
                                if (item == null || item.IsImpostorForLot != 0)
                                    continue;

                                // Protect exterior/hallway doors and windows!
                                bool isPassThrough = item.Hole != null || IsItemDoorCached(item);
                                if (isPassThrough)
                                {
                                    if (!bothSidesDarkened)
                                        continue;
                                }
                                else
                                {
                                    bool mountedOnDarkSide =
                                        (item.WallSideOn == WallVerticalSectionPartSides.SideA && darkenSideA) ||
                                        (item.WallSideOn == WallVerticalSectionPartSides.SideB && darkenSideB);
                                    if (!mountedOnDarkSide)
                                        continue;
                                }

                                CollectItemRecursive(item, zoneId, suppressLightsHere, depth: 0);
                            }
                        }

                        // Also darken the wall's lowered/cutaway stub (OutlineSection) so lowered interior walls
                        // and the inner face of lowered boundary walls turn black instead of bright white!
                        var outlineSec = wall.OutlineSection;
                        if (outlineSec != null)
                        {
                            if (darkenSideA && outlineSec.SideA?.MeshRenderer != null)
                                RegisterOrTouchRenderer(outlineSec.SideA.MeshRenderer, zoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);

                            if (darkenSideB && outlineSec.SideB?.MeshRenderer != null)
                                RegisterOrTouchRenderer(outlineSec.SideB.MeshRenderer, zoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);

                            if (bothSidesDarkened && outlineSec.Top?.MeshRenderer != null)
                                RegisterOrTouchRenderer(outlineSec.Top.MeshRenderer, zoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);
                        }
                    }
                }
            }

            // 1c. Also check ItemManager.ItemWithLights directly (tiny list, zero raycasts!) so ceiling lamps
            //     and wall sconces not linked in platform/section lists are always turned off inside darkened rooms.
            var itemsWithLights = ItemManager.Instance?.ItemWithLights;
            if (itemsWithLights != null && _darkenedLots.Count > 0)
            {
                for (int i = 0; i < itemsWithLights.Count; i++)
                {
                    var item = itemsWithLights[i];
                    if (item == null || item.IsImpostorForLot != 0)
                        continue;

                    if (!TryFindDarkenedZoneForLightItem(item, out var lightZone) || lightZone == null)
                        continue;

                    bool suppressLightsHere = lightZone.CurrentDarkness >= 0.2f || lightZone.TargetDarkness >= 0.5f;
                    CollectItemRecursive(item, lightZone.Zone.InstanceID, suppressLightsHere, depth: 0);
                }
            }

            // 1d. Catch ceiling-mounted items (hanging plants, chandeliers, ceiling fans) that Paralives does not
            //     register in platform.ItemsOnThis. Pre-filters by IsCeilingItem + _darkenedLots (O(1) hash, zero raycasts).
            var allItems = ItemManager.Instance?.AllItems;
            if (allItems != null && _darkenedLots.Count > 0)
            {
                for (int i = 0; i < allItems.Count; i++)
                {
                    var item = allItems[i];
                    if (item == null || !item.IsCeilingItem || item.IsImpostorForLot != 0)
                        continue;

                    ulong itemLot = item.LotPlacedOnGUID != 0
                        ? item.LotPlacedOnGUID
                        : (item.FloorPlacedOn?.WallZone != null ? item.FloorPlacedOn.WallZone.LotPlacedOnGUID : 0);
                    if (itemLot == 0 || !_darkenedLots.Contains(itemLot))
                        continue;

                    if (Plugin.ZoneRegistry.TryResolveCeilingItemZone(item, out _, out var ceilWallZone, itemLot) &&
                        ceilWallZone != null &&
                        _zones.TryGetValue(ceilWallZone.InstanceID, out var ceilZone) &&
                        ceilZone != null)
                    {
                        bool suppressLightsHere = ceilZone.CurrentDarkness >= 0.2f || ceilZone.TargetDarkness >= 0.5f;
                        CollectItemRecursive(item, ceilZone.Zone.InstanceID, suppressLightsHere, depth: 0);
                    }
                }
            }

            // 1e. Catch standalone interior half-walls, divider walls, stair railings/fences & fence posts
            //     sitting entirely inside darkened zones (not part of a room's outer boundary).
            //     Requires matching lot + floor layer, excludes any boundary wall touching a visible zone
            //     via ZoneRegistry.TryGetWallSides, and verifies +/-0.20m perpendicular probes both fall
            //     inside darkened zones on that same floor.
            var segMgr = SegmentManager.Instance;
            if (segMgr != null && _darkenedLiveLots.Count > 0)
            {
                foreach (ulong lotGuid in _darkenedLiveLots)
                {
                    var lotSegments = segMgr.GetLotSegments(lotGuid);
                    if (lotSegments == null)
                        continue;

                    ulong canonicalLot = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(lotGuid);

                    for (int i = 0; i < lotSegments.Count; i++)
                    {
                        if (lotSegments[i] is not SegmentWallObject wall ||
                            wall.WallSections == null ||
                            wall.NodeA == null ||
                            wall.NodeB == null)
                        {
                            continue;
                        }

                        // Skip any wall mapped as a boundary touching outside or a non-darkened zone.
                        if (canonicalLot != 0 &&
                            Plugin.ZoneRegistry.TryGetWallSides(canonicalLot, wall.InstanceID, out var sides) &&
                            sides != null)
                        {
                            bool bothSidesDark =
                                sides.ZoneOnSideA.HasValue && sides.ZoneOnSideB.HasValue &&
                                _zones.ContainsKey(sides.ZoneOnSideA.Value) &&
                                _zones.ContainsKey(sides.ZoneOnSideB.Value);
                            if (!bothSidesDark)
                                continue;
                        }

                        bool anyFenceSection = wall.IsFence();
                        if (!anyFenceSection)
                        {
                            for (int ws = 0; ws < wall.WallSections.Count; ws++)
                            {
                                if (wall.WallSections[ws] != null && wall.WallSections[ws].IsFence)
                                {
                                    anyFenceSection = true;
                                    break;
                                }
                            }
                        }

                        int wallLayer = wall.NodeA.Layer;
                        Vector3 posA = wall.NodeA.Position;
                        Vector3 posB = wall.NodeB.Position;
                        float midX = (posA.x + posB.x) * 0.5f;
                        float midZ = (posA.z + posB.z) * 0.5f;
                        Vector3 segDir = new(posB.x - posA.x, 0f, posB.z - posA.z);

                        DarkenedZoneState? innerZone;
                        if (segDir.sqrMagnitude > 1e-6f)
                        {
                            segDir.Normalize();
                            Vector3 perp = new(-segDir.z, 0f, segDir.x);
                            bool leftDark = TryFindDarkenedZoneOnFloor(lotGuid, wallLayer, midX + perp.x * 0.20f, midZ + perp.z * 0.20f, out var leftZone) && leftZone != null;
                            bool rightDark = TryFindDarkenedZoneOnFloor(lotGuid, wallLayer, midX - perp.x * 0.20f, midZ - perp.z * 0.20f, out var rightZone) && rightZone != null;
                            if (!leftDark || !rightDark)
                                continue;

                            innerZone = leftZone ?? rightZone;
                        }
                        else
                        {
                            if (!TryFindDarkenedZoneOnFloor(lotGuid, wallLayer, midX, midZ, out innerZone) || innerZone == null)
                                continue;
                        }

                        if (innerZone?.Zone == null)
                            continue;

                        int innerZoneId = innerZone.Zone.InstanceID;
                        bool suppressLightsHere = innerZone.CurrentDarkness >= 0.2f || innerZone.TargetDarkness >= 0.5f;

                        for (int ws = 0; ws < wall.WallSections.Count; ws++)
                        {
                            var sec = wall.WallSections[ws];
                            if (sec == null)
                                continue;

                            if (sec.SideA?.MeshRenderer != null)
                                RegisterOrTouchRenderer(sec.SideA.MeshRenderer, innerZoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);

                            if (sec.SideB?.MeshRenderer != null)
                                RegisterOrTouchRenderer(sec.SideB.MeshRenderer, innerZoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);

                            if (sec.Top?.MeshRenderer != null)
                                RegisterOrTouchRenderer(sec.Top.MeshRenderer, innerZoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);

                            if (sec.Fence?.MeshRenderer != null)
                                RegisterOrTouchRenderer(sec.Fence.MeshRenderer, innerZoneId, ownerItem: null, isItemRenderer: true);

                            if (sec.ItemsOnThis != null)
                            {
                                for (int k = 0; k < sec.ItemsOnThis.Count; k++)
                                    CollectItemRecursive(sec.ItemsOnThis[k], innerZoneId, suppressLightsHere, depth: 0);
                            }
                        }

                        var outlineSec = wall.OutlineSection;
                        if (outlineSec != null)
                        {
                            if (outlineSec.SideA?.MeshRenderer != null)
                                RegisterOrTouchRenderer(outlineSec.SideA.MeshRenderer, innerZoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);

                            if (outlineSec.SideB?.MeshRenderer != null)
                                RegisterOrTouchRenderer(outlineSec.SideB.MeshRenderer, innerZoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);

                            if (outlineSec.Top?.MeshRenderer != null)
                                RegisterOrTouchRenderer(outlineSec.Top.MeshRenderer, innerZoneId, ownerItem: null, isItemRenderer: false, isWallSurface: true);
                        }

                        if (anyFenceSection)
                        {
                            var postA = wall.NodeA.GetComponentInChildren<FencePostObject>(true)?.GetFenceMeshRenderer();
                            if (postA != null)
                                RegisterOrTouchRenderer(postA, innerZoneId, ownerItem: null, isItemRenderer: true);

                            var postB = wall.NodeB.GetComponentInChildren<FencePostObject>(true)?.GetFenceMeshRenderer();
                            if (postB != null)
                                RegisterOrTouchRenderer(postB, innerZoneId, ownerItem: null, isItemRenderer: true);
                        }
                    }
                }
            }

            // 2. Restore any lights no longer inside darkened zones.
            _staleIntKeys.Clear();
            foreach (var kvp in _suppressedLights)
            {
                if (!_activeLightIds.Contains(kvp.Key))
                {
                    if (kvp.Value != null)
                        kvp.Value.enabled = true;
                    _staleIntKeys.Add(kvp.Key);
                }
            }
            for (int i = 0; i < _staleIntKeys.Count; i++)
                _suppressedLights.Remove(_staleIntKeys[i]);

            // 3. Reconcile window sunbeams projecting into darkened zones (fast 2D check, zero raycasts!).
            var sunbeamItems = ItemManager.Instance?.ItemsThatCanHaveASunbeam;
            if (sunbeamItems != null && _darkenedLots.Count > 0)
            {
                for (int i = 0; i < sunbeamItems.Count; i++)
                {
                    var sbComp = sunbeamItems[i];
                    var sbRenderer = sbComp?.Sunbeam?.MeshRenderer;
                    if (sbRenderer == null)
                        continue;

                    if (TryFindDarkenedZoneFast2D(sbRenderer.bounds.center, out var zState) && zState != null &&
                        (zState.CurrentDarkness >= 0.2f || zState.TargetDarkness >= 0.5f))
                    {
                        int sid = sbRenderer.GetInstanceID();
                        _activeSunbeamIds.Add(sid);
                        if (!_suppressedSunbeams.ContainsKey(sid))
                            _suppressedSunbeams[sid] = sbRenderer;

                        if (sbRenderer.enabled)
                            sbRenderer.enabled = false;
                    }
                }
            }

            _staleIntKeys.Clear();
            foreach (var kvp in _suppressedSunbeams)
            {
                if (!_activeSunbeamIds.Contains(kvp.Key))
                {
                    if (kvp.Value != null)
                        kvp.Value.enabled = true;
                    _staleIntKeys.Add(kvp.Key);
                }
            }
            for (int i = 0; i < _staleIntKeys.Count; i++)
                _suppressedSunbeams.Remove(_staleIntKeys[i]);

            // 4. Reconcile loaded NPC visuals inside darkened zones (fast 2D check, zero raycasts!).
            ReconcileHiddenCharacters(HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0);

            // 5. Sweep renderers no longer belonging to any darkened zone.
            _staleIntKeys.Clear();
            foreach (var kvp in _renderers)
            {
                if (kvp.Value.Renderer == null || kvp.Value.LastSeenEvalId != _evalId)
                {
                    RestoreRenderer(kvp.Value);
                    _staleIntKeys.Add(kvp.Key);
                }
            }
            for (int i = 0; i < _staleIntKeys.Count; i++)
                _renderers.Remove(_staleIntKeys[i]);
        }

        private CachedItemVisuals GetOrBuildItemVisuals(ItemObjectRoot item)
        {
            int itemId = item.InstanceID;
            if (_itemVisualCache.TryGetValue(itemId, out var cached) && cached.Item == item)
                return cached;

            bool isMirrorItem = item.GetComponentInChildren<ItemObjectMirror>(true) != null;

            _scratchRenderers.Clear();
            item.GetComponentsInChildren(true, _scratchRenderers);

            int validCount = 0;
            for (int r = 0; r < _scratchRenderers.Count; r++)
            {
                var rend = _scratchRenderers[r];
                if (rend != null && (rend is MeshRenderer || rend is SkinnedMeshRenderer))
                    validCount++;
            }

            var renderers = validCount > 0 ? new Renderer[validCount] : Array.Empty<Renderer>();
            var isMirrorFlags = validCount > 0 ? new bool[validCount] : Array.Empty<bool>();
            int idx = 0;
            for (int r = 0; r < _scratchRenderers.Count; r++)
            {
                var rend = _scratchRenderers[r];
                if (rend == null || (rend is not MeshRenderer && rend is not SkinnedMeshRenderer))
                    continue;

                renderers[idx] = rend;
                isMirrorFlags[idx] = isMirrorItem &&
                    rend.sharedMaterial?.shader != null &&
                    rend.sharedMaterial.shader.name.IndexOf("Mirror", StringComparison.OrdinalIgnoreCase) >= 0;
                idx++;
            }

            _scratchLights.Clear();
            item.GetComponentsInChildren(true, _scratchLights);
            int lightCount = 0;
            for (int l = 0; l < _scratchLights.Count; l++)
            {
                if (_scratchLights[l]?.Light != null)
                    lightCount++;
            }

            var lights = lightCount > 0 ? new Light[lightCount] : Array.Empty<Light>();
            int lIdx = 0;
            for (int l = 0; l < _scratchLights.Count; l++)
            {
                var lc = _scratchLights[l]?.Light;
                if (lc != null)
                    lights[lIdx++] = lc;
            }

            cached = new CachedItemVisuals
            {
                Item = item,
                Renderers = renderers,
                IsMirrorGlass = isMirrorFlags,
                Lights = lights
            };
            _itemVisualCache[itemId] = cached;
            return cached;
        }

        private bool IsItemDoorCached(ItemObjectRoot item)
        {
            int itemId = item.InstanceID;
            if (_itemVisualCache.TryGetValue(itemId, out var cached) && cached.Item == item)
            {
                if (!cached.IsDoorResolved)
                {
                    cached.IsDoor = item.GetComponentInChildren<ItemObjectDoor>() != null;
                    cached.IsDoorResolved = true;
                }
                return cached.IsDoor;
            }

            return item.GetComponentInChildren<ItemObjectDoor>() != null;
        }

        private void CollectItemRecursive(ItemObjectRoot? item, int zoneId, bool suppressLightsHere, int depth)
        {
            if (item == null || depth > 5 || item.IsImpostorForLot != 0)
                return;

            if (!_visitedItemIds.Add(item.InstanceID))
                return;

            var visuals = GetOrBuildItemVisuals(item);
            for (int r = 0; r < visuals.Renderers.Length; r++)
            {
                var rend = visuals.Renderers[r];
                if (rend == null)
                    continue;

                RegisterOrTouchRenderer(rend, zoneId, ownerItem: item, isItemRenderer: true, isMirrorGlass: visuals.IsMirrorGlass[r]);
            }

            if (suppressLightsHere)
            {
                for (int l = 0; l < visuals.Lights.Length; l++)
                {
                    var lightComp = visuals.Lights[l];
                    if (lightComp == null)
                        continue;

                    int lid = lightComp.GetInstanceID();
                    _activeLightIds.Add(lid);
                    if (!_suppressedLights.ContainsKey(lid))
                        _suppressedLights[lid] = lightComp;

                    if (lightComp.enabled)
                        lightComp.enabled = false;
                }
            }

            // Walk stacked items (e.g. lamp on nightstand, laptop on desk, clutter on shelves).
            var onThis = item.ItemsOnThis;
            if (onThis != null)
            {
                for (int i = 0; i < onThis.Count; i++)
                    CollectItemRecursive(onThis[i], zoneId, suppressLightsHere, depth + 1);
            }

            var attached = item.ItemsAttachedToThis;
            if (attached != null)
            {
                for (int i = 0; i < attached.Count; i++)
                    CollectItemRecursive(attached[i], zoneId, suppressLightsHere, depth + 1);
            }
        }

        /// <summary>
        /// Fast zero-raycast lookup testing only currently tracked darkened zones via 2D XZ polygon + vertical band.
        /// </summary>
        private bool TryFindDarkenedZoneOnFloor(ulong liveLotGuid, int layer, float x, float z, out DarkenedZoneState? match)
        {
            match = null;
            foreach (var kvp in _zones)
            {
                var st = kvp.Value;
                if (st.Zone == null || st.LiveLotGuid != liveLotGuid || st.Zone.Layer != layer)
                    continue;

                if (ZoneRegistryService.IsPointInsideZoneXZ(st.Zone, x, z))
                {
                    match = st;
                    return true;
                }
            }

            return false;
        }

        private bool TryFindDarkenedZoneFast2D(Vector3 worldPos, out DarkenedZoneState? match)
        {
            match = null;
            foreach (var kvp in _zones)
            {
                var st = kvp.Value;
                if (st.Zone == null)
                    continue;

                // Stay strictly below the next floor's elevation (FloorY + RoomHeight) so rooms on floor N
                // never match characters or items standing on the floor of floor N+1!
                if (worldPos.y < st.FloorY - 0.15f || worldPos.y > st.FloorY + st.RoomHeight - 0.15f)
                    continue;

                if (ZoneRegistryService.IsPointInsideZoneXZ(st.Zone, worldPos.x, worldPos.z))
                {
                    match = st;
                    return true;
                }
            }

            return false;
        }

        private static void TryResolveInnerWallSideFallback(
            SegmentWallObject wall,
            ZoneWallObject zone,
            out bool isSideA,
            out bool isSideB)
        {
            isSideA = false;
            isSideB = false;
            if (wall.WallSections == null)
                return;

            for (int i = 0; i < wall.WallSections.Count; i++)
            {
                var sec = wall.WallSections[i];
                if (sec?.SideA?.MeshRenderer == null || sec.SideB?.MeshRenderer == null)
                    continue;

                Vector3 cA = sec.SideA.MeshRenderer.bounds.center;
                Vector3 cB = sec.SideB.MeshRenderer.bounds.center;
                Vector3 dir = new(cA.x - cB.x, 0f, cA.z - cB.z);
                if (dir.sqrMagnitude <= 1e-6f)
                    continue;

                dir.Normalize();
                Vector3 mid = (cA + cB) * 0.5f;
                Vector3 probeA = mid + dir * 0.35f;
                Vector3 probeB = mid - dir * 0.35f;

                bool inA = ZoneRegistryService.IsPointInsideZoneXZ(zone, probeA.x, probeA.z);
                bool inB = ZoneRegistryService.IsPointInsideZoneXZ(zone, probeB.x, probeB.z);
                if (inA && !inB) { isSideA = true; return; }
                if (inB && !inA) { isSideB = true; return; }
            }
        }

        private bool TryFindDarkenedZoneForLightItem(ItemObjectRoot item, out DarkenedZoneState? match)
        {
            match = null;
            if (item == null || _zones.Count == 0)
                return false;

            // 1. Ceiling-mounted lamp: always resolve to the room strictly below the ceiling plane.
            if (item.IsCeilingItem)
            {
                ulong hintLot = item.LotPlacedOnGUID != 0
                    ? item.LotPlacedOnGUID
                    : (item.FloorPlacedOn?.WallZone != null ? item.FloorPlacedOn.WallZone.LotPlacedOnGUID : 0);
                return Plugin.ZoneRegistry.TryResolveCeilingItemZone(item, out _, out var ceilWallZone, hintLot) &&
                       ceilWallZone != null &&
                       _zones.TryGetValue(ceilWallZone.InstanceID, out match);
            }

            // 2. Direct floor platform link.
            var floorZone = item.FloorPlacedOn?.WallZone;
            if (floorZone != null && _zones.TryGetValue(floorZone.InstanceID, out match))
                return true;

            // 3. Wall-mounted lamp: check mounted side first, then probe forward/back slightly.
            if (item.WallSectionPlacedOn?.Wall != null)
            {
                var wall = item.WallSectionPlacedOn.Wall;
                ulong canonical = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(wall.LotPlacedOnGUID);
                if (canonical != 0 && Plugin.ZoneRegistry.TryGetWallSides(canonical, wall.InstanceID, out var sides) && sides != null)
                {
                    if (item.WallSideOn == WallVerticalSectionPartSides.SideA &&
                        sides.ZoneOnSideA.HasValue && _zones.TryGetValue(sides.ZoneOnSideA.Value, out match))
                    {
                        return true;
                    }

                    if (item.WallSideOn == WallVerticalSectionPartSides.SideB &&
                        sides.ZoneOnSideB.HasValue && _zones.TryGetValue(sides.ZoneOnSideB.Value, out match))
                    {
                        return true;
                    }
                }

                Vector3 fwdProbe = item.transform.position + item.transform.forward * 0.30f;
                if (TryFindDarkenedZoneFast2D(fwdProbe, out match))
                    return true;
            }

            // 4. Spatial 2D fallback.
            return TryFindDarkenedZoneFast2D(item.transform.position, out match);
        }

        /// <summary>
        /// Keeps apartment entry doors and condo entrance doors visible even when walls are lowered/cutaway,
        /// so the player can always click them to knock and visit.
        /// </summary>
        private void ReconcileAlwaysVisibleEntryDoors()
        {
            var lots = Plugin.SaveService?.CurrentState?.Lots;
            if (lots == null || lots.Count == 0)
            {
                RestoreAllTrackedEntryDoors();
                return;
            }

            _activeDoorIds.Clear();
            _visitedWallIds.Clear();
            var lotMgr = LotManager.Instance;
            var dirtyVis = ItemManager.Instance?.DirtyVisibilities;

            foreach (var kvp in lots)
            {
                ulong canonicalLot = kvp.Key;
                var lotData = kvp.Value;
                if (lotData == null || !lotData.IsMultiPropertyEnabled || lotData.Units.Count == 0)
                    continue;

                ulong liveLot = Plugin.ZoneRegistry.ResolveLiveAssetLotGuid(canonicalLot);
                if (liveLot == 0)
                    liveLot = canonicalLot;

                if (lotMgr != null)
                {
                    var assetLot = lotMgr.GetLotByGUID(liveLot) ?? lotMgr.GetLotByGUID(canonicalLot);
                    if (assetLot == null || assetLot.ReplacedByImpostor)
                        continue;
                }

                var wallZones = Plugin.ZoneRegistry.GetLotWallZones(canonicalLot);
                for (int z = 0; z < wallZones.Count; z++)
                {
                    var zone = wallZones[z];
                    if (zone?.Segments == null)
                        continue;

                    for (int s = 0; s < zone.Segments.Count; s++)
                    {
                        if (zone.Segments[s]?.Segment is not SegmentWallObject wall || wall.WallSections == null)
                            continue;

                        if (!_visitedWallIds.Add(wall.InstanceID))
                            continue;

                        if (!Plugin.ZoneRegistry.TryGetWallSides(canonicalLot, wall.InstanceID, out var sides) || sides == null)
                            continue;

                        if (!IsEntryBoundaryWall(lotData, sides))
                            continue;

                        for (int ws = 0; ws < wall.WallSections.Count; ws++)
                        {
                            var items = wall.WallSections[ws]?.ItemsOnThis;
                            if (items == null)
                                continue;

                            for (int k = 0; k < items.Count; k++)
                            {
                                var item = items[k];
                                if (item == null || item.IsImpostorForLot != 0)
                                    continue;

                                if (!IsItemDoorCached(item))
                                    continue;

                                int doorId = item.InstanceID;
                                _activeDoorIds.Add(doorId);

                                if (!_trackedEntryDoors.ContainsKey(doorId))
                                {
                                    _trackedEntryDoors[doorId] = (item, item.AlwaysVisibleOnWalls);
                                    AlwaysVisibleEntryDoorIds.Add(doorId);
                                    item.AlwaysVisibleOnWalls = true;
                                    item.InvisibleBecauseOfWallMode = false;
                                    item.InvisibleBecauseOfCamera = false;
                                    if (dirtyVis != null && !dirtyVis.Contains(item))
                                        dirtyVis.Add(item);
                                }
                                else if (!item.AlwaysVisibleOnWalls)
                                {
                                    item.AlwaysVisibleOnWalls = true;
                                    if (dirtyVis != null && !dirtyVis.Contains(item))
                                        dirtyVis.Add(item);
                                }
                            }
                        }
                    }
                }
            }

            _staleIntKeys.Clear();
            foreach (var kvp in _trackedEntryDoors)
            {
                if (!_activeDoorIds.Contains(kvp.Key) || kvp.Value.Item == null)
                {
                    if (kvp.Value.Item != null)
                    {
                        kvp.Value.Item.AlwaysVisibleOnWalls = kvp.Value.OriginalAlwaysVisible;
                        if (dirtyVis != null && !dirtyVis.Contains(kvp.Value.Item))
                            dirtyVis.Add(kvp.Value.Item);
                    }
                    AlwaysVisibleEntryDoorIds.Remove(kvp.Key);
                    _staleIntKeys.Add(kvp.Key);
                }
            }
            for (int i = 0; i < _staleIntKeys.Count; i++)
                _trackedEntryDoors.Remove(_staleIntKeys[i]);
        }

        private static bool IsEntryBoundaryWall(LotMultiPropertyData lotData, WallSideInfo sides)
        {
            var unitA = sides.ZoneOnSideA.HasValue ? lotData.FindUnitByZoneId(sides.ZoneOnSideA.Value) : null;
            var unitB = sides.ZoneOnSideB.HasValue ? lotData.FindUnitByZoneId(sides.ZoneOnSideB.Value) : null;
            if (unitA == unitB)
                return false;

            // Apartment entry door: residential unit facing outside, common area, or another unit.
            bool aIsRes = unitA != null && unitA.Category == UnitCategory.Residential;
            bool bIsRes = unitB != null && unitB.Category == UnitCategory.Residential;
            if (aIsRes || bIsRes)
                return true;

            // Condo entrance door: ResidentsOnly common area facing outside or Public common area.
            bool aIsResOnly = unitA != null && unitA.Category == UnitCategory.Common && unitA.CommonAccess == CommonAccessScope.ResidentsOnly;
            bool bIsResOnly = unitB != null && unitB.Category == UnitCategory.Common && unitB.CommonAccess == CommonAccessScope.ResidentsOnly;
            bool aIsOuter = unitA == null || (unitA.Category == UnitCategory.Common && unitA.CommonAccess == CommonAccessScope.Public);
            bool bIsOuter = unitB == null || (unitB.Category == UnitCategory.Common && unitB.CommonAccess == CommonAccessScope.Public);

            return (aIsResOnly && bIsOuter) || (bIsResOnly && aIsOuter);
        }

        private void RestoreAllTrackedEntryDoors()
        {
            var dirtyVis = ItemManager.Instance?.DirtyVisibilities;
            foreach (var kvp in _trackedEntryDoors)
            {
                if (kvp.Value.Item != null)
                {
                    kvp.Value.Item.AlwaysVisibleOnWalls = kvp.Value.OriginalAlwaysVisible;
                    if (dirtyVis != null && !dirtyVis.Contains(kvp.Value.Item))
                        dirtyVis.Add(kvp.Value.Item);
                }
            }
            _trackedEntryDoors.Clear();
            AlwaysVisibleEntryDoorIds.Clear();
        }

        private void ReconcileHiddenCharacters(ulong activeHh)
        {
            _activeHiddenCharIds.Clear();

            var charMgr = CharacterManager.Instance;
            var loadedVisuals = charMgr?.LoadedCharacterVisuals;

            if (charMgr != null && loadedVisuals != null && _darkenedLots.Count > 0)
            {
                foreach (var kvp in loadedVisuals)
                {
                    ulong charGuid = kvp.Key;
                    var visual = kvp.Value;
                    if (visual == null)
                        continue;

                    var ch = charMgr.GetCharacterByGUID(charGuid);
                    if (ch?.Data == null || ch.Data.IsDeadOrTakenAway)
                        continue;

                    if (activeHh != 0 && AccessControlService.GetCharacterHouseholdGuid(ch) == activeHh)
                        continue;

                    DarkenedZoneState? zState = null;
                    var charZone = ch.Data.OnZoneWallObject;
                    if (charZone != null)
                    {
                        _zones.TryGetValue(charZone.InstanceID, out zState);
                    }
                    else
                    {
                        if (!TryFindDarkenedZoneFast2D(ch.Data.Position, out zState))
                            TryFindDarkenedZoneFast2D(visual.transform.position, out zState);
                    }

                    if (zState != null && zState.TargetDarkness > 0.5f && zState.CurrentDarkness >= 0.35f)
                    {
                        _activeHiddenCharIds.Add(charGuid);
                        HiddenCharacterGuids.Add(charGuid);
                        _hiddenCharacters[charGuid] = visual;
                        if (visual.IsVisible)
                            visual.SetVisibility(false);
                    }
                }
            }

            _staleUlongKeys.Clear();
            foreach (var kvp in _hiddenCharacters)
            {
                if (!_activeHiddenCharIds.Contains(kvp.Key))
                {
                    HiddenCharacterGuids.Remove(kvp.Key);
                    if (kvp.Value != null)
                    {
                        kvp.Value.SetVisibility(true);
                        kvp.Value.IsVisibilityDirty = true;
                    }
                    _staleUlongKeys.Add(kvp.Key);
                }
            }
            for (int i = 0; i < _staleUlongKeys.Count; i++)
                _hiddenCharacters.Remove(_staleUlongKeys[i]);
        }

        private void RestoreAllNonZoneResources()
        {
            foreach (var kvp in _renderers)
                RestoreRenderer(kvp.Value);
            _renderers.Clear();

            foreach (var kvp in _suppressedLights)
            {
                if (kvp.Value != null)
                    kvp.Value.enabled = true;
            }
            _suppressedLights.Clear();

            foreach (var kvp in _suppressedSunbeams)
            {
                if (kvp.Value != null)
                    kvp.Value.enabled = true;
            }
            _suppressedSunbeams.Clear();

            HiddenCharacterGuids.Clear();
            foreach (var kvp in _hiddenCharacters)
            {
                if (kvp.Value != null)
                {
                    kvp.Value.SetVisibility(true);
                    kvp.Value.IsVisibilityDirty = true;
                }
            }
            _hiddenCharacters.Clear();
        }

        private void RegisterOrTouchRenderer(
            Renderer renderer,
            int zoneId,
            ItemObjectRoot? ownerItem,
            bool isItemRenderer,
            bool isMirrorGlass = false,
            bool isWallSurface = false)
        {
            int id = renderer.GetInstanceID();
            if (_renderers.TryGetValue(id, out var existing))
            {
                existing.ZoneInstanceId = zoneId;
                existing.IsMirrorGlass = isMirrorGlass;
                existing.IsWallSurface = existing.IsWallSurface || isWallSurface;
                existing.LastSeenEvalId = _evalId;
                return;
            }

            var state = new DarkenedRendererState
            {
                Renderer = renderer,
                ZoneInstanceId = zoneId,
                OwnerItem = ownerItem,
                IsItemRenderer = isItemRenderer,
                IsWallSurface = isWallSurface,
                IsMirrorGlass = isMirrorGlass,
                HadPropertyBlock = renderer.HasPropertyBlock(),
                LastSeenEvalId = _evalId
            };

            SnapshotOriginalMaterialValues(renderer, state);
            _renderers[id] = state;
        }

        private void SnapshotOriginalMaterialValues(Renderer renderer, DarkenedRendererState state)
        {
            var mat = renderer.sharedMaterial;
            if (!state.HadPropertyBlock && mat != null)
            {
                int matId = mat.GetInstanceID();
                if (!_sharedMaterialPropsCache.TryGetValue(matId, out var sharedProps))
                {
                    sharedProps = new MaterialOriginalProps();
                    for (int i = 0; i < ColorPropIds.Length; i++)
                    {
                        int pid = ColorPropIds[i];
                        if (mat.HasProperty(pid))
                            sharedProps.Colors[pid] = mat.GetColor(pid);
                    }

                    if (mat.HasProperty(PropEmissionColor))
                    {
                        sharedProps.HasEmissionColor = true;
                        sharedProps.EmissionColor = mat.GetColor(PropEmissionColor);
                    }

                    for (int i = 0; i < EmissiveFloatPropIds.Length; i++)
                    {
                        int pid = EmissiveFloatPropIds[i];
                        if (mat.HasProperty(pid))
                            sharedProps.Floats[pid] = mat.GetFloat(pid);
                    }

                    if (mat.HasProperty(PropSmoothness))
                        sharedProps.Floats[PropSmoothness] = mat.GetFloat(PropSmoothness);

                    if (mat.HasProperty(PropMetallic))
                        sharedProps.Floats[PropMetallic] = mat.GetFloat(PropMetallic);

                    _sharedMaterialPropsCache[matId] = sharedProps;
                }

                state.OriginalColors = sharedProps.Colors;
                state.HasEmissionColor = sharedProps.HasEmissionColor;
                state.OriginalEmissionColor = sharedProps.EmissionColor;
                state.OriginalFloats = sharedProps.Floats;
                return;
            }

            state.OriginalColors = new Dictionary<int, Color>(4);
            state.OriginalFloats = new Dictionary<int, float>(4);
            if (state.HadPropertyBlock)
                renderer.GetPropertyBlock(_scratchMpb);

            for (int i = 0; i < ColorPropIds.Length; i++)
            {
                int pid = ColorPropIds[i];
                if (state.HadPropertyBlock)
                {
                    Color mpbCol = _scratchMpb.GetColor(pid);
                    if (mpbCol.a > 0f || mpbCol.r > 0f || mpbCol.g > 0f || mpbCol.b > 0f)
                    {
                        state.OriginalColors[pid] = mpbCol;
                        continue;
                    }
                }

                if (mat != null && mat.HasProperty(pid))
                    state.OriginalColors[pid] = mat.GetColor(pid);
            }

            if (mat != null && mat.HasProperty(PropEmissionColor))
            {
                state.HasEmissionColor = true;
                state.OriginalEmissionColor = state.HadPropertyBlock
                    ? _scratchMpb.GetColor(PropEmissionColor)
                    : mat.GetColor(PropEmissionColor);
            }

            for (int i = 0; i < EmissiveFloatPropIds.Length; i++)
            {
                int pid = EmissiveFloatPropIds[i];
                if (mat != null && mat.HasProperty(pid))
                    state.OriginalFloats[pid] = mat.GetFloat(pid);
            }

            if (mat != null && mat.HasProperty(PropSmoothness))
                state.OriginalFloats[PropSmoothness] = mat.GetFloat(PropSmoothness);

            if (mat != null && mat.HasProperty(PropMetallic))
                state.OriginalFloats[PropMetallic] = mat.GetFloat(PropMetallic);
        }

        private void RestoreRenderer(DarkenedRendererState state)
        {
            if (state.Renderer == null)
                return;

            if (state.SwappedToBlackoutMaterial && state.OriginalSharedMaterials != null)
            {
                state.SwappedToBlackoutMaterial = false;
                state.Renderer.sharedMaterials = state.OriginalSharedMaterials;
            }

            if (state.CulledByUs)
            {
                state.CulledByUs = false;
                state.Renderer.enabled = true;
                if (state.OwnerItem != null && ItemManager.Instance?.DirtyVisibilities != null &&
                    !ItemManager.Instance.DirtyVisibilities.Contains(state.OwnerItem))
                {
                    ItemManager.Instance.DirtyVisibilities.Add(state.OwnerItem);
                }
            }

            if (!state.HadPropertyBlock)
            {
                state.Renderer.SetPropertyBlock(null);
            }
            else
            {
                state.Renderer.GetPropertyBlock(_scratchMpb);
                foreach (var kvp in state.OriginalColors)
                    _scratchMpb.SetColor(kvp.Key, kvp.Value);

                if (state.HasEmissionColor)
                    _scratchMpb.SetColor(PropEmissionColor, state.OriginalEmissionColor);

                foreach (var kvp in state.OriginalFloats)
                    _scratchMpb.SetFloat(kvp.Key, kvp.Value);

                state.Renderer.SetPropertyBlock(_scratchMpb);
            }
        }

        // -------------------------------------------------------------------------
        // Per-frame smooth fade & lightweight enforcement (O(1) lookups, zero alloc)
        // -------------------------------------------------------------------------

        private void TickAnimationsAndEnforce(Player? player, RoomDarkeningMode mode)
        {
            float step = FadeSpeed * Time.unscaledDeltaTime;
            float silhouetteIntensity = Mathf.Clamp(Plugin.Settings?.SilhouetteDarkness?.Value ?? 0.93f, 0.50f, 0.99f);

            // 1. Advance zone fade animations and update floor overlay caps.
            _staleIntKeys.Clear();
            bool anyZoneFinishedReveal = false;
            bool anyZoneAnimating = false;

            foreach (var kvp in _zones)
            {
                var zState = kvp.Value;
                if (zState.Zone == null)
                {
                    if (zState.OverlayGo != null)
                        Destroy(zState.OverlayGo);
                    _staleIntKeys.Add(kvp.Key);
                    anyZoneFinishedReveal = true;
                    continue;
                }

                if (Mathf.Abs(zState.CurrentDarkness - zState.TargetDarkness) > 0.0005f)
                {
                    zState.CurrentDarkness = Mathf.MoveTowards(zState.CurrentDarkness, zState.TargetDarkness, step);
                    anyZoneAnimating = true;
                }

                if (zState.TargetDarkness <= 0.001f && zState.CurrentDarkness <= 0.001f)
                {
                    if (zState.OverlayGo != null)
                        Destroy(zState.OverlayGo);
                    _staleIntKeys.Add(kvp.Key);
                    anyZoneFinishedReveal = true;
                }
                else
                {
                    UpdateZoneFloorOverlay(zState, player, mode, silhouetteIntensity);
                }
            }

            for (int i = 0; i < _staleIntKeys.Count; i++)
                _zones.Remove(_staleIntKeys[i]);

            if (anyZoneFinishedReveal)
                _dirty = true;

            _hasActiveFades = anyZoneAnimating || anyZoneFinishedReveal;

            // 2. Apply darkness or culling to tracked renderers (O(1) lookup by ZoneInstanceId).
            foreach (var kvp in _renderers)
            {
                var rState = kvp.Value;
                if (rState.Renderer == null)
                    continue;

                float darkness = _zones.TryGetValue(rState.ZoneInstanceId, out var zState)
                    ? zState.CurrentDarkness
                    : 0f;

                bool shouldCull =
                    (mode == RoomDarkeningMode.FullBlackout && rState.IsItemRenderer && darkness >= 0.95f) ||
                    (rState.IsMirrorGlass && darkness >= 0.35f);

                if (shouldCull)
                {
                    if (!rState.CulledByUs)
                        rState.CulledByUs = true;

                    if (rState.Renderer.enabled)
                        rState.Renderer.enabled = false;

                    continue;
                }

                if (rState.CulledByUs)
                {
                    rState.CulledByUs = false;
                    rState.Renderer.enabled = true;
                    if (rState.OwnerItem != null && ItemManager.Instance?.DirtyVisibilities != null &&
                        !ItemManager.Instance.DirtyVisibilities.Contains(rState.OwnerItem))
                    {
                        ItemManager.Instance.DirtyVisibilities.Add(rState.OwnerItem);
                    }
                }

                // In FullBlackout, swap glossy/tiled inner walls to a matte unlit dark black material
                // and explicitly set the PropertyBlock _Color so any existing PropertyBlock never overrides it!
                // Also detect if Paralives' async lot loader replaced sharedMaterial after initial load.
                bool shouldUseBlackoutWallMat = mode == RoomDarkeningMode.FullBlackout && rState.IsWallSurface && darkness >= 0.90f;
                if (shouldUseBlackoutWallMat)
                {
                    bool materialOverwritten = rState.SwappedToBlackoutMaterial &&
                        _blackoutWallMaterial != null &&
                        rState.Renderer.sharedMaterial != _blackoutWallMaterial;

                    if (!rState.SwappedToBlackoutMaterial || materialOverwritten)
                    {
                        EnsureOverlayMaterial();
                        if (_blackoutWallMaterial != null)
                        {
                            if (materialOverwritten || rState.OriginalSharedMaterials == null)
                                rState.OriginalSharedMaterials = rState.Renderer.sharedMaterials;
                            var mats = new Material[Mathf.Max(1, rState.OriginalSharedMaterials.Length)];
                            for (int m = 0; m < mats.Length; m++)
                                mats[m] = _blackoutWallMaterial;
                            rState.Renderer.sharedMaterials = mats;
                            _scratchMpb.Clear();
                            _scratchMpb.SetColor(PropColor, new Color(0.025f, 0.025f, 0.032f, 1f));
                            rState.Renderer.SetPropertyBlock(_scratchMpb);
                            rState.SwappedToBlackoutMaterial = true;
                        }
                    }
                    rState.LastAppliedDarkness = darkness;
                    rState.LastAppliedMode = mode;
                    continue;
                }

                if (rState.SwappedToBlackoutMaterial && rState.OriginalSharedMaterials != null)
                {
                    rState.SwappedToBlackoutMaterial = false;
                    rState.Renderer.sharedMaterials = rState.OriginalSharedMaterials;
                    if (!rState.HadPropertyBlock)
                        rState.Renderer.SetPropertyBlock(null);
                    rState.LastAppliedDarkness = -1f;
                }

                if (Mathf.Abs(rState.LastAppliedDarkness - darkness) > 0.005f || rState.LastAppliedMode != mode)
                {
                    ApplyDarknessToRenderer(rState, darkness, mode, silhouetteIntensity);
                    rState.LastAppliedDarkness = darkness;
                    rState.LastAppliedMode = mode;
                }
            }

            // 3. Re-enforce suppressed lights, sunbeams, and hidden NPCs.
            foreach (var kvp in _suppressedLights)
            {
                if (kvp.Value != null && kvp.Value.enabled)
                    kvp.Value.enabled = false;
            }

            foreach (var kvp in _suppressedSunbeams)
            {
                if (kvp.Value != null && kvp.Value.enabled)
                    kvp.Value.enabled = false;
            }

            foreach (var kvp in _hiddenCharacters)
            {
                if (kvp.Value != null && kvp.Value.IsVisible)
                    kvp.Value.SetVisibility(false);
            }
        }

        private void ApplyDarknessToRenderer(
            DarkenedRendererState state,
            float darkness,
            RoomDarkeningMode mode,
            float silhouetteIntensity)
        {
            float targetFloor = mode == RoomDarkeningMode.FullBlackout
                ? 0.015f
                : (1f - silhouetteIntensity);

            float brightness = Mathf.Lerp(1f, targetFloor, darkness);
            Color ambientTint = new(0.02f, 0.02f, 0.03f, 1f);

            state.Renderer.GetPropertyBlock(_scratchMpb);

            if (state.OriginalColors.Count > 0)
            {
                foreach (var kvp in state.OriginalColors)
                {
                    Color orig = kvp.Value;
                    Color darkened = new(
                        Mathf.Lerp(orig.r * brightness, ambientTint.r, darkness * 0.45f),
                        Mathf.Lerp(orig.g * brightness, ambientTint.g, darkness * 0.45f),
                        Mathf.Lerp(orig.b * brightness, ambientTint.b, darkness * 0.45f),
                        orig.a);
                    _scratchMpb.SetColor(kvp.Key, darkened);
                }
            }
            else
            {
                _scratchMpb.SetColor(PropColor, new Color(brightness, brightness, brightness, 1f));
                _scratchMpb.SetColor(PropBaseColor, new Color(brightness, brightness, brightness, 1f));
            }

            if (state.HasEmissionColor)
            {
                Color origE = state.OriginalEmissionColor;
                _scratchMpb.SetColor(PropEmissionColor, Color.Lerp(origE, Color.black, darkness));
            }

            foreach (var kvp in state.OriginalFloats)
                _scratchMpb.SetFloat(kvp.Key, Mathf.Lerp(kvp.Value, 0f, darkness));

            state.Renderer.SetPropertyBlock(_scratchMpb);
        }

        // -------------------------------------------------------------------------
        // Floor darkening overlay (guarantees dark floor in both Silhouette & FullBlackout)
        // -------------------------------------------------------------------------

        private void UpdateZoneFloorOverlay(
            DarkenedZoneState zState,
            Player? player,
            RoomDarkeningMode mode,
            float silhouetteIntensity)
        {
            if (zState.CurrentDarkness <= 0.02f)
            {
                if (zState.OverlayRenderer != null && zState.OverlayRenderer.enabled)
                    zState.OverlayRenderer.enabled = false;
                return;
            }

            ZoneWallPlatformObject? floorPlat = null;
            if (zState.Zone.Platforms != null)
            {
                for (int i = 0; i < zState.Zone.Platforms.Count; i++)
                {
                    var p = zState.Zone.Platforms[i];
                    if (p != null && !p.IsCeiling && p.TopRenderer?.MeshRenderer != null)
                    {
                        floorPlat = p;
                        break;
                    }
                }
            }

            if (floorPlat?.TopRenderer?.MeshRenderer == null)
            {
                if (zState.OverlayRenderer != null)
                    zState.OverlayRenderer.enabled = false;
                return;
            }

            bool floorVisible = floorPlat.TopRenderer.MeshRenderer.enabled;
            if (floorVisible && player != null && zState.LiveLotGuid != 0)
            {
                int activeLayer = player.GetLotLayer(zState.LiveLotGuid);
                if (zState.Zone.Layer > activeLayer)
                    floorVisible = false;
            }

            if (!floorVisible)
            {
                if (zState.OverlayRenderer != null)
                    zState.OverlayRenderer.enabled = false;
                return;
            }

            Mesh? srcMesh = floorPlat.TopRenderer.MeshWithoutHoles != null
                ? floorPlat.TopRenderer.MeshWithoutHoles
                : (floorPlat.TopRenderer.MeshFilter != null ? floorPlat.TopRenderer.MeshFilter.sharedMesh : null);

            if (srcMesh == null)
                return;

            EnsureOverlayMaterial();
            if (_overlayMaterial == null)
                return;

            if (zState.OverlayGo == null)
            {
                var go = new GameObject($"RoomDarkOverlay_{zState.Zone.InstanceID}", typeof(MeshFilter), typeof(MeshRenderer));
                go.transform.SetParent(_capsRootGo!.transform, false);
                zState.OverlayGo = go;
                zState.OverlayFilter = go.GetComponent<MeshFilter>();
                zState.OverlayRenderer = go.GetComponent<MeshRenderer>();
                zState.OverlayRenderer.sharedMaterial = _overlayMaterial;
                zState.OverlayRenderer.shadowCastingMode = ShadowCastingMode.Off;
                zState.OverlayRenderer.receiveShadows = false;
            }

            if (zState.CachedSourceMesh != srcMesh && zState.OverlayFilter != null)
            {
                zState.OverlayFilter.sharedMesh = srcMesh;
                zState.CachedSourceMesh = srcMesh;
            }

            var srcTransform = floorPlat.TopRenderer.transform;
            Vector3 desiredPos = srcTransform.position + Vector3.up * 0.025f;
            Quaternion desiredRot = srcTransform.rotation;
            Vector3 desiredScale = srcTransform.lossyScale;

            if (!zState.OverlayTransformInitialized ||
                (zState.LastOverlayPos - desiredPos).sqrMagnitude > 1e-6f ||
                Quaternion.Angle(zState.LastOverlayRot, desiredRot) > 0.01f ||
                (zState.LastOverlayScale - desiredScale).sqrMagnitude > 1e-6f)
            {
                zState.OverlayGo.transform.SetPositionAndRotation(desiredPos, desiredRot);
                zState.OverlayGo.transform.localScale = desiredScale;
                zState.LastOverlayPos = desiredPos;
                zState.LastOverlayRot = desiredRot;
                zState.LastOverlayScale = desiredScale;
                zState.OverlayTransformInitialized = true;
            }

            float targetAlpha = mode == RoomDarkeningMode.FullBlackout
                ? zState.CurrentDarkness
                : zState.CurrentDarkness * Mathf.Clamp(silhouetteIntensity * 0.90f, 0.45f, 0.92f);

            if (zState.OverlayRenderer != null)
            {
                if (!zState.OverlayRenderer.enabled)
                    zState.OverlayRenderer.enabled = true;

                if (Mathf.Abs(zState.LastOverlayAlpha - targetAlpha) > 0.005f)
                {
                    _scratchMpb.Clear();
                    _scratchMpb.SetColor(PropColor, new Color(0.015f, 0.015f, 0.022f, targetAlpha));
                    zState.OverlayRenderer.SetPropertyBlock(_scratchMpb);
                    zState.LastOverlayAlpha = targetAlpha;
                }
            }
        }

        private void EnsureOverlayMaterial()
        {
            if (_capsRootGo == null)
            {
                _capsRootGo = new GameObject("ParaEstate_RoomDarkeningCaps");
                DontDestroyOnLoad(_capsRootGo);
            }

            if (_overlayMaterial == null)
            {
                var shader = Shader.Find("Hidden/Internal-Colored") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color");
                if (shader == null)
                    return;

                _overlayMaterial = new Material(shader);
                _overlayMaterial.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                _overlayMaterial.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                _overlayMaterial.SetInt("_Cull", (int)CullMode.Off);
                _overlayMaterial.SetInt("_ZWrite", 0);
                _overlayMaterial.SetInt("_ZTest", (int)CompareFunction.LessEqual);
                _overlayMaterial.renderQueue = 2990;
            }

            if (_blackoutWallMaterial == null)
            {
                var shader = Shader.Find("Hidden/Internal-Colored") ?? Shader.Find("Unlit/Color");
                if (shader == null)
                    return;

                _blackoutWallMaterial = new Material(shader);
                _blackoutWallMaterial.SetInt("_SrcBlend", (int)BlendMode.One);
                _blackoutWallMaterial.SetInt("_DstBlend", (int)BlendMode.Zero);
                _blackoutWallMaterial.SetInt("_Cull", (int)CullMode.Back);
                _blackoutWallMaterial.SetInt("_ZWrite", 1);
                _blackoutWallMaterial.SetInt("_ZTest", (int)CompareFunction.Less);
                _blackoutWallMaterial.SetColor(PropColor, new Color(0.025f, 0.025f, 0.032f, 1f));
                _blackoutWallMaterial.renderQueue = 2005;
            }
        }
    }
}
