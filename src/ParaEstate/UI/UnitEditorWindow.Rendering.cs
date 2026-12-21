using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ParaEstate.Models;
using ParaEstate.Services;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ParaEstate.UI
{
    public partial class UnitEditorWindow
    {
        private void DrawRoomsListSection(LotMultiPropertyData lotData, List<ZoneWallObject> zones, float bodyHeight)
        {
            var selectedUnit = lotData.Units.FirstOrDefault(u => u.UnitId == _selectedUnitId);
            int activeLayer = ZoneRegistryService.GetHighestVisibleLayer(zones);

            var unitRooms = new List<ZoneWallObject>();
            var otherRooms = new List<ZoneWallObject>();
            int unassignedCount = 0;
            int microCount = 0;

            for (int i = 0; i < zones.Count; i++)
            {
                var zone = zones[i];
                bool isMicro = Services.ZoneRegistryService.IsMicroRoom(zone);
                if (isMicro)
                {
                    microCount++;
                    if (!_showMicroRooms)
                        continue;
                }

                var ownerUnit = lotData.FindUnitByZoneId(zone.InstanceID);
                if (selectedUnit != null && ownerUnit != null && ownerUnit.UnitId == selectedUnit.UnitId)
                {
                    unitRooms.Add(zone);
                }
                else
                {
                    if (ownerUnit == null)
                        unassignedCount++;
                    otherRooms.Add(zone);
                }
            }

            unitRooms.Sort((a, b) =>
            {
                int layerCmp = a.Layer.CompareTo(b.Layer);
                return layerCmp != 0 ? layerCmp : a.InstanceID.CompareTo(b.InstanceID);
            });

            // Put unassigned rooms first in the other-rooms list, then sort by floor and ID.
            otherRooms.Sort((a, b) =>
            {
                bool aFree = lotData.FindUnitByZoneId(a.InstanceID) == null;
                bool bFree = lotData.FindUnitByZoneId(b.InstanceID) == null;
                if (aFree != bFree)
                    return aFree ? -1 : 1;

                int layerCmp = a.Layer.CompareTo(b.Layer);
                return layerCmp != 0 ? layerCmp : a.InstanceID.CompareTo(b.InstanceID);
            });

            // 1. Dedicated top list: rooms belonging to the currently selected unit.
            float usedTopHeight = 0f;
            if (selectedUnit != null)
            {
                Color prevContent = GUI.contentColor;
                Color unitCol = GetUnitColor(lotData, selectedUnit);
                GUI.contentColor = Color.Lerp(unitCol, Color.white, 0.35f);
                GUILayout.Label(
                    Loc.T("editor.section_unit_rooms_count", selectedUnit.DisplayName, unitRooms.Count),
                    _sectionHeaderStyle!);
                GUI.contentColor = prevContent;

                float maxUnitBox = Mathf.Clamp(bodyHeight * 0.42f, 140f, 235f);
                float unitBoxHeight = Mathf.Clamp(unitRooms.Count * 26f + 16f, 52f, maxUnitBox);
                usedTopHeight = unitBoxHeight + 30f;
                _unitRoomsScroll = GUILayout.BeginScrollView(_unitRoomsScroll, "box", GUILayout.Height(unitBoxHeight));

                if (unitRooms.Count == 0)
                {
                    GUILayout.Label(Loc.T("editor.no_rooms_in_unit"));
                }
                else
                {
                    for (int i = 0; i < unitRooms.Count; i++)
                    {
                        DrawRoomRow(lotData, selectedUnit, selectedUnit, unitRooms[i], isInSelectedUnitPanel: true);
                    }
                }

                GUILayout.EndScrollView();
                GUILayout.Space(6f);
            }

            // 2. Bottom list: remaining rooms on the lot (with quick filters).
            GUILayout.BeginHorizontal();
            string otherHeader = selectedUnit != null
                ? Loc.T("editor.section_other_rooms_count", otherRooms.Count)
                : Loc.T("editor.section_rooms_count", otherRooms.Count);
            GUILayout.Label(otherHeader, _sectionHeaderStyle!, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            Color prevBg = GUI.backgroundColor;
            if (!_filterUnassignedOnly)
                GUI.backgroundColor = new Color(0.24f, 0.56f, 0.88f, 1f);
            if (GUILayout.Button(Loc.T("editor.filter_all"), GUILayout.Width(52f)))
            {
                _filterUnassignedOnly = false;
            }
            GUI.backgroundColor = prevBg;

            if (_filterUnassignedOnly)
                GUI.backgroundColor = new Color(0.24f, 0.56f, 0.88f, 1f);
            if (GUILayout.Button(Loc.T("editor.filter_unassigned", unassignedCount), GUILayout.Width(82f)))
            {
                _filterUnassignedOnly = !_filterUnassignedOnly;
            }
            GUI.backgroundColor = prevBg;

            if (_filterActiveFloorOnly)
                GUI.backgroundColor = new Color(0.20f, 0.65f, 0.52f, 1f);
            if (GUILayout.Button(Loc.T("editor.filter_active_floor", activeLayer), GUILayout.Width(72f)))
            {
                _filterActiveFloorOnly = !_filterActiveFloorOnly;
            }
            GUI.backgroundColor = prevBg;

            if (microCount > 0)
            {
                if (_showMicroRooms)
                    GUI.backgroundColor = new Color(0.72f, 0.52f, 0.20f, 1f);
                if (GUILayout.Button(Loc.T("editor.filter_micro_rooms", microCount), GUILayout.Width(78f)))
                {
                    _showMicroRooms = !_showMicroRooms;
                    _floorHighlightDirty = true;
                }
                GUI.backgroundColor = prevBg;
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            float otherRoomsHeight = Mathf.Max(160f, bodyHeight - usedTopHeight - 58f);
            _roomsScroll = GUILayout.BeginScrollView(_roomsScroll, "box", GUILayout.Height(otherRoomsHeight));

            int shownCount = 0;
            for (int i = 0; i < otherRooms.Count; i++)
            {
                var zone = otherRooms[i];
                var ownerUnit = lotData.FindUnitByZoneId(zone.InstanceID);

                if (_filterUnassignedOnly && ownerUnit != null)
                    continue;
                if (_filterActiveFloorOnly && zone.Layer != activeLayer)
                    continue;

                shownCount++;
                DrawRoomRow(lotData, selectedUnit, ownerUnit, zone, isInSelectedUnitPanel: false);
            }

            if (shownCount == 0)
            {
                GUILayout.Label(Loc.T("editor.no_matching_rooms"));
            }

            GUILayout.EndScrollView();
        }

        private void DrawRoomRow(
            LotMultiPropertyData lotData,
            PropertyUnit? selectedUnit,
            PropertyUnit? ownerUnit,
            ZoneWallObject zone,
            bool isInSelectedUnitPanel)
        {
            int roomPrice = Plugin.ZoneRegistry.CalculateRoomEstimatedValue(_activeLotGuid, zone);

            GUILayout.BeginHorizontal();
            if (isInSelectedUnitPanel)
            {
                GUILayout.Label(
                    Loc.T("editor.room_unit_item", zone.Layer, zone.InstanceID, $"{zone.SurfaceArea:0.#}", roomPrice),
                    GUILayout.ExpandWidth(true));
            }
            else
            {
                string ownerName = ownerUnit != null
                    ? $"{ownerUnit.DisplayName} ({FormatCategory(ownerUnit.Category)})"
                    : Loc.T("editor.room_unassigned");

                Color prevContent = GUI.contentColor;
                if (ownerUnit == null)
                    GUI.contentColor = new Color(1f, 0.90f, 0.55f, 1f);

                GUILayout.Label(
                    Loc.T("editor.room_list_item", zone.Layer, zone.InstanceID, $"{zone.SurfaceArea:0.#}", roomPrice, ownerName),
                    GUILayout.ExpandWidth(true));
                GUI.contentColor = prevContent;
            }

            if (ownerUnit != null && ownerUnit.Category == UnitCategory.Commercial)
            {
                bool isStaffOnly = ownerUnit.IsZoneStaffOnly(zone.InstanceID);
                Color prevBg = GUI.backgroundColor;
                if (isStaffOnly)
                    GUI.backgroundColor = new Color(0.85f, 0.42f, 0.22f, 1f);
                string scopeLabel = Loc.T(isStaffOnly ? "category.staff_only" : "category.customers");
                if (GUILayout.Button(scopeLabel, GUILayout.Width(72f)))
                {
                    bool nowStaff = Plugin.ZoneRegistry.ToggleZoneStaffOnly(lotData, ownerUnit, zone.InstanceID);
                    Plugin.SaveService.SaveCurrent();
                    string newScope = Loc.T(nowStaff ? "category.staff_only" : "category.customers");
                    _floorHighlightDirty = true;
                    _statusMessage = Loc.T("editor.status_room_staff_scope", zone.InstanceID, newScope);
                }
                GUI.backgroundColor = prevBg;
            }

            if (selectedUnit != null)
            {
                bool belongsToSelected = ownerUnit != null && ownerUnit.UnitId == selectedUnit.UnitId;
                if (belongsToSelected)
                {
                    if (GUILayout.Button(Loc.T("editor.btn_remove"), GUILayout.Width(65f)))
                    {
                        Plugin.ZoneRegistry.UnassignZone(lotData, zone.InstanceID);
                        Plugin.SaveService.SaveCurrent();
                        _floorHighlightDirty = true;
                    }
                }
                else
                {
                    if (GUILayout.Button(Loc.T("editor.btn_assign"), GUILayout.Width(65f)))
                    {
                        Plugin.ZoneRegistry.AssignZoneToUnit(lotData, selectedUnit, zone);
                        Plugin.SaveService.SaveCurrent();
                        _floorHighlightDirty = true;
                    }
                }
            }
            GUILayout.EndHorizontal();
        }

        private static bool IsInTownView()
        {
            try
            {
                if (PlayerManager.Instance?.HybridPlayer1 != null &&
                    PlayerManager.Instance.HybridPlayer1.IsInTownMap(false))
                {
                    return true;
                }

                if (global::UI.Instance != null)
                {
                    var townMap = global::UI.GetOrNull<UITownMap>(0, false);
                    if (townMap != null && townMap.IsVisible)
                        return true;
                }
            }
            catch (Exception ex)
            {
                // Ignore if camera/UI state is transitioning.
                Plugin.LogVerbose("UnitEditorWindow", ex);
            }

            return false;
        }

        private void DrawTownMapLotBadges()
        {
            var cam = Camera.main;
            var allZones = ZoneManager.Instance?.AllZones;
            _badgeRects.Clear();
            if (cam == null || allZones == null)
                return;

            EnsureStyles();
            var seen = new HashSet<ulong>();

            for (int i = 0; i < allZones.Count; i++)
            {
                if (allZones[i] is not LotPerimeterZoneObject lp || lp == null || lp.IsGlobal)
                    continue;

                ulong rawGuid = lp.RealLotGUID != 0 ? lp.RealLotGUID : lp.LotGUID;
                ulong canonicalGuid = Plugin.ZoneRegistry.ResolveCanonicalLotGuid(rawGuid);
                if (canonicalGuid == 0 || !seen.Add(canonicalGuid))
                    continue;

                Vector3 worldPos = lp.AveragePosition + Vector3.up * 3.5f;
                Vector3 screenPos = cam.WorldToScreenPoint(worldPos);
                if (screenPos.z <= 0f ||
                    screenPos.x < -80f || screenPos.x > Screen.width + 80f ||
                    screenPos.y < -40f || screenPos.y > Screen.height + 40f)
                {
                    continue;
                }

                string lotName = !string.IsNullOrWhiteSpace(lp.DisplayName) ? lp.DisplayName.Trim() : string.Empty;
                if (string.IsNullOrEmpty(lotName))
                {
                    var lotAsset = LotManager.Instance?.GetLotByGUID(rawGuid)
                        ?? LotManager.Instance?.GetLotByGUID(canonicalGuid);
                    string addr = lotAsset?.GetAddress() ?? lp.GetAddress() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(addr))
                        lotName = addr.Trim();
                }

                string text = string.IsNullOrEmpty(lotName)
                    ? $"#{canonicalGuid}"
                    : $"{lotName} [{canonicalGuid}]";

                bool isSelected = canonicalGuid == _activeLotGuid;
                bool isMulti = Plugin.SaveService?.CurrentState?.Lots != null &&
                               Plugin.SaveService.CurrentState.Lots.TryGetValue(canonicalGuid, out var ld) &&
                               ld != null && ld.IsMultiPropertyEnabled;
                bool hasCompanies = Plugin.LotIntegrity.GetLotCompanyGuids(canonicalGuid).Count > 0;

                Color prevBg = GUI.backgroundColor;
                if (isSelected)
                    GUI.backgroundColor = new Color(0.95f, 0.72f, 0.15f, 0.96f);
                else if (isMulti)
                    GUI.backgroundColor = new Color(0.18f, 0.68f, 0.56f, 0.92f);
                else if (hasCompanies)
                    GUI.backgroundColor = new Color(0.24f, 0.52f, 0.88f, 0.92f);
                else
                    GUI.backgroundColor = new Color(0.26f, 0.28f, 0.34f, 0.88f);

                Vector2 size = _labelBadgeStyle!.CalcSize(new GUIContent(text));
                float w = size.x + 14f;
                float h = size.y + 6f;
                float x = screenPos.x - w * 0.5f;
                float y = Screen.height - screenPos.y - h * 0.5f;
                var badgeRect = new Rect(x, y, w, h);

                // Skip badges hidden behind the F8 window itself so window controls stay clean.
                if (_windowRect.Overlaps(badgeRect))
                {
                    GUI.backgroundColor = prevBg;
                    continue;
                }

                _badgeRects.Add(badgeRect);

                if (GUI.Button(badgeRect, text, _labelBadgeStyle))
                {
                    _activeLotGuid = canonicalGuid;
                    Plugin.ZoneRegistry.RefreshLot(_activeLotGuid);
                    Plugin.LotIntegrity.CaptureAndAuditLotIntegrity(_activeLotGuid);
                    SyncSelectedUnit();
                    _suppressBuildClickUntil = Time.unscaledTime + 0.25f;
                    _statusMessage = Loc.T("editor.active_lot", text);
                }

                GUI.backgroundColor = prevBg;
            }
        }

        private void DrawWorldRoomLabels()
        {
            var cam = Camera.main;
            if (cam == null)
                return;

            EnsureStyles();
            _badgeRects.Clear();
            var lotData = Plugin.SaveService.GetOrCreateLot(_activeLotGuid);
            var zones = Plugin.ZoneRegistry.GetLotWallZones(_activeLotGuid);
            int activeLayer = ZoneRegistryService.GetHighestVisibleLayer(zones);

            foreach (var zone in zones)
            {
                if (_onlyVisibleFloorLabels && zone.Layer != activeLayer)
                    continue;
                if (!_showMicroRooms && Services.ZoneRegistryService.IsMicroRoom(zone))
                    continue;

                float floorY = Services.ZoneRegistryService.GetZoneFloorWorldY(zone);
                Vector2 interiorXZ = Services.ZoneRegistryService.GetZoneInteriorPointXZ(zone);
                Vector3 worldPos = new(interiorXZ.x, floorY + 0.5f, interiorXZ.y);
                Vector3 screenPos = cam.WorldToScreenPoint(worldPos);
                if (screenPos.z <= 0f)
                    continue;

                var unit = lotData.FindUnitByZoneId(zone.InstanceID);
                string text = unit != null
                    ? $"{unit.DisplayName} [{FormatRoomCategoryBadge(unit, zone.InstanceID)}]"
                    : Loc.T("editor.badge_room_unassigned", zone.InstanceID);

                Color prevBg = GUI.backgroundColor;
                GUI.backgroundColor = unit != null ? GetRoomBadgeColor(lotData, unit, zone.InstanceID) : new Color(0.35f, 0.35f, 0.35f, 0.9f);

                Vector2 size = _labelBadgeStyle!.CalcSize(new GUIContent(text));
                float x = screenPos.x - size.x * 0.5f;
                float y = Screen.height - screenPos.y - size.y * 0.5f;
                var badgeRect = new Rect(x, y, size.x + 14f, size.y + 6f);
                _badgeRects.Add(badgeRect);

                if (GUI.Button(badgeRect, text, _labelBadgeStyle))
                {
                    ToggleZoneAssignment(lotData, zone);
                }

                GUI.backgroundColor = prevBg;
            }
        }

        private void EnsureStyles()
        {
            if (_labelBadgeStyle == null)
            {
                _labelBadgeStyle = new GUIStyle(GUI.skin.box)
                {
                    fontSize = 12,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter
                };
                _labelBadgeStyle.normal.textColor = Color.white;
            }

            if (_toastStyle == null)
            {
                _toastStyle = new GUIStyle(GUI.skin.box)
                {
                    fontSize = 14,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter
                };
                _toastStyle.normal.textColor = Color.white;
            }

            if (_sectionHeaderStyle == null)
            {
                _sectionHeaderStyle = new GUIStyle(GUI.skin.label)
                {
                    fontStyle = FontStyle.Bold
                };
                _sectionHeaderStyle.normal.textColor = Color.white;
            }

            if (_unitButtonStyle == null)
            {
                _unitButtonStyle = new GUIStyle(GUI.skin.button)
                {
                    alignment = TextAnchor.MiddleLeft,
                    richText = true,
                    wordWrap = false,
                    padding = new RectOffset(8, 8, 3, 3)
                };
            }

            if (_windowStyle == null)
            {
                _windowBgTex = new Texture2D(1, 1);
                _windowBgTex.SetPixel(0, 0, new Color(0.11f, 0.13f, 0.16f, 0.96f));
                _windowBgTex.Apply();

                _windowStyle = new GUIStyle(GUI.skin.window);
                _windowStyle.normal.background = _windowBgTex;
                _windowStyle.onNormal.background = _windowBgTex;
                _windowStyle.focused.background = _windowBgTex;
                _windowStyle.onFocused.background = _windowBgTex;
                _windowStyle.active.background = _windowBgTex;
                _windowStyle.onActive.background = _windowBgTex;
                _windowStyle.normal.textColor = Color.white;
                _windowStyle.onNormal.textColor = Color.white;
            }
        }

        private static string FormatCategory(UnitCategory category) => category switch
        {
            UnitCategory.Common => Loc.T("category.common"),
            UnitCategory.Residential => Loc.T("category.residential"),
            UnitCategory.Commercial => Loc.T("category.commercial"),
            _ => category.ToString()
        };

        private static string FormatCategoryBadge(PropertyUnit unit) => unit.Category switch
        {
            UnitCategory.Common => Loc.T(unit.CommonAccess == CommonAccessScope.Public
                ? "category.common_public"
                : "category.common_residents"),
            UnitCategory.Commercial => unit.IsOfficeOrCompany
                ? Loc.T("category.commercial_office")
                : FormatCategory(unit.Category),
            _ => FormatCategory(unit.Category)
        };

        private static string FormatRoomCategoryBadge(PropertyUnit unit, int zoneInstanceId)
        {
            if (unit.Category == UnitCategory.Commercial && unit.IsZoneStaffOnly(zoneInstanceId))
            {
                return Loc.T(unit.IsOfficeOrCompany ? "category.commercial_office_staff" : "category.commercial_staff");
            }

            return FormatCategoryBadge(unit);
        }

        private void SyncFloorHighlights()
        {
            if (!_isOpen || !_showFloorHighlights || _activeLotGuid == 0 || IsInTownView())
            {
                ClearFloorHighlights();
                return;
            }

            var zones = Plugin.ZoneRegistry.GetLotWallZones(_activeLotGuid);
            int activeLayer = ZoneRegistryService.GetHighestVisibleLayer(zones);
            var lotData = Plugin.SaveService.GetOrCreateLot(_activeLotGuid);

            string stateKey = $"{_activeLotGuid}|{_selectedUnitId ?? ""}|{_onlyVisibleFloorLabels}|{activeLayer}|{_showMicroRooms}|{zones.Count}|{lotData.Units.Count}";
            if (!_floorHighlightDirty && stateKey == _lastFloorHighlightKey && _floorHighlightRootGo != null && _floorHighlightRootGo.activeSelf)
                return;

            _floorHighlightDirty = false;
            _lastFloorHighlightKey = stateKey;
            RebuildFloorHighlights(lotData, zones, activeLayer);
        }

        private void ClearFloorHighlights()
        {
            _lastFloorHighlightKey = string.Empty;
            if (_floorHighlightRootGo != null)
            {
                _floorHighlightRootGo.SetActive(false);
            }
        }

        private void EnsureFloorHighlightObjects()
        {
            if (_floorHighlightRootGo == null)
            {
                _floorHighlightRootGo = new GameObject("ParaEstate_DebugFloorHighlights");
                DontDestroyOnLoad(_floorHighlightRootGo);
            }

            if (_floorFillMaterial == null)
            {
                var shader = Shader.Find("Hidden/Internal-Colored") ?? Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
                if (shader != null)
                {
                    _floorFillMaterial = new Material(shader);
                    _floorFillMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    _floorFillMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    _floorFillMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                    _floorFillMaterial.SetInt("_ZWrite", 0);
                    _floorFillMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
                    _floorFillMaterial.renderQueue = 3085;

                    _floorOutlineMaterial = new Material(shader);
                    _floorOutlineMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    _floorOutlineMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    _floorOutlineMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                    _floorOutlineMaterial.SetInt("_ZWrite", 0);
                    _floorOutlineMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
                    _floorOutlineMaterial.renderQueue = 3095;
                }
            }

            if (_floorFillMeshGo == null)
            {
                _floorFillMeshGo = new GameObject("FloorFillMesh", typeof(MeshFilter), typeof(MeshRenderer));
                _floorFillMeshGo.transform.SetParent(_floorHighlightRootGo.transform, false);
                _floorFillMesh = new Mesh { name = "PA_DebugFloorHighlightMesh" };
                _floorFillMeshGo.GetComponent<MeshFilter>().sharedMesh = _floorFillMesh;
                var mr = _floorFillMeshGo.GetComponent<MeshRenderer>();
                mr.sharedMaterial = _floorFillMaterial;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
        }

        private void RebuildFloorHighlights(LotMultiPropertyData lotData, List<ZoneWallObject> zones, int activeLayer)
        {
            EnsureFloorHighlightObjects();
            if (_floorHighlightRootGo == null || _floorFillMesh == null)
                return;

            _floorHighlightRootGo.SetActive(true);

            // Destroy previous perimeter LineRenderer children (keep FloorFillMesh).
            for (int i = _floorHighlightRootGo.transform.childCount - 1; i >= 0; i--)
            {
                var child = _floorHighlightRootGo.transform.GetChild(i).gameObject;
                if (child != _floorFillMeshGo)
                    Destroy(child);
            }

            var vertices = new List<Vector3>(256);
            var colors = new List<Color>(256);
            var triangles = new List<int>(512);

            for (int i = 0; i < zones.Count; i++)
            {
                var zone = zones[i];
                if (zone == null || zone.Segments == null || zone.Segments.Count < 3)
                    continue;
                if (_onlyVisibleFloorLabels && zone.Layer != activeLayer)
                    continue;
                if (!_showMicroRooms && Services.ZoneRegistryService.IsMicroRoom(zone))
                    continue;

                var poly = ExtractCleanPolygonXZ(zone);
                if (poly.Count < 3)
                    continue;

                var unit = lotData.FindUnitByZoneId(zone.InstanceID);
                bool isSelected = unit != null && unit.UnitId == _selectedUnitId;

                Color baseCol = unit != null
                    ? GetRoomBadgeColor(lotData, unit, zone.InstanceID)
                    : new Color(0.65f, 0.70f, 0.78f, 1f);

                float fillAlpha = unit == null ? 0.11f : (isSelected ? 0.42f : 0.22f);
                Color fillCol = new(baseCol.r, baseCol.g, baseCol.b, fillAlpha);

                float floorY = Services.ZoneRegistryService.GetZoneFloorWorldY(zone);
                float fillY = floorY + (isSelected ? 0.045f : 0.032f);

                var triIndices = TriangulatePolygonXZ(poly);
                if (triIndices.Count >= 3)
                {
                    int baseVert = vertices.Count;
                    for (int p = 0; p < poly.Count; p++)
                    {
                        vertices.Add(new Vector3(poly[p].x, fillY, poly[p].y));
                        colors.Add(fillCol);
                    }

                    for (int t = 0; t < triIndices.Count; t++)
                    {
                        triangles.Add(baseVert + triIndices[t]);
                    }
                }

                // Crisp perimeter border around each assigned room (stronger for selected unit).
                if (unit != null)
                {
                    Color borderCol = new(baseCol.r, baseCol.g, baseCol.b, isSelected ? 0.95f : 0.52f);
                    float borderWidth = isSelected ? 0.085f : 0.045f;
                    CreateFloorOutlineLoop(poly, fillY + 0.015f, borderCol, borderWidth);
                }
            }

            _floorFillMesh.Clear();
            if (vertices.Count >= 3 && triangles.Count >= 3)
            {
                _floorFillMesh.SetVertices(vertices);
                _floorFillMesh.SetColors(colors);
                _floorFillMesh.SetTriangles(triangles, 0);
                _floorFillMesh.RecalculateBounds();
            }
        }

        private void CreateFloorOutlineLoop(List<Vector2> poly, float y, Color color, float width)
        {
            if (_floorHighlightRootGo == null || poly.Count < 3)
                return;

            var go = new GameObject("RoomBorder", typeof(LineRenderer));
            go.transform.SetParent(_floorHighlightRootGo.transform, false);

            var lr = go.GetComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.loop = true;
            lr.positionCount = poly.Count;
            for (int i = 0; i < poly.Count; i++)
            {
                lr.SetPosition(i, new Vector3(poly[i].x, y, poly[i].y));
            }
            lr.startWidth = width;
            lr.endWidth = width;
            lr.numCornerVertices = 2;
            lr.startColor = color;
            lr.endColor = color;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            if (_floorOutlineMaterial != null)
                lr.sharedMaterial = _floorOutlineMaterial;
        }

        private static List<Vector2> ExtractCleanPolygonXZ(ZoneWallObject zone)
        {
            var pts = new List<Vector2>(zone.Segments.Count);
            for (int i = 0; i < zone.Segments.Count; i++)
            {
                var node = zone.Segments[i]?.FirstNode;
                if (node == null)
                    continue;

                Vector2 p = new(node.Position.x, node.Position.z);
                if (pts.Count == 0 || (p - pts[pts.Count - 1]).sqrMagnitude > 1e-4f)
                    pts.Add(p);
            }

            if (pts.Count > 1 && (pts[0] - pts[pts.Count - 1]).sqrMagnitude <= 1e-4f)
                pts.RemoveAt(pts.Count - 1);

            return pts;
        }

        /// <summary>
        /// Ear-clipping triangulation for arbitrary simple 2D polygons (including concave / L-shaped rooms).
        /// </summary>
        private static List<int> TriangulatePolygonXZ(List<Vector2> poly)
        {
            var result = new List<int>();
            int n = poly.Count;
            if (n < 3)
                return result;

            // Compute signed area to normalize winding to CCW.
            float signedArea = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = poly[i];
                Vector2 b = poly[(i + 1) % n];
                signedArea += (a.x * b.y - b.x * a.y);
            }

            var indices = new List<int>(n);
            if (signedArea >= 0f)
            {
                for (int i = 0; i < n; i++) indices.Add(i);
            }
            else
            {
                for (int i = n - 1; i >= 0; i--) indices.Add(i);
            }

            static float Cross(Vector2 a, Vector2 b, Vector2 c) =>
                (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);

            static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
            {
                float c1 = Cross(a, b, p);
                float c2 = Cross(b, c, p);
                float c3 = Cross(c, a, p);
                return c1 >= -1e-5f && c2 >= -1e-5f && c3 >= -1e-5f;
            }

            int guard = n * n;
            while (indices.Count > 3 && guard-- > 0)
            {
                bool earFound = false;
                int count = indices.Count;

                for (int i = 0; i < count; i++)
                {
                    int prevIdx = indices[(i - 1 + count) % count];
                    int currIdx = indices[i];
                    int nextIdx = indices[(i + 1) % count];

                    Vector2 a = poly[prevIdx];
                    Vector2 b = poly[currIdx];
                    Vector2 c = poly[nextIdx];

                    if (Cross(a, b, c) <= 1e-5f)
                        continue;

                    bool containsOther = false;
                    for (int j = 0; j < count; j++)
                    {
                        int testIdx = indices[j];
                        if (testIdx == prevIdx || testIdx == currIdx || testIdx == nextIdx)
                            continue;
                        if (PointInTriangle(poly[testIdx], a, b, c))
                        {
                            containsOther = true;
                            break;
                        }
                    }

                    if (containsOther)
                        continue;

                    result.Add(prevIdx);
                    result.Add(currIdx);
                    result.Add(nextIdx);
                    indices.RemoveAt(i);
                    earFound = true;
                    break;
                }

                if (!earFound)
                    break;
            }

            if (indices.Count == 3)
            {
                result.Add(indices[0]);
                result.Add(indices[1]);
                result.Add(indices[2]);
            }

            return result;
        }

        private static Color GetUnitColor(LotMultiPropertyData lotData, PropertyUnit unit)
        {
            return NativeUIStyles.GetUnitAccentColor(lotData, unit);
        }

        private static Color GetRoomBadgeColor(LotMultiPropertyData lotData, PropertyUnit unit, int zoneInstanceId)
        {
            if (unit.Category == UnitCategory.Commercial && unit.IsZoneStaffOnly(zoneInstanceId))
                return new Color(0.75f, 0.34f, 0.18f, 0.95f);

            return GetUnitColor(lotData, unit);
        }
    }
}
