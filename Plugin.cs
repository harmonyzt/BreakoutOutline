using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace BreakoutOutlines
{
    [BepInPlugin("com.harmonyzt.breakoutoutlines", "Breakout Outlines", "1.3.0")]
    [BepInDependency(QuestCheckmarks.AqcId, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(QuestCheckmarks.LqcId, BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public static ManualLogSource LogSource;

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> GlobalOutlineToggle;
        public static ConfigEntry<bool> OutlinesProgressiveMode;
        public static ConfigEntry<KeyboardShortcut> ToggleOutlineKey;
        public static ConfigEntry<bool> OutlineLooseItems;
        public static ConfigEntry<bool> OutlineContainers;
        public static ConfigEntry<bool> OutlineEmptyContainers;
        public static ConfigEntry<bool> DrawDeadBodies;
        public static ConfigEntry<bool> DrawDeadBodiesFullBody;
        public static ConfigEntry<bool> HideSearchedContainers;
        public static ConfigEntry<Color> ItemOutlineColor;
        public static ConfigEntry<Color> WishlistColor;
        public static ConfigEntry<Color> QuestColor;
        public static ConfigEntry<Color> ContainerOutlineColor;
        public static ConfigEntry<bool> LimitNightVisionOpacity;
        public static ConfigEntry<float> OutlineWidth;
        public static ConfigEntry<float> InteriorTint;
        public static ConfigEntry<float> InteriorShimmer;
        public static ConfigEntry<float> DetectionRange;
        public static ConfigEntry<bool> LineOfSightCheck;
        public static ConfigEntry<float> BodyDepthBias;
        public static ConfigEntry<int> MaxOutlinedObjects;
        public static ConfigEntry<bool> DebugLogging;

        // Loaded from the AssetBundle.
        public static Shader OutlineShader;
        public static Shader StencilShader;
        public static Shader DrawShader;
        public static Shader ClearShader;
        public static Shader MaskShader;
        public static Shader EdgeShader;

        private Harmony _harmony;

        private void Awake()
        {
            LogSource = Logger;

            // General settings - ordered by importance
            Enabled = Config.Bind("1. General", "Enabled", true, "Global outline toggle - switch all loot outlines on or off");
            GlobalOutlineToggle = Enabled;

            ToggleOutlineKey = Config.Bind("1. General", "Toggle Outline Key", new KeyboardShortcut(KeyCode.F7), "Keyboard shortcut for toggling all loot outlines");

            DetectionRange = Config.Bind("1. General", "Outline Range", 10f,
                new ConfigDescription("Max distance from player to show outlines (meters)", new AcceptableValueRange<float>(1f, 25f)));

            OutlineLooseItems = Config.Bind("1. General", "Outline Loose Items", true, "Highlight loose loot items lying on the ground");

            OutlineContainers = Config.Bind("1. General", "Outline Containers", true, "Highlight lootable containers (crates, bags, etc.)");

            OutlinesProgressiveMode = Config.Bind("1. General", "Skill-Based Outlines", false,
                "Your radius for outlines will be tied to your Perception skill (with formula behind it).");

            OutlineEmptyContainers = Config.Bind("1. General", "Outline Empty Containers", false, "Should we outline empty containers too?");

            HideSearchedContainers = Config.Bind("1. General", "Hide Searched Containers", true, "Stop outlining containers after they have been searched");

            DrawDeadBodies = Config.Bind("1. General", "Draw Dead Bodies", false, "Highlight dead bodies");

            DrawDeadBodiesFullBody = Config.Bind("1. General", "Draw Dead Bodies Fully", false,
                "When enabled, outline dead bodies including their equipment. When disabled, only outline the body itself without worn gear");

            // Visuals
            ItemOutlineColor = Config.Bind("2. Visuals", "Item Color", new Color(1f, 1f, 1f, 0.8f), "Loose item highlight color. Alpha controls only the outline.");

            WishlistColor = Config.Bind("2. Visuals", "Wishlist Color", new Color(0.60f, 0.80f, 1f),
                "Tint for loose items on your personal wishlist. Uses the Item Color outline alpha.");

            QuestColor = Config.Bind("2. Visuals", "Quest Color", new Color(1f, 0.72f, 0.23f),
                "Tint for loose quest items, including matches from All Quests Checkmarks or Lightweight Quest Checkmarks. Uses the Item Color outline alpha.");

            ContainerOutlineColor = Config.Bind("2. Visuals", "Container Color", new Color(1f, 1f, 1f, 0.8f), "Container highlight color. Alpha controls only the outline.");

            OutlineWidth = Config.Bind("2. Visuals", "Outline Thickness", 3f,
                new ConfigDescription("Outline thickness in pixels (distance-independent)", new AcceptableValueRange<float>(1f, 20f)));

            InteriorTint = Config.Bind("2. Visuals", "Interior Tint", 0.10f,
                new ConfigDescription("Steady fill opacity for loose items and containers, using their outline color.", new AcceptableValueRange<float>(0f, 1f)));

            InteriorShimmer = Config.Bind("2. Visuals", "Interior Shimmer", 0.12f,
                new ConfigDescription("Extra opacity at the crest of a slow moving highlight. Set to zero for a steady tint.", new AcceptableValueRange<float>(0f, 1f)));

            BodyDepthBias = Config.Bind("2. Visuals", "Body Outline Depth Bias", 0.5f,
                new ConfigDescription(
                    "Occlusion tolerance for dead-body outlines at contact surfaces (meters). Raise it if prone bodies still fragment - lower it if body outlines bleed through thin walls. Loose items and containers use a fixed tight bias",
                    new AcceptableValueRange<float>(0f, 2f)));

            // Performance
            LimitNightVisionOpacity = Config.Bind("3. Performance", "Limit Opacity With Night Vision", true,
                "While night vision is active, cap outline alpha at 0.5 and halve interior tint and shimmer opacity.");

            LineOfSightCheck = Config.Bind("3. Performance", "Line of Sight Check", true,
                "Enable to hide outlines for items, containers and bodies so outlines don't bleed through floors and walls. Turn OFF to see every outline through everything");

            MaxOutlinedObjects = Config.Bind("3. Performance", "Max Outlined Objects", 25,
                new ConfigDescription("Determines how many objects will be outlined at once - the nearest N (items, containers and bodies combined). 0 = unlimited.",
                    new AcceptableValueRange<int>(0, 200)));

            // Debug
            DebugLogging = Config.Bind("4. Debug", "Debug Logging", false, "Leave off for normal play. Never turn on unless you have to, this might cause performance issues.");

            TryLoadShaderBundle();

            _harmony = new Harmony("com.harmonyzt.breakoutoutlines.lifecycle");
            _harmony.PatchAll(typeof(Plugin).Assembly);

            bool anyPipeline = (MaskShader != null && EdgeShader != null) || (StencilShader != null && DrawShader != null && ClearShader != null) || OutlineShader != null;
            LogSource.LogInfo(anyPipeline ? "LootOutline loaded - using default shader outline pipeline." : "LootOutline loaded - no usable shaders, stopping...");
        }

        public static bool IsNightVisionActive(Player player)
        {
            if (player == null) return false;

            var nightVis = player.NightVisionObserver.Component;
            return nightVis != null && nightVis.Togglable.On;
        }

        private void TryLoadShaderBundle()
        {
            string bundlePath = Path.Combine(Path.GetDirectoryName(Info.Location), "OutlineShader");
            if (!File.Exists(bundlePath))
            {
                LogSource.LogInfo($"BreakoutOutline: bundle not found at '{bundlePath}'. The mod will not work.");
                return;
            }

            var bundle = AssetBundle.LoadFromFile(bundlePath);
            if (bundle == null)
            {
                LogSource.LogError("BreakoutOutline: AssetBundle.LoadFromFile returned null - wrong Unity version?");
                return;
            }

            if (DebugLogging.Value)
            {
                var allNames = bundle.GetAllAssetNames();
                LogSource.LogInfo($"BreakoutOutline: bundle contains {allNames.Length} asset(s):");
                foreach (var n in allNames)
                    LogSource.LogInfo($"  • {n}");
            }

            OutlineShader = bundle.LoadAsset<Shader>("OutlineShader");
            StencilShader = bundle.LoadAsset<Shader>("OutlineStencil");
            DrawShader = bundle.LoadAsset<Shader>("OutlineDraw");
            ClearShader = bundle.LoadAsset<Shader>("OutlineClear");
            MaskShader = bundle.LoadAsset<Shader>("OutlineMask");
            EdgeShader = bundle.LoadAsset<Shader>("OutlineEdge");

            // Drop any that didn't compile
            if (OutlineShader != null && !OutlineShader.isSupported) OutlineShader = null;
            if (StencilShader != null && !StencilShader.isSupported) StencilShader = null;
            if (DrawShader != null && !DrawShader.isSupported) DrawShader = null;
            if (ClearShader != null && !ClearShader.isSupported) ClearShader = null;
            if (MaskShader != null && !MaskShader.isSupported) MaskShader = null;
            if (EdgeShader != null && !EdgeShader.isSupported) EdgeShader = null;

            bool maskEdgeReady = MaskShader != null && EdgeShader != null;
            bool threePassReady = StencilShader != null && DrawShader != null && ClearShader != null;

            if (!maskEdgeReady && !threePassReady && OutlineShader == null)
            {
                LogSource.LogError("BreakoutOutline: no usable shaders in bundle. " + "Either the bundle was built with a different Unity version than EFT uses, "
                                                                                    + "or shader asset names changed. Rebuild the bundle.");
                bundle.Unload(false);
                return;
            }

            LogSource.LogInfo(maskEdgeReady ? "BreakoutOutline: Tier-2 mask+edge shader pipeline loaded (single fullscreen outline pass)." :
                threePassReady ? "BreakoutOutline: three-pass shader pipeline loaded (stencil/draw/clear)." :
                "BreakoutOutline: only legacy combined OutlineShader available - falling back.");

            bundle.Unload(false);
        }

        private void Update()
        {
            if (ToggleOutlineKey.Value.IsDown())
                GlobalOutlineToggle.Value = !GlobalOutlineToggle.Value;
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }
    }
}
