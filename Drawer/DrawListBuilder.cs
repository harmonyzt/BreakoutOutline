using EFT;
using EFT.Interactive;
using System.Diagnostics;
using UnityEngine;

namespace BreakoutOutlines.Drawer
{
    public partial class LootOutlineController
    {
        // ═══════════════════════════════════════════════════════════════════════
        // DRAW LIST BUILDER - STATE MACHINE
        // ═══════════════════════════════════════════════════════════════════════

        private void StepDrawListBuilder()
        {
            var gameWorld = _gameWorld;

            switch (_buildPhase)
            {
                case BuildPhase.Idle:
                    float sincePass = Time.realtimeSinceStartup - _lastPassStartTime;
                    if (sincePass >= PassIntervalSeconds || (sincePass >= EarlyPassMinSeconds && _cacheBuiltSincePass && _cacheQueue.Count == 0))
                    {
                        BeginPass(gameWorld);
                    }

                    break;

                case BuildPhase.Items:
                    StepItemsPhase();
                    break;
                case BuildPhase.Containers:
                    StepContainersPhase();
                    break;
                case BuildPhase.Bodies:
                    StepBodiesPhase();
                    break;
                case BuildPhase.Finalize:
                    FinalizePass();
                    break;
            }
        }

        private void BeginPass(GameWorld gameWorld)
        {
            float passStart = Time.realtimeSinceStartup;

            _lastPassStartTime = Time.realtimeSinceStartup;
            _cacheBuiltSincePass = false;

            var mainPlayer = gameWorld.MainPlayer;
            _passPlayerPos = mainPlayer.Transform.position;

            if (Plugin.OutlinesProgressiveMode.Value)
            {
                // baseline 1 meter start
                _passRange = 1f;

                float perceptionSkill = mainPlayer.Skills.Perception.Level;

                if (perceptionSkill > 5)
                {
                    _passRange = perceptionSkill * 0.5f;
                }
            }
            else
            {
                _passRange = Plugin.DetectionRange.Value;
            }

            float prefilter = _passRange + 2f;

            _passPrefilterSqr = prefilter * prefilter;
            _seenPlayers.RemoveWhere(_destroyedPlayer);

            // Fresh accumulation for this pass
            _playerTransforms.Clear();
            _equippedItemIds.Clear();
            _activeThisTick.Clear();
            _drawObjectsScratch.Clear();
            _visitedCabinets.Clear();

            // The scene root is also shared by loose loot. Track player transforms directly.
            _playerTransforms.Add(mainPlayer.transform);

            // Only loose-item ownership checks need equipment IDs.
            // Other outlines still need player transforms and corpse tracking.
            bool outlineLooseItems = Plugin.OutlineLooseItems.Value;
            if (outlineLooseItems)
            {
                if (Time.realtimeSinceStartup - _mainEquipBuiltAt >= MainEquipRefreshSeconds)
                {
                    _mainEquipIds.Clear();
                    CollectEquippedIds(mainPlayer, _mainEquipIds);
                    _mainEquipBuiltAt = Time.realtimeSinceStartup;
                }

                foreach (var id in _mainEquipIds) _equippedItemIds.Add(id);
            }
            else
            {
                // Rebuild ownership on the first pass after loose outlines are re-enabled.
                _mainEquipIds.Clear();
                _mainEquipBuiltAt = -999f;
                _corpseEquipCache.Clear();
            }

            var allPlayers = gameWorld.RegisteredPlayers;
            if (allPlayers != null)
            {
                int count = allPlayers.Count;
                for (int i = 0; i < count; i++)
                {
                    var p = allPlayers[i];
                    if (ReferenceEquals(p, mainPlayer)) continue;
                    if (p is MonoBehaviour mb && mb != null) _playerTransforms.Add(mb.transform);
                    if (p is not Player player || player == null) continue;
                    if (outlineLooseItems) CollectEquippedIds(player, _equippedItemIds);
                    _seenPlayers.Add(player);
                }
            }

            // Dead-body positions
            _deadBodyPositions.Clear();
            float corpseEquipRangeSqr = prefilter * prefilter;
            foreach (var dp in _seenPlayers)
            {
                if (dp == null || ReferenceEquals(dp, mainPlayer)) continue;
                var hc = dp.HealthController;
                if (hc != null && hc.IsAlive) continue;
                if (dp.Transform == null) continue;
                Vector3 corpsePos = dp.Transform.position;
                if (Plugin.DrawDeadBodies.Value)
                    _deadBodyPositions.Add(corpsePos);

                if ((corpsePos - _passPlayerPos).sqrMagnitude <= corpseEquipRangeSqr)
                {
                    _playerTransforms.Add(((MonoBehaviour)dp).transform);

                    int cid = dp.gameObject.GetInstanceID();
                    _activeThisTick.Add(cid);
                    if (!outlineLooseItems) continue;

                    if (!_corpseEquipCache.TryGetValue(cid, out var ce) || Time.realtimeSinceStartup - ce.BuiltAt >= CorpseEquipRefreshSeconds)
                    {
                        ce.Ids ??= new();
                        ce.Ids.Clear();
                        CollectEquippedIds(dp, ce.Ids);
                        ce.BuiltAt = Time.realtimeSinceStartup;
                        _corpseEquipCache[cid] = ce;
                    }

                    foreach (var id in ce.Ids) _equippedItemIds.Add(id);
                }
            }

            _seenSnapshot.Clear();
            _seenSnapshot.AddRange(_seenPlayers);

            // Keep a reference to the authoritative live registry; process it in bounded slices below.
            _passDiag = false;
            _lootScanCpuTicks = 0;
            _lootScanMaxSliceTicks = 0;
            _lootItemsSource = null;
            _lootItemsScanLimit = 0;
            if (outlineLooseItems)
            {
                var lootRegistry = gameWorld.LootItems;
                var registryList = lootRegistry != null ? lootRegistry._iteration : null;
                if (registryList != null && registryList.Count > 0)
                {
                    _lootItemsSource = registryList;
                    _lootItemsScanLimit = registryList.Count;
                }

                if (Plugin.DebugLogging.Value && Time.realtimeSinceStartup - _lastLootDiagTime >= 10f)
                {
                    _passDiag = true;
                    _lastLootDiagTime = Time.realtimeSinceStartup;
                }
            }

            // Container cache
            if (Plugin.OutlineContainers.Value)
            {
                if (_containerCache.Length == 0)
                {
                    _containerCache = FindObjectsOfType<LootableContainer>();
                    if (Plugin.DebugLogging.Value)
                        Plugin.LogSource?.LogInfo($"[BreakoutOutline][CONTAINER CACHE] built: count={_containerCache.Length} (active objects only)");
                }
            }

            _diagInRange = _diagOwned = _diagQueued = 0;
            _buildCursor = 0;
            _buildPhase = BuildPhase.Items;

            // Log
            LogDrawPerformance("begin-pass", passStart);
        }

