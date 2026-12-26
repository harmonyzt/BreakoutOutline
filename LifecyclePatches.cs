using System.Reflection;
using BreakoutOutlines.Drawer;
using EFT;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace BreakoutOutlines
{
    internal sealed class GameWorldStartedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            typeof(GameWorld).GetMethod(nameof(GameWorld.OnGameStarted), System.Type.EmptyTypes);

        [PatchPostfix]
        private static void Postfix(GameWorld __instance)
        {
            if (__instance == null || __instance.MainPlayer == null)
                return;

            if (__instance.GetComponent<LootOutlineController>() == null)
                __instance.gameObject.AddComponent<LootOutlineController>();
        }
    }

    internal sealed class GameWorldDisposePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            typeof(GameWorld).GetMethod(nameof(GameWorld.Dispose), System.Type.EmptyTypes);

        [PatchPrefix]
        private static void Prefix(GameWorld __instance)
        {
            if (__instance == null)
                return;

            var controller = __instance.GetComponent<LootOutlineController>();
            if (controller == null)
                return;

            controller.OnGameWorldDisposing();
            Object.Destroy(controller);
        }
    }
}
