using UnityEngine;

namespace BreakoutOutlines.Drawer
{
    public partial class LootOutlineController
    {
        private static Color HighlightColor(DrawObject target, Color itemColor, Color containerColor)
        {
            if (target.IsContainer)
            {
                return containerColor;
            }

            var loot = target.LooseLoot;
            if (loot == null)
            {
                return itemColor;
            }

            Color color = itemColor;
            if (loot.NativeQuestItem)
            {
                color = Plugin.QuestColor.Value;
            }
            else if (loot.Wishlisted)
            {
                color = Plugin.WishlistColor.Value;
            }

            color.a = itemColor.a;
            return color;
        }
    }
}
