using System;
using System.Collections.Generic;
using EFT.Interactive;
using UnityEngine;

namespace BreakoutOutlines.Drawer
{
    public partial class LootOutlineController
    {
        private void GatherTarget(GameObject go, Vector3 playerPos, float range, bool expandToPrefabRoot, bool isContainer, bool isBody = false, Vector3? worldPosOverride = null,
            EFT.InventoryLogic.Item looseItem = null)
        {
            int id = go.GetInstanceID();
            _activeThisTick.Add(id);

            Vector3 worldPos = worldPosOverride ?? go.transform.position;
            float distanceSqr = (playerPos - worldPos).sqrMagnitude;
            if (distanceSqr > range * range) return;
            if (!_rendererCache.TryGetValue(id, out var cached))
            {
                bool blocked = _failRetryAt.TryGetValue(id, out float retryAt) && Time.realtimeSinceStartup < retryAt;
                if (!_pendingCacheIds.Contains(id) && !blocked)
                {
                    _pendingCacheIds.Add(id);
                    _cacheQueue.Enqueue(new PendingCache
                    {
                        Go = go,
                        ExpandToPrefabRoot = expandToPrefabRoot,
                        IsBody = isBody,
                        InstanceId = id,
                    });
                }

                return;
            }

            MeshEntry[] drawEntries = cached.Entries;
            Bounds drawBounds = cached.Bounds;
            if (cached.ExpandedToParent)
            {
                _expandedRendererScratch.Clear();
                Bounds nearbyBounds = default;
                bool hasNearbyBounds = false;
                bool excludedParentRenderer = false;
                float rangeSqr = range * range;
                Transform targetTransform = go.transform;

                for (int i = 0; i < cached.Entries.Length; i++)
                {
                    var entry = cached.Entries[i];
                    Renderer renderer = entry.Rend != null ? entry.Rend : entry.Smr;
                    if (renderer == null)
                    {
                        excludedParentRenderer = true;
                        continue;
                    }

                    Transform rendererTransform = renderer.transform;
                    bool belongsToTarget = rendererTransform == targetTransform || rendererTransform.IsChildOf(targetTransform);
                    if (!belongsToTarget && (renderer.bounds.ClosestPoint(playerPos) - playerPos).sqrMagnitude > rangeSqr)
                    {
                        excludedParentRenderer = true;
                        continue;
                    }

                    _expandedRendererScratch.Add(entry);
                    if (hasNearbyBounds) nearbyBounds.Encapsulate(renderer.bounds);
                    else
                    {
                        nearbyBounds = renderer.bounds;
                        hasNearbyBounds = true;
                    }
                }

                if (excludedParentRenderer)
                {
                    if (_expandedRendererScratch.Count == 0)
                        return;
                    drawEntries = _expandedRendererScratch.ToArray();
                    drawBounds = nearbyBounds;
                }
            }

            if (!isContainer)
            {
                Vector3 s = drawBounds.size;
                float largest = Mathf.Max(s.x, Mathf.Max(s.y, s.z));

                if (largest < MinItemSize) return;
            }

            float distance = Mathf.Sqrt(distanceSqr);
            float fade = Mathf.Clamp01(1f - distance / Mathf.Max(range, 0.001f));

            if (Plugin.DebugLogging.Value && isContainer && !isBody)
                TraceContainerFade(id, go, worldPos, distance, fade, drawEntries, cached.ExpandedToParent);

            var target = new DrawObject(id, drawEntries, isContainer, drawBounds, fade, isBody);
            if (looseItem != null && !isContainer && !isBody)
            {
                if (!ReferenceEquals(cached.LooseItem, looseItem))
                {
                    cached.LooseItem = looseItem;
                    cached.NativeQuestItem = looseItem.QuestItem;
                }

                var wishlist = _gameWorld.MainPlayer.Profile?.WishlistManager;
                cached.Wishlisted = wishlist != null && wishlist.IsInWishlist(looseItem.TemplateId, false, out _);
                target.LooseLoot = cached;
            }

            _drawObjectsScratch.Add(target);
        }

