using System;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace BreakoutOutlines.Drawer
{
    public partial class LootOutlineController
    {
        // Hook onto search controller to determine what we looted or not
        public void TryHookSearchController()
        {
            try
            {
                var player = _gameWorld != null ? _gameWorld.MainPlayer : null;

                if (player == null)
                    return;

                var controller = player.SearchController;

                if (controller == null)
                    return;

                if (ReferenceEquals(_searchController, controller))
                    return;

                UnhookSearchController();

                _searchController = controller;
                _searchController.OnItemSearched += OnItemSearched;

                Plugin.LogSource?.LogInfo($"[BreakoutOutline] Hooked OnItemSearched: " + $"{controller.GetType().FullName}");
            }
            catch (Exception ex)
            {
                Plugin.LogSource?.LogError($"[BreakoutOutline] Failed to hook SearchController: {ex}");
            }
        }

        private void UnhookSearchController()
        {
            if (_searchController == null)
                return;

            try
            {
                _searchController.OnItemSearched -= OnItemSearched;
            }
            catch (Exception ex)
            {
                Plugin.LogSource?.LogError($"[BreakoutOutline] Failed to unhook SearchController: {ex}");
            }

            _searchController = null;
        }

        private void OnItemSearched(SearchableItem item)
        {
            if (item == null)
                return;

            try
            {
                var searchedId = item.Id;
                Plugin.LogSource?.LogInfo($"[BreakoutOutline] PLAYER SEARCHED: " + $"type={item.GetType().FullName}, " + $"id={searchedId}");

                var gameWorld = _gameWorld;

                if (gameWorld == null)
                    return;

                bool debug = Plugin.DebugLogging.Value;

                if (debug)
                {
                    Plugin.LogSource?.LogInfo($"[BreakoutOutline][SEARCH] containerCache={_containerCache.Length}, "
                                              + $"hideSearched={Plugin.HideSearchedContainers.Value}, searchedIds={_searchedContainers.Count}");
                }

                for (int ci = 0; ci < _containerCache.Length; ci++)
                {
                    var container = _containerCache[ci];

                    if (container == null)
                        continue;

                    var root = container.ItemOwner?.RootItem;

                    if (root == null)
                        continue;

                    // Reference match is the normal path; Id match covers cases where
                    // the searched item instance is not the same object as RootItem.
                    bool sameReference = ReferenceEquals(root, item);
                    bool sameId = !sameReference && searchedId != null
                                  && string.Equals(root.Id, searchedId, StringComparison.Ordinal);

                    if (!sameReference && !sameId)
                        continue;

                    int instanceId = container.gameObject.GetInstanceID();
                    bool firstSearch = _searchedContainers.Add(instanceId);

                    if (debug)
                    {
                        Vector3 pos = container.transform.position;
                        var mainPlayer = gameWorld.MainPlayer;
                        float distance = mainPlayer != null && mainPlayer.Transform != null
                            ? Vector3.Distance(mainPlayer.Transform.position, pos)
                            : -1f;

                        string drawer = _drawerCabinets.TryGetValue(container, out var cabinet) && cabinet != null
                            ? $" cabinetRoot='{cabinet.Root.name}' id={cabinet.Root.GetInstanceID()}"
                            : string.Empty;

                        Plugin.LogSource?.LogInfo($"[BreakoutOutline][SEARCH] matched '{container.name}' id={instanceId} "
                                                  + $"pos=({pos.x:F1},{pos.y:F1},{pos.z:F1}) playerDistance={distance:F2} "
                                                  + $"match={(sameReference ? "reference" : "id")} firstSearch={firstSearch}"
                                                  + $" active={container.gameObject.activeInHierarchy}{drawer}");
                    }

                    if (firstSearch && Plugin.HideSearchedContainers.Value)
                    {
                        int removed = RemoveSearchedContainerDraw(instanceId);

                        if (debug)
                        {
                            Plugin.LogSource?.LogInfo($"[BreakoutOutline][SEARCH] removed draws for id={instanceId}: {removed}");
                        }

                        if (_drawerCabinets.TryGetValue(container, out var cabinet) && cabinet != null && cabinet.Root != null
                            && !TryGetNearestDrawer(cabinet, out _))
                        {
                            int rootId = cabinet.Root.GetInstanceID();
                            int removedRoot = RemoveSearchedContainerDraw(rootId);

                            if (debug)
                            {
                                Plugin.LogSource?.LogInfo($"[BreakoutOutline][SEARCH] removed cabinet-root draws for id={rootId}: {removedRoot}");
                            }
                        }
                    }
                    else if (!firstSearch && debug)
                    {
                        Plugin.LogSource?.LogInfo($"[BreakoutOutline][SEARCH] id={instanceId} was already marked searched; no removal");
                    }

                    if (debug)
                        LogDrawsStillCovering(container.transform, $"container '{container.name}'");

                    return;
                }

                Plugin.LogSource?.LogInfo($"[BreakoutOutline] Searched item did not match a tracked container. " + $"containerCache={_containerCache.Length}, searchedIds={_searchedContainers.Count}");
            }
            catch (Exception ex)
            {
                Plugin.LogSource?.LogError($"[BreakoutOutline] OnItemSearched failed: {ex}");
            }
        }

        private static bool ContainerHasBeenSearched(LootableContainer c)
        {
            // This gets filled by OnItemSearched
            int instanceId = c.gameObject.GetInstanceID();
            if (_searchedContainers.Contains(instanceId))
                return true;

            // The event can be missed (outlines toggled off, late hook), so ask the game as well
            if (_searchController == null)
                return false;

            try
            {
                var root = c.ItemOwner?.RootItem?.TryCast<SearchableItem>();
                if (root == null || !_searchController.IsSearched(root))
                    return false;
            }
            catch
            {
                // Inventory can be gone during teardown
                return false;
            }

            _searchedContainers.Add(instanceId);
            return true;
        }

        // Remove drawn container after it was looted/or checked out
        private int RemoveSearchedContainerDraw(int instanceId)
        {
            int removed = 0;

            for (int i = _drawObjects.Count - 1; i >= 0; i--)
                if (_drawObjects[i].SourceId == instanceId)
                {
                    _drawObjects.RemoveAt(i);
                    removed++;
                }

            for (int i = _drawObjectsScratch.Count - 1; i >= 0; i--)
                if (_drawObjectsScratch[i].SourceId == instanceId)
                {
                    _drawObjectsScratch.RemoveAt(i);
                    removed++;
                }

            if (removed > 0)
                _drawListDirty = true;

            return removed;
        }

        // Debug-only: after a search removal, report any draw that still renders the
        // searched container's mesh (that draw becomes the stuck outline).
        private void LogDrawsStillCovering(Transform searchedRoot, string label)
        {
            if (searchedRoot == null)
                return;

            bool foundLive = false;
            LogCoveringDraws(_drawObjects, searchedRoot, "live", ref foundLive);
            LogCoveringDraws(_drawObjectsScratch, searchedRoot, "scratch", ref foundLive);

            if (!foundLive)
            {
                Plugin.LogSource?.LogInfo($"[BreakoutOutline][SEARCH] no remaining draws reference {label} (id={searchedRoot.gameObject.GetInstanceID()})");
            }
        }

        private void LogCoveringDraws(System.Collections.Generic.List<DrawObject> list, Transform searchedRoot, string listName, ref bool found)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var d = list[i];
                int hits = CountEntriesUnder(d.Entries, searchedRoot);
                if (hits == 0)
                    continue;

                found = true;
                Plugin.LogSource?.LogInfo($"[BreakoutOutline][SEARCH] {listName} draw still covers searched mesh: "
                                          + $"sourceId={d.SourceId} source='{DrawSourceName(d)}' fade={d.Fade:F2} "
                                          + $"hits={hits} container={d.IsContainer} body={d.IsBody}");
            }
        }

        private static int CountEntriesUnder(MeshEntry[] entries, Transform root)
        {
            int count = 0;

            for (int i = 0; i < entries.Length; i++)
            {
                Renderer renderer = entries[i].Smr != null ? (Renderer)entries[i].Smr : entries[i].Rend;
                if (renderer == null)
                    continue;

                Transform t = renderer.transform;
                if (t == root || t.IsChildOf(root))
                    count++;
            }

            return count;
        }

        private static string DrawSourceName(in DrawObject d)
        {
            for (int i = 0; i < d.Entries.Length; i++)
            {
                Transform source = d.Entries[i].Source;
                if (source != null)
                    return source.gameObject.name;
            }

            return "<unknown>";
        }
    }
}