        private void StepItemsPhase()
        {
            if (!Plugin.OutlineLooseItems.Value || _lootItemsSource == null || _lootItemsScanLimit == 0)
            {
                _buildCursor = 0;
                _buildPhase = BuildPhase.Containers;
                return;
            }

            int availableCount = Mathf.Min(_lootItemsScanLimit, _lootItemsSource.Count);
            if (_buildCursor >= availableCount)
            {
                _buildCursor = 0;
                _buildPhase = BuildPhase.Containers;
                return;
            }

            int end = Mathf.Min(_buildCursor + ItemsPerFrame, availableCount);
            int startCursor = _buildCursor;
            int i = startCursor;
            long sliceStartTicks = Stopwatch.GetTimestamp();
            long budgetTicks = Stopwatch.Frequency * LooseItemScanBudgetMilliseconds / 1000L;
            for (; i < end; i++)
            {
                if (i > startCursor && Stopwatch.GetTimestamp() - sliceStartTicks >= budgetTicks)
                    break;

                var li = _lootItemsSource[i];
                if (li == null || li.gameObject == null) continue;

                int instanceId = li.gameObject.GetInstanceID();
                _activeThisTick.Add(instanceId);
                if (!li.gameObject.activeInHierarchy) continue;

                float dSqr = (li.transform.position - _passPlayerPos).sqrMagnitude;
                if (dSqr > _passPrefilterSqr) continue;

                _diagInRange++;

                if (IsOwnedByAnyPlayer(li, out var item))
                {
                    _diagOwned++;
                    if (_passDiag && _loggedOwnershipRejects.Add(li.gameObject.name))
                        Plugin.LogSource?.LogInfo($"[BreakoutOutline] '{li.gameObject.name}' rejected by IsOwnedByAnyPlayer");
                    continue;
                }

                if (IsOnDeadBody(li.transform.position, _deadBodyPositions)) continue;
                _diagQueued++;
                LogQueuedDiag(_passDiag, li);
                GatherTarget(li.gameObject, _passPlayerPos, _passRange, expandToPrefabRoot: false, isContainer: false, looseItem: item);
            }

            long sliceTicks = Stopwatch.GetTimestamp() - sliceStartTicks;
            if (_passDiag)
            {
                _lootScanCpuTicks += sliceTicks;
                if (sliceTicks > _lootScanMaxSliceTicks)
                    _lootScanMaxSliceTicks = sliceTicks;
            }

            _buildCursor = i;
            if (_buildCursor >= _lootItemsScanLimit || _buildCursor >= _lootItemsSource.Count)
            {
                if (_passDiag)
                    Plugin.LogSource?.LogInfo($"[BreakoutOutline] loose-item scan: LootItem={_lootItemsScanLimit}, "
                                              + $"inRange={_diagInRange}, ownedRejected={_diagOwned}, queued={_diagQueued}, "
                                              + $"scanCpuMs={_lootScanCpuTicks * 1000.0 / Stopwatch.Frequency:F2}, "
                                              + $"maxSliceMs={_lootScanMaxSliceTicks * 1000.0 / Stopwatch.Frequency:F2}");
                _buildCursor = 0;
                _buildPhase = BuildPhase.Containers;
            }
        }