        private static RendererData CollectRenderers(GameObject go, bool expandToPrefabRoot, bool isBody = false)
        {
            var entries = new List<MeshEntry>();
            Bounds combined = default;
            bool hasBounds = false;

            bool includeInactive = !expandToPrefabRoot;
            Renderer[] selected = go.GetComponentsInChildren<Renderer>(includeInactive);

            var lodGroups = go.GetComponentsInChildren<LODGroup>(includeInactive);
            if (lodGroups != null && lodGroups.Length > 0)
            {
                var lod0Set = new HashSet<Renderer>();
                foreach (var lg in lodGroups)
                {
                    if (lg == null) continue;
                    var lods = lg.GetLODs();
                    if (lods == null || lods.Length == 0) continue;
                    var lod0 = lods[0].renderers;
                    if (lod0 == null) continue;
                    foreach (var r in lod0)
                        if (r != null)
                            lod0Set.Add(r);
                }

                if (lod0Set.Count > 0)
                {
                    var filtered = new List<Renderer>(selected.Length);
                    foreach (var r in selected)
                    {
                        if (r == null) continue;
                        if (lod0Set.Contains(r))
                        {
                            filtered.Add(r);
                            continue;
                        }

                        bool ownedByAnyLod = false;
                        foreach (var lg in lodGroups)
                        {
                            if (lg == null) continue;
                            var lods = lg.GetLODs();
                            if (lods == null) continue;
                            for (int i = 0; i < lods.Length && !ownedByAnyLod; i++)
                            {
                                var rs = lods[i].renderers;
                                if (rs == null) continue;
                                for (int j = 0; j < rs.Length; j++)
                                    if (ReferenceEquals(rs[j], r))
                                    {
                                        ownedByAnyLod = true;
                                        break;
                                    }
                            }

                            if (ownedByAnyLod) break;
                        }

                        if (!ownedByAnyLod) filtered.Add(r);
                    }

                    selected = filtered.ToArray();
                }
            }

            bool expandedToParent = false;
            Transform source = go.transform;
            if (expandToPrefabRoot && go.activeInHierarchy && !HasOwnDrawerMesh(go, selected))
            {
                const int MaxParentChildren = 12;
                const int MaxWalkUpLevels = 2;
                Transform p = go.transform.parent;
                for (int w = 0; w < MaxWalkUpLevels && p != null; w++)
                {
                    if (w > 0 && p.childCount > MaxParentChildren) break;
                    Renderer[] expanded = p.GetComponentsInChildren<Renderer>(false);
                    if (expanded.Length <= selected.Length) break;
                    if (expanded.Length > RootExpansionRendererCap) break;

                    expandedToParent = true;
                    selected = expanded;
                    source = p;
                    p = p.parent;
                }
            }

            // Remember renderers lived when cached
            Transform sourceRoot = source != null ? source.root : null;

            foreach (var r in selected)
            {
                if (r == null) continue;

                if (r is SkinnedMeshRenderer smr)
                {
                    if (smr.sharedMesh == null) continue;

                    Bounds b = r.bounds;
                    if (hasBounds) combined.Encapsulate(b);
                    else
                    {
                        combined = b;
                        hasBounds = true;
                    }

                    entries.Add(new MeshEntry(smr, source, sourceRoot));
                }
                else
                {
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    Bounds b = r.bounds;
                    if (hasBounds) combined.Encapsulate(b);
                    else
                    {
                        combined = b;
                        hasBounds = true;
                    }

                    entries.Add(new MeshEntry(mf.sharedMesh, r.transform, r.gameObject.layer, r, source, sourceRoot));
                }
            }

            if (entries.Count == 0)
                return new RendererData(Array.Empty<MeshEntry>(), default);

            return new RendererData(entries.ToArray(), hasBounds ? combined : new Bounds(go.transform.position, Vector3.one), isBody, expandedToParent);
        }

        // Debug-only: log a container's computed distance/fade, and flag when an
        // expanded container draw captured renderers that belong to other containers.
        private void TraceContainerFade(int id, GameObject go, Vector3 worldPos, float distance, float fade,
                                       MeshEntry[] entries, bool expandedToParent)
        {
            LootableContainer targetContainer = go.GetComponent<LootableContainer>();

            int foreignCount = 0;
            string firstForeignName = null;
            int firstForeignId = 0;
            if (expandedToParent)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    Renderer renderer = entries[i].Smr != null ? (Renderer)entries[i].Smr : entries[i].Rend;
                    if (renderer == null) continue;

                    LootableContainer owner = renderer.transform.GetComponentInParent<LootableContainer>();
                    if (owner == null) continue;

                    bool belongsToTarget = targetContainer != null
                        ? owner == targetContainer || owner.transform.IsChildOf(targetContainer.transform)
                        : owner.transform.IsChildOf(go.transform);
                    if (belongsToTarget) continue;

                    foreignCount++;
                    if (firstForeignName == null)
                    {
                        firstForeignName = owner.gameObject.name;
                        firstForeignId = owner.gameObject.GetInstanceID();
                    }
                }
            }

            bool fadeChanged = !_lastLoggedFade.TryGetValue(id, out float previous)
                               || Mathf.Abs(previous - fade) >= 0.08f;
            bool newForeignCapture = foreignCount > 0 && _loggedForeignCapture.Add($"{id}:{firstForeignId}");
            if (!fadeChanged && !newForeignCapture) return;

            _lastLoggedFade[id] = fade;

            string suspicious = distance > 3f && fade > 0.75f ? " SUSPICIOUS" : string.Empty;
            string foreign = foreignCount > 0
                ? $" foreign={foreignCount} firstForeign='{firstForeignName}' owner={firstForeignId}"
                : string.Empty;

            Plugin.LogSource?.LogInfo($"[BreakoutOutline][CONTAINER FADE] '{go.name}' id={id} " + $"pos=({worldPos.x:F1},{worldPos.y:F1},{worldPos.z:F1}) distance={distance:F2} "
                                      + $"range={_passRange:F2} fade={fade:F2} entries={entries.Length} expanded={expandedToParent}"
                                      + foreign + suspicious);
        }

        private const string DrawerTemplateId = "578f87b7245977356274f2cd";

        private static bool HasOwnDrawerMesh(GameObject target, Renderer[] renderers)
        {
            var container = target.GetComponent<LootableContainer>();
            var rootItem = container?.ItemOwner?.RootItem;
            if (rootItem == null || rootItem.TemplateId != DrawerTemplateId)
            {
                return false;
            }

            foreach (var renderer in renderers)
            {
                if (renderer is SkinnedMeshRenderer skinned && skinned.sharedMesh != null)
                {
                    return true;
                }

                if (renderer != null && renderer.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
