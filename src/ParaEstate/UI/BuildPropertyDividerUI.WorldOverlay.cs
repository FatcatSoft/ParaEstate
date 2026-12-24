using System;
using System.Collections.Generic;
using System.Linq;
using ParaEstate.Models;
using ParaEstate.Services;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ParaEstate.UI
{
    public partial class BuildPropertyDividerUI
    {
        private void RebuildWorldOutlines(
            LotMultiPropertyData lotData,
            List<ZoneWallObject> allZones,
            ulong currentHh,
            bool fullOwner)
        {
            ClearWorldOutlines();
            if (!_show3dOutlines)
                return;

            EnsureOutlinesRoot();
            if (_outlinesRootGo == null)
                return;

            int activeFloor = ZoneRegistryService.GetHighestVisibleLayer(allZones);
            _lastVisibleFloorLayer = activeFloor;

            // Group outer boundary edges by (unitKey, floorLayer) so multi-room units chain into
            // seamless closed polygons with mitered corners (zero open gaps, zero overlapping alpha dots).
            var edgeGroups = new Dictionary<(string UnitKey, int FloorLayer), (PropertyUnit? Unit, float FloorY, List<BoundaryEdge> Edges)>();

            foreach (var zone in allZones)
            {
                if (_activeFloorOnly && zone.Layer != activeFloor)
                    continue;

                if (zone.Segments == null || zone.Segments.Count < 3)
                    continue;

                var ownerUnit = lotData.FindUnitByZoneId(zone.InstanceID);
                string unitKey = ownerUnit != null ? ownerUnit.UnitId : $"__unassigned_{zone.InstanceID}";
                var groupKey = (unitKey, zone.Layer);

                float floorY = ZoneRegistryService.GetZoneFloorWorldY(zone);
                float lineY = floorY + 0.06f;

                if (!edgeGroups.TryGetValue(groupKey, out var group))
                {
                    group = (ownerUnit, lineY, new List<BoundaryEdge>());
                    edgeGroups[groupKey] = group;
                }

                int segCount = zone.Segments.Count;
                for (int i = 0; i < segCount; i++)
                {
                    var zs = zone.Segments[i];
                    var nextZs = zone.Segments[(i + 1) % segCount];
                    if (zs?.FirstNode == null || nextZs?.FirstNode == null)
                        continue;

                    // Keep ONLY the outermost perimeter of each unit: skip internal walls shared by two rooms of the SAME unit.
                    if (ownerUnit != null && zs.Segment != null &&
                        Plugin.ZoneRegistry.TryGetWallSides(_activeLotGuid, zs.Segment.InstanceID, out var sides) &&
                        sides != null)
                    {
                        int? otherZoneId = sides.ZoneOnSideA == zone.InstanceID
                            ? sides.ZoneOnSideB
                            : (sides.ZoneOnSideB == zone.InstanceID ? sides.ZoneOnSideA : null);

                        if (otherZoneId.HasValue)
                        {
                            var otherUnit = lotData.FindUnitByZoneId(otherZoneId.Value);
                            if (otherUnit != null && otherUnit.UnitId == ownerUnit.UnitId)
                                continue;
                        }
                    }

                    Vector3 pA = new(zs.FirstNode.Position.x, lineY, zs.FirstNode.Position.z);
                    Vector3 pB = new(nextZs.FirstNode.Position.x, lineY, nextZs.FirstNode.Position.z);
                    Vector3 edge = pB - pA;
                    edge.y = 0f;
                    if (edge.sqrMagnitude < 1e-4f)
                        continue;

                    Vector3 dir = edge.normalized;
                    Vector3 perp = new(-dir.z, 0f, dir.x);
                    Vector3 mid = (pA + pB) * 0.5f;
                    Vector3 probePlus = mid + perp * 0.16f;
                    Vector3 probeMinus = mid - perp * 0.16f;
                    if (!ZoneRegistryService.IsPointInsideZoneXZ(zone, probePlus.x, probePlus.z) &&
                        ZoneRegistryService.IsPointInsideZoneXZ(zone, probeMinus.x, probeMinus.z))
                    {
                        perp = -perp;
                    }

                    // Island-room check: if the point just OUTSIDE this wall lies inside another room
                    // belonging to the SAME unit on the same floor, this wall is internal to the unit -> skip it!
                    if (ownerUnit != null)
                    {
                        Vector3 outsideProbe = mid - perp * 0.25f;
                        bool outsideIsSameUnit = false;
                        for (int oz = 0; oz < allZones.Count; oz++)
                        {
                            var otherZone = allZones[oz];
                            if (otherZone == null || otherZone.InstanceID == zone.InstanceID || otherZone.Layer != zone.Layer)
                                continue;

                            if (ZoneRegistryService.IsPointInsideZoneXZ(otherZone, outsideProbe.x, outsideProbe.z))
                            {
                                var otherUnit = lotData.FindUnitByZoneId(otherZone.InstanceID);
                                if (otherUnit != null && otherUnit.UnitId == ownerUnit.UnitId)
                                {
                                    outsideIsSameUnit = true;
                                    break;
                                }
                            }
                        }

                        if (outsideIsSameUnit)
                            continue;
                    }

                    group.Edges.Add(new BoundaryEdge
                    {
                        A = pA,
                        B = pB,
                        InwardNormal = perp
                    });
                }
            }

            const float inset = 0.08f;

            foreach (var kvp in edgeGroups)
            {
                var (ownerUnit, _, edges) = kvp.Value;
                if (edges.Count == 0)
                    continue;

                bool editable = ownerUnit != null && IsUnitEditableByPlayer(ownerUnit, currentHh, fullOwner);
                bool isSelected = ownerUnit != null && ownerUnit.UnitId == _selectedUnitId;

                Color lineColor = ownerUnit != null
                    ? GetUnitOutlineColor(lotData, ownerUnit, currentHh, editable)
                    : new Color(0.75f, 0.80f, 0.86f, 0.65f);

                if (ownerUnit != null && !isSelected && !string.IsNullOrEmpty(_selectedUnitId))
                    lineColor.a = 0.72f;

                float lineWidth = isSelected ? 0.105f : 0.072f;

                var chains = BuildBoundaryChains(edges);
                for (int c = 0; c < chains.Count; c++)
                {
                    var (points, isClosed) = BuildMiteredInsetPolyline(chains[c], inset);
                    if (points.Count < 2)
                        continue;

                    if (isSelected)
                    {
                        // Single seamless continuous LineRenderer per loop: zero corner gaps, zero double-alpha overlaps!
                        CreateOutlinePolyline(points, isClosed, lineColor, lineWidth, _outlineVisibleMaterial);
                        if (_outlineOccludedMaterial != null)
                        {
                            Color xrayColor = new(lineColor.r, lineColor.g, lineColor.b, 0.34f);
                            CreateOutlinePolyline(points, isClosed, xrayColor, lineWidth * 0.85f, _outlineOccludedMaterial);
                        }
                    }
                    else
                    {
                        // Single tiled LineRenderer per loop using an 8x1 procedural dash texture (0.60m dash+gap cycle).
                        CreateOutlinePolyline(
                            points,
                            isClosed,
                            lineColor,
                            lineWidth,
                            _outlineDashedMaterial ?? _outlineVisibleMaterial,
                            dashCycleMeters: _outlineDashedMaterial != null ? 0.60f : 0f);
                    }
                }
            }

            Plugin.LogVerboseInfo(
                $"[WorldOverlay] Rebuilt outlines: active={_outlineActiveCount}, pool={_outlinePool.Count}, " +
                $"dashedShader={_outlineDashedMaterial?.shader?.name ?? "none"}");
        }

        private static List<(List<BoundaryEdge> Edges, bool IsClosed)> BuildBoundaryChains(List<BoundaryEdge> edges)
        {
            var result = new List<(List<BoundaryEdge>, bool)>();
            const float snapTolSq = 0.04f * 0.04f; // 4cm vertex snap tolerance

            static bool NearXZ(Vector3 a, Vector3 b)
            {
                float dx = a.x - b.x;
                float dz = a.z - b.z;
                return (dx * dx + dz * dz) <= snapTolSq;
            }

            for (int i = 0; i < edges.Count; i++)
            {
                if (edges[i].Used)
                    continue;

                edges[i].Used = true;
                var chain = new List<BoundaryEdge> { edges[i] };

                // Extend forward from chain tail
                bool extended = true;
                while (extended)
                {
                    extended = false;
                    Vector3 tail = chain[chain.Count - 1].B;
                    if (chain.Count >= 3 && NearXZ(tail, chain[0].A))
                        break;

                    for (int j = 0; j < edges.Count; j++)
                    {
                        if (edges[j].Used)
                            continue;

                        if (NearXZ(tail, edges[j].A))
                        {
                            edges[j].Used = true;
                            chain.Add(edges[j]);
                            extended = true;
                            break;
                        }
                        if (NearXZ(tail, edges[j].B))
                        {
                            edges[j].Used = true;
                            // Flip edge orientation to maintain chain continuity (inward normal stays identical)
                            (edges[j].A, edges[j].B) = (edges[j].B, edges[j].A);
                            chain.Add(edges[j]);
                            extended = true;
                            break;
                        }
                    }
                }

                // Extend backward from chain head if not closed yet
                bool isClosed = chain.Count >= 3 && NearXZ(chain[chain.Count - 1].B, chain[0].A);
                if (!isClosed)
                {
                    bool prepended = true;
                    while (prepended)
                    {
                        prepended = false;
                        Vector3 head = chain[0].A;
                        for (int j = 0; j < edges.Count; j++)
                        {
                            if (edges[j].Used)
                                continue;

                            if (NearXZ(edges[j].B, head))
                            {
                                edges[j].Used = true;
                                chain.Insert(0, edges[j]);
                                prepended = true;
                                break;
                            }
                            if (NearXZ(edges[j].A, head))
                            {
                                edges[j].Used = true;
                                (edges[j].A, edges[j].B) = (edges[j].B, edges[j].A);
                                chain.Insert(0, edges[j]);
                                prepended = true;
                                break;
                            }
                        }
                    }

                    isClosed = chain.Count >= 3 && NearXZ(chain[chain.Count - 1].B, chain[0].A);
                }

                result.Add((chain, isClosed));
            }

            return result;
        }

        private static (List<Vector3> Points, bool IsClosed) BuildMiteredInsetPolyline(
            (List<BoundaryEdge> Edges, bool IsClosed) chainInfo,
            float inset)
        {
            var rawEdges = chainInfo.Edges;
            bool isClosed = chainInfo.IsClosed;

            // 1. Merge collinear consecutive edges (removes mid-wall T-junction joints when rooms are joined).
            var merged = new List<BoundaryEdge>(rawEdges.Count);
            for (int i = 0; i < rawEdges.Count; i++)
            {
                var cur = rawEdges[i];
                if (merged.Count > 0)
                {
                    var prev = merged[merged.Count - 1];
                    Vector3 dPrev = (prev.B - prev.A).normalized;
                    Vector3 dCur = (cur.B - cur.A).normalized;
                    if (Vector3.Dot(dPrev, dCur) > 0.998f && Vector3.Dot(prev.InwardNormal, cur.InwardNormal) > 0.95f)
                    {
                        prev.B = cur.B;
                        continue;
                    }
                }
                merged.Add(new BoundaryEdge { A = cur.A, B = cur.B, InwardNormal = cur.InwardNormal });
            }

            if (isClosed && merged.Count >= 2)
            {
                var first = merged[0];
                var last = merged[merged.Count - 1];
                Vector3 dLast = (last.B - last.A).normalized;
                Vector3 dFirst = (first.B - first.A).normalized;
                if (Vector3.Dot(dLast, dFirst) > 0.998f && Vector3.Dot(last.InwardNormal, first.InwardNormal) > 0.95f)
                {
                    first.A = last.A;
                    merged.RemoveAt(merged.Count - 1);
                }
            }

            // 2. Compute exact mitered inset vertices at every corner so corners are airtight with zero overlap.
            var points = new List<Vector3>(merged.Count + 1);
            int count = merged.Count;
            if (count == 0)
                return (points, false);

            static Vector3 ComputeMiterPoint(Vector3 vertex, Vector3 nPrev, Vector3 nNext, float insetDist)
            {
                Vector3 sum = nPrev + nNext;
                sum.y = 0f;
                if (sum.sqrMagnitude < 1e-4f)
                    return vertex + nNext * insetDist;

                Vector3 miterDir = sum.normalized;
                float denom = Vector3.Dot(miterDir, nNext);
                float miterLen = Mathf.Abs(denom) > 0.25f
                    ? Mathf.Clamp(insetDist / denom, -insetDist * 2.2f, insetDist * 2.2f)
                    : insetDist;
                return vertex + miterDir * miterLen;
            }

            if (isClosed)
            {
                for (int i = 0; i < count; i++)
                {
                    var prev = merged[(i - 1 + count) % count];
                    var cur = merged[i];
                    points.Add(ComputeMiterPoint(cur.A, prev.InwardNormal, cur.InwardNormal, inset));
                }
            }
            else
            {
                points.Add(merged[0].A + merged[0].InwardNormal * inset);
                for (int i = 1; i < count; i++)
                {
                    points.Add(ComputeMiterPoint(merged[i].A, merged[i - 1].InwardNormal, merged[i].InwardNormal, inset));
                }
                points.Add(merged[count - 1].B + merged[count - 1].InwardNormal * inset);
            }

            return (points, isClosed);
        }

        private LineRenderer? AcquireOutlineRenderer()
        {
            if (_outlinesRootGo == null)
                return null;

            while (_outlineActiveCount < _outlinePool.Count)
            {
                var existing = _outlinePool[_outlineActiveCount];
                if (existing != null)
                {
                    _outlineActiveCount++;
                    if (!existing.gameObject.activeSelf)
                        existing.gameObject.SetActive(true);
                    return existing;
                }
                _outlinePool.RemoveAt(_outlineActiveCount);
            }

            var go = new GameObject("OutlineLoop", typeof(LineRenderer));
            go.transform.SetParent(_outlinesRootGo.transform, false);

            var lr = go.GetComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            _outlinePool.Add(lr);
            _outlineActiveCount++;
            return lr;
        }

        private void CreateOutlinePolyline(
            List<Vector3> points,
            bool isClosed,
            Color color,
            float width,
            Material? material,
            float dashCycleMeters = 0f)
        {
            if (_outlinesRootGo == null || points.Count < 2)
                return;

            var lr = AcquireOutlineRenderer();
            if (lr == null)
                return;

            lr.loop = isClosed;
            lr.positionCount = points.Count;
            for (int i = 0; i < points.Count; i++)
                lr.SetPosition(i, points[i]);

            lr.startWidth = width;
            lr.endWidth = width;
            lr.numCornerVertices = 4;
            lr.numCapVertices = isClosed ? 0 : 4;
            lr.startColor = color;
            lr.endColor = color;

            if (dashCycleMeters > 0.01f)
            {
                lr.textureMode = LineTextureMode.Tile;
                lr.textureScale = new Vector2(1f / dashCycleMeters, 1f);
            }
            else
            {
                lr.textureMode = LineTextureMode.Stretch;
                lr.textureScale = Vector2.one;
            }

            if (material != null)
                lr.sharedMaterial = material;
        }

        private void EnsureOutlinesRoot()
        {
            if (_outlinesRootGo == null)
            {
                _outlinesRootGo = new GameObject("ParaEstate_UnitOutlinesRoot");
                DontDestroyOnLoad(_outlinesRootGo);
                _outlinePool.Clear();
                _outlineActiveCount = 0;
            }

            if (_outlineVisibleMaterial == null)
            {
                var internalColored = Shader.Find("Hidden/Internal-Colored");
                if (internalColored != null)
                {
                    _outlineVisibleMaterial = new Material(internalColored);
                    _outlineVisibleMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    _outlineVisibleMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    _outlineVisibleMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                    _outlineVisibleMaterial.SetInt("_ZWrite", 0);
                    _outlineVisibleMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
                    _outlineVisibleMaterial.renderQueue = 3100;

                    _outlineOccludedMaterial = new Material(internalColored);
                    _outlineOccludedMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    _outlineOccludedMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    _outlineOccludedMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                    _outlineOccludedMaterial.SetInt("_ZWrite", 0);
                    _outlineOccludedMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Greater);
                    _outlineOccludedMaterial.renderQueue = 3101;
                }
                else
                {
                    var uiShader = Shader.Find("UI/Default");
                    if (uiShader != null)
                    {
                        _outlineVisibleMaterial = new Material(uiShader);
                        _outlineVisibleMaterial.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
                        _outlineVisibleMaterial.renderQueue = 3100;

                        _outlineOccludedMaterial = new Material(uiShader);
                        _outlineOccludedMaterial.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.Greater);
                        _outlineOccludedMaterial.renderQueue = 3101;
                    }
                    else
                    {
                        var fallback = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color");
                        if (fallback != null)
                            _outlineVisibleMaterial = new Material(fallback);
                    }
                }
            }

            if (_outlineDashTexture == null)
            {
                _outlineDashTexture = new Texture2D(8, 1, TextureFormat.RGBA32, false)
                {
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Point,
                    hideFlags = HideFlags.HideAndDontSave
                };
                Color[] pixels = new Color[8];
                for (int i = 0; i < 8; i++)
                    pixels[i] = i < 5 ? Color.white : new Color(1f, 1f, 1f, 0f);
                _outlineDashTexture.SetPixels(pixels);
                _outlineDashTexture.Apply(false, true);
            }

            if (_outlineDashedMaterial == null)
            {
                var dashShader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
                if (dashShader != null)
                {
                    _outlineDashedMaterial = new Material(dashShader)
                    {
                        mainTexture = _outlineDashTexture,
                        renderQueue = 3100,
                        hideFlags = HideFlags.HideAndDontSave
                    };
                }
            }
        }

        private void ClearWorldOutlines()
        {
            for (int i = 0; i < _outlinePool.Count; i++)
            {
                var lr = _outlinePool[i];
                if (lr != null && lr.gameObject.activeSelf)
                    lr.gameObject.SetActive(false);
            }
            _outlineActiveCount = 0;
        }

        private static Color GetUnitOutlineColor(LotMultiPropertyData lotData, PropertyUnit unit, ulong currentHh, bool editable)
        {
            Color baseColor = NativeUIStyles.GetUnitAccentColor(lotData, unit);
            if (!editable && unit.OwnerHouseholdGuid != currentHh && unit.Category != UnitCategory.Common)
                return new Color(baseColor.r * 0.72f, baseColor.g * 0.72f, baseColor.b * 0.72f, 0.72f);

            return baseColor;
        }

        private void HandleFloorPickClick()
        {
            var mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame)
                return;

            Vector2 screenPos = mouse.position.ReadValue();
            if (_panelRect != null && RectTransformUtility.RectangleContainsScreenPoint(_panelRect, screenPos, null))
                return;

            if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
                return;

            var cam = Camera.main;
            if (cam == null)
                return;

            Ray ray = cam.ScreenPointToRay(new Vector3(screenPos.x, screenPos.y, 0f));
            var zones = Plugin.ZoneRegistry.GetLotWallZones(_activeLotGuid);
            int activeFloor = ZoneRegistryService.GetHighestVisibleLayer(zones);
            IEnumerable<ZoneWallObject> candidates = _activeFloorOnly
                ? zones.Where(z => z.Layer == activeFloor).OrderBy(z => z.SurfaceArea)
                : zones.Where(z => !z.InvisibleBecauseOfLayers).OrderByDescending(z => z.Layer).ThenBy(z => z.SurfaceArea);

            ZoneWallObject? picked = null;
            foreach (var zone in candidates)
            {
                float planeY = ZoneRegistryService.GetZoneFloorWorldY(zone);
                var plane = new Plane(Vector3.up, new Vector3(0f, planeY, 0f));
                if (plane.Raycast(ray, out float enter) && enter > 0f)
                {
                    Vector3 pt = ray.GetPoint(enter);
                    if (ZoneRegistryService.IsPointInsideZoneXZ(zone, pt.x, pt.z))
                    {
                        picked = zone;
                        break;
                    }
                }
            }

            if (picked == null)
                return;

            _suppressBuildClickUntil = Time.unscaledTime + 0.22f;

            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(_activeLotGuid, out var lotData) || lotData == null)
                return;

            var selectedUnit = lotData.Units.FirstOrDefault(u => u.UnitId == _selectedUnitId);
            if (selectedUnit == null)
                return;

            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            if (!Plugin.Ownership.TryToggleZoneAssignmentAsPlayer(_activeLotGuid, selectedUnit, picked, currentHh, out _feedbackMessage))
            {
                UnitEditorWindow.Instance?.ShowAccessToast(_feedbackMessage);
            }

            RebuildPanelUI();
        }

        private void EnsureValidSelectedUnit()
        {
            if (!Plugin.SaveService.CurrentState.Lots.TryGetValue(_activeLotGuid, out var lotData) || lotData == null)
            {
                _selectedUnitId = null;
                return;
            }

            ulong currentHh = HouseholdManager.Instance?.CurrentHouseholdGUID ?? 0;
            bool fullOwner = Plugin.Ownership.CanHouseholdManageFullLot(_activeLotGuid, currentHh);

            var currentSel = lotData.Units.FirstOrDefault(u => u.UnitId == _selectedUnitId);
            if (currentSel != null &&
                (IsUnitEditableByPlayer(currentSel, currentHh, fullOwner) || currentSel.OwnerHouseholdGuid == currentHh))
                return;

            var firstSelectable = lotData.Units.FirstOrDefault(u => IsUnitEditableByPlayer(u, currentHh, fullOwner))
                                  ?? lotData.Units.FirstOrDefault(u => u.OwnerHouseholdGuid == currentHh);
            _selectedUnitId = firstSelectable?.UnitId;
        }

        private static bool IsUnitEditableByPlayer(PropertyUnit unit, ulong currentHh, bool fullOwner)
        {
            if (unit.IsTownOperated())
                return false;

            if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease?.TenantHouseholdGuid != 0)
                return false;

            if (fullOwner)
                return true;

            return unit.Category != UnitCategory.Common && unit.OwnerHouseholdGuid == currentHh;
        }

        private static bool CanPlayerReassignRoom(PropertyUnit? currentRoomOwnerUnit, ulong currentHh, bool fullOwner)
        {
            if (currentRoomOwnerUnit != null)
            {
                if (currentRoomOwnerUnit.IsTownOperated())
                    return false;
                if (currentRoomOwnerUnit.Occupancy == OccupancyStatus.Rented && currentRoomOwnerUnit.Lease?.TenantHouseholdGuid != 0)
                    return false;
            }

            if (fullOwner)
                return true;

            return currentRoomOwnerUnit != null &&
                   currentRoomOwnerUnit.Category != UnitCategory.Common &&
                   currentRoomOwnerUnit.OwnerHouseholdGuid == currentHh;
        }

        private static string GetDividerUnitTag(PropertyUnit unit, ulong currentHh, bool editable)
        {
            if (unit.IsTownOperated())
                return $" [{Loc.T("lot_info.pill_town_op")}]";
            if (unit.Occupancy == OccupancyStatus.Rented && unit.Lease?.TenantHouseholdGuid != 0)
                return $" [{Loc.T("lot_info.pill_leased_out")}]";
            if (!editable && unit.Category != UnitCategory.Common)
                return $" [{Plugin.Ownership.GetHouseholdDisplayName(unit.OwnerHouseholdGuid)}]";
            if (unit.OwnerHouseholdGuid == currentHh && unit.Category != UnitCategory.Common)
                return $" [{Loc.T("lot_info.pill_yours")}]";
            return string.Empty;
        }

        private static Color GetBadgeColor(PropertyUnit? unit, ulong currentHh, bool canTouch)
        {
            if (!canTouch)
                return NativeUIStyles.RowLockedColor;
            if (unit == null)
                return NativeUIStyles.NeutralButtonColor;
            if (unit.Category == UnitCategory.Common)
                return new Color(0.38f, 0.52f, 0.28f, 0.95f);
            if (unit.Category == UnitCategory.Commercial)
                return NativeUIStyles.RentAmberColor;
            if (unit.OwnerHouseholdGuid == currentHh)
                return NativeUIStyles.BuyTealColor;
            return NativeUIStyles.PrimaryBlueColor;
        }

        private void ForceRebuildPanel()
        {
            Canvas.ForceUpdateCanvases();
            if (_panelRect != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(_panelRect);
        }
    }
}