        private void StepContainersPhase()
        {
            if (!Plugin.OutlineContainers.Value || _containerCache.Length == 0)
            {
                _buildCursor = 0;
                _buildPhase = BuildPhase.Bodies;
                return;
            }

            int end = Mathf.Min(_buildCursor + ContainersPerFrame, _containerCache.Length);
            for (int i = _buildCursor; i < end; i++)
            {
                var c = _containerCache[i];
                if (c == null || c.gameObject == null)
                {
                    continue;
                }

                _activeThisTick.Add(c.gameObject.GetInstanceID());

                if ((c.transform.position - _passPlayerPos).sqrMagnitude > _passPrefilterSqr)
                {
                    continue;
                }

                var cabinet = GetFilingCabinet(c);
                if (cabinet != null)
                {
                    if (_visitedCabinets.Add(cabinet) && TryGetNearestDrawer(cabinet, out var nearest))
                    {
                        GatherTarget(cabinet.Root, _passPlayerPos, _passRange, expandToPrefabRoot: false, isContainer: true, worldPosOverride: nearest);
                    }

                    continue;
                }

                if (!CanHighlightContainer(c))
                {
                    if (Plugin.DebugLogging.Value && Plugin.HideSearchedContainers.Value
                        && ContainerHasBeenSearched(c) && _loggedSearchedSkips.Add(c.gameObject.GetInstanceID()))
                    {
                        Plugin.LogSource?.LogInfo($"[BreakoutOutline][CONTAINER SKIP] '{c.name}' id={c.gameObject.GetInstanceID()} skipped=searched");
                    }

                    continue;
                }

                GatherTarget(c.gameObject, _passPlayerPos, _passRange, expandToPrefabRoot: true, isContainer: true);
            }

            _buildCursor = end;
            if (_buildCursor >= _containerCache.Length)
            {
                _buildCursor = 0;
                _buildPhase = BuildPhase.Bodies;
            }
        }

        private void FinalizePass()
        {
            LogDuplicateRendererOwners();

            _drawSortOrigin = _passPlayerPos;
            _drawObjectsScratch.Sort(_drawSortCmp);

            int maxOutlines = Plugin.MaxOutlinedObjects.Value;
            if (maxOutlines > 0 && _drawObjectsScratch.Count > maxOutlines)
            {
                bool logTrim = Plugin.DebugLogging.Value && Time.realtimeSinceStartup - _lastTrimLogTime >= 1f;
                string trimmedInfo = string.Empty;
                if (logTrim)
                {
                    int show = Mathf.Min(5, _drawObjectsScratch.Count - maxOutlines);
                    for (int t = 0; t < show; t++)
                    {
                        var d = _drawObjectsScratch[maxOutlines + t];
                        trimmedInfo += $" {d.SourceId}(fade={d.Fade:F2})";
                    }
                }

                int trimmedCount = _drawObjectsScratch.Count - maxOutlines;
                _drawObjectsScratch.RemoveRange(maxOutlines, trimmedCount);

                if (logTrim)
                {
                    _lastTrimLogTime = Time.realtimeSinceStartup;
                    Plugin.LogSource?.LogInfo($"[BreakoutOutline][TRIM] max={maxOutlines} trimmed={trimmedCount} dropped:{trimmedInfo}");
                }
            }

            // The mask pass overwrites, so the last draw wins. Draw far to near so the nearest target owns shared pixels.
            _drawObjectsScratch.Reverse();

            _drawObjects.Clear();
            _drawObjects.AddRange(_drawObjectsScratch);
            PruneStaleCaches();
            _activeThisTick.Clear();

            _drawListDirty = true;
            _buildPhase = BuildPhase.Idle;
        }

