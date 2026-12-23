using System;
using System.Collections.Generic;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace BreakoutOutlines.Drawer
{
    public partial class LootOutlineController
    {
        private readonly Il2CppSystem.Collections.Generic.List<Item> _equipmentScratch = new();

        // GetPlayerItemsNonAlloc already traverses nested equipment and attachments.
        // Reuse the native list and read each ID once to avoid duplicate managed strings.
        private void CollectEquippedIds(Player player, ICollection<string> ids)
        {
            try
            {
                var inventory = player.Profile?.Inventory;
                if (inventory == null) return;

                inventory.GetPlayerItemsNonAlloc(_equipmentScratch, EPlayerItems.Equipment);
                int count = _equipmentScratch.Count;
                for (int i = 0; i < count; i++)
                {
                    var id = _equipmentScratch[i]?.Id;
                    if (id != null) ids.Add(id);
                }
            }
            catch
            {
                // The player's inventory can disappear during spawn or teardown.
            }
            finally
            {
                // EFT appends to the list. Never carry items over to another player.
                _equipmentScratch.Clear();
            }
        }

        // True when a position is close enough to a dead body that the item
        // likely fell with the ragdoll (suppressed so it doesn't overlap the
        // body outline).
        private static bool IsOnDeadBody(Vector3 pos, List<Vector3> deadBodyPositions)
        {
            foreach (var bp in deadBodyPositions)
                if ((pos - bp).sqrMagnitude < BodyWeaponSuppressRadiusSqr)
                    return true;
            return false;
        }

        // Debug log: one line per unique item name that will be outlined.
        private void LogQueuedDiag(bool diag, LootItem li)
        {
            if (!diag || li == null || li.gameObject == null) return;
            string n = li.gameObject.name;
            if (!_loggedQueued.Add(n)) return;
            string id = "?";
            bool has = false;
            try
            {
                var it = li.Item;
                if (it != null)
                {
                    id = it.Id;
                    has = id != null && _equippedItemIds.Contains(id);
                    id ??= "null";
                }
            }
            catch
            {
                id = "<throw>";
            }

            Plugin.LogSource?.LogInfo($"[BreakoutOutline] QUEUED '{n}' id={id} equippedHas={has} equippedCount={_equippedItemIds.Count}");
        }

        private bool IsOwnedByAnyPlayer(LootItem li, out Item item)
        {
            item = null;
            // 1. Item-id match against every player's equipped inventory.
            try
            {
                item = li.Item;
                var id = item?.Id;
                if (id != null && _equippedItemIds.Contains(id))
                    return true;
            }
            catch
            {
                /* LootItem.Item can throw on some transient states */
            }

            // Live owner check
            try
            {
                var owner = item != null ? item.CurrentAddress?.GetOwnerOrNull() : null;
                if (owner is Player.PlayerInventoryController)
                    return true;
            }
            catch
            {
                // Fall back to the transform hierarchy if ownership is unavailable.
            }

            var go = li.gameObject;

            // 2. Parent chain - catches items still parented under a player /
            //    dead-body skeleton, e.g. rigid attachments.
            var t = go.transform;
            while (t != null)
            {
                if (_playerTransforms.Contains(t)) return true;
                t = t.parent;
            }

            return false;
        }

        // Compound-item detection via "Slots"/"Grids" properties (avoids a direct CompoundItem reference); cached per Type.
        private static readonly Dictionary<Type, bool> _isCompoundTypeCache = new Dictionary<Type, bool>();

        private static bool IsCompoundItemType(Type t)
        {
            if (_isCompoundTypeCache.TryGetValue(t, out bool cached)) return cached;
            bool isCompound = t.GetProperty("Slots") != null || t.GetProperty("Grids") != null;
            _isCompoundTypeCache[t] = isCompound;
            return isCompound;
        }

        private bool ContainerHasLoot(LootableContainer c)
        {
            int id = c.gameObject.GetInstanceID();
            float now = Time.realtimeSinceStartup;
            if (_containerLootCache.TryGetValue(id, out var cl) && now - cl.At < ContainerLootTtlSeconds)
                return cl.Has;

            bool has = ComputeContainerHasLoot(c);
            _containerLootCache[id] = new ContainerLoot
            {
                Has = has,
                At = now
            };
            return has;
        }

        private static bool ComputeContainerHasLoot(LootableContainer c)
        {
            try
            {
                var owner = c.ItemOwner;
                if (owner == null) return false;
                var root = owner.RootItem;
                if (root == null) return false;

                // Only NON-compound items count as real loot: compound sub-items
                // (grid wrappers, a PC's internal case slot) are structural and
                // present even in empty containers, while populated containers
                // always have at least one non-compound leaf.
                foreach (var item in root.GetAllItems())
                {
                    if (ReferenceEquals(item, root)) continue;
                    if (IsCompoundItemType(item.GetType())) continue;
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }
    }
}