        // Debug-only: a renderer owned by two different draw objects means one target's
        // silhouette is painted with another target's colour/fade (typically a container
        // that expanded into a shared parent and captured its neighbours' meshes).
        private void LogDuplicateRendererOwners()
        {
            if (!Plugin.DebugLogging.Value || Time.realtimeSinceStartup - _lastDuplicateLogTime < 1f)
                return;

            _lastDuplicateLogTime = Time.realtimeSinceStartup;
            _rendererDrawOwner.Clear();

            for (int di = 0; di < _drawObjectsScratch.Count; di++)
            {
                var d = _drawObjectsScratch[di];
                for (int i = 0; i < d.Entries.Length; i++)
                {
                    var e = d.Entries[i];
                    Renderer r = e.Smr != null ? (Renderer)e.Smr : e.Rend;
                    if (r == null) continue;

                    int rid = r.GetInstanceID();
                    if (_rendererDrawOwner.TryGetValue(rid, out int other))
                    {
                        if (!_loggedDuplicateRenderers.Add(rid)) continue;

                        var od = _drawObjectsScratch[other];
                        Plugin.LogSource?.LogInfo($"[BreakoutOutline][DUPLICATE] renderer='{r.gameObject.name}' rid={rid} "
                                                  + $"drawA sourceId={od.SourceId} container={od.IsContainer} body={od.IsBody} fade={od.Fade:F2} | "
                                                  + $"drawB sourceId={d.SourceId} container={d.IsContainer} body={d.IsBody} fade={d.Fade:F2}");
                    }
                    else
                    {
                        _rendererDrawOwner[rid] = di;
                    }
                }
            }
        }

        private void PruneStaleCaches()
        {
            _staleIds.Clear();
            foreach (var id in _rendererCache.Keys)
                if (!_activeThisTick.Contains(id))
                    _staleIds.Add(id);
            foreach (var id in _staleIds)
            {
                _rendererCache.Remove(id);
            }

            _staleIds.Clear();
            foreach (var id in _failRetryAt.Keys)
                if (!_activeThisTick.Contains(id))
                    _staleIds.Add(id);
            foreach (var id in _staleIds) _failRetryAt.Remove(id);

            _staleIds.Clear();
            foreach (var id in _corpseEquipCache.Keys)
                if (!_activeThisTick.Contains(id))
                    _staleIds.Add(id);
            foreach (var id in _staleIds) _corpseEquipCache.Remove(id);
        }

        private void ResetWorldState()
        {
            DetachCommandBuffer();
            _mainCam = null;
            _limitOpacityForNightVision = false;
            if (_searchController != null)
            {
                UnhookSearchController();
            }

            _searchedContainers.Clear();
            _drawObjects.Clear();
            _drawObjectsScratch.Clear();
            _rendererCache.Clear();
            _activeThisTick.Clear();
            _cacheQueue.Clear();
            _pendingCacheIds.Clear();
            _failRetryAt.Clear();
            _corpseEquipCache.Clear();
            _seenPlayers.Clear();
            _seenSnapshot.Clear();
            _deadBodyPositions.Clear();
            _containerCache = System.Array.Empty<LootableContainer>();
            _containerLootCache.Clear();
            _drawerCabinets.Clear();
            _visitedCabinets.Clear();
            _lootItemsSource = null;
            _lootItemsScanLimit = 0;
            _mainEquipIds.Clear();
            _equippedItemIds.Clear();
            _playerTransforms.Clear();
            _mainEquipBuiltAt = -999f;
            _lastLoggedFade.Clear();
            _loggedForeignCapture.Clear();
            _loggedSearchedSkips.Clear();
            _loggedDuplicateRenderers.Clear();
            _rendererDrawOwner.Clear();
            _lastTrimLogTime = -999f;
            _lastDuplicateLogTime = -999f;
            _buildPhase = BuildPhase.Idle;
            _buildCursor = 0;
        }
    }
}
