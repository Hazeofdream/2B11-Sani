using System;
using System.Text.Json;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Configuration;
using EFT;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime.InteropTypes;
using Sani.Client.Patches;
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Sani.Client
{
    [BepInPlugin("com.hazeofdream.sani", "2B11 Sani", "1.0.3")]
    [BepInDependency(FikaHeadless, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BasePlugin
    {
        /// <summary>Loads first when present, so both plugins know they are on a headless host.</summary>
        public const string FikaHeadless = "com.fika.headless";

        internal static new ManualLogSource Log;
        internal static ConfigEntry<float> Sensitivity;
        internal static ConfigEntry<float> MouseSpeed;
        internal static ConfigEntry<bool> InvertPitch;
        internal static ConfigEntry<bool> HoldToAim;
        internal static ConfigEntry<KeyboardShortcut> ZoomIn;
        internal static ConfigEntry<KeyboardShortcut> ZoomOut;
        internal static ConfigEntry<bool> TurnView;
        internal static ConfigEntry<bool> NorthUp;
        internal static ConfigEntry<bool> HoldToSetUp;
        internal static ConfigEntry<bool> QueueShots;
        internal static ConfigEntry<bool> ControlHints;
        internal static ConfigEntry<bool> WorkTimer;
        internal static ConfigEntry<ImpactMark> ImpactMark;
        internal static ConfigEntry<bool> ShowMarks;
        internal static ConfigEntry<float> MarkScale;
        internal static ConfigEntry<Color> MarkColor;
        internal static ConfigEntry<MarkFont> MarkFont;
        internal static ConfigEntry<float> Volume;

        /// <summary>A headless host shows and plays nothing, but it does decide who is on a mortar and deals the damage.</summary>
        internal static bool IsHeadless { get; private set; }

        public override void Load()
        {
            Log = base.Log;
            IsHeadless = IL2CPPChainloader.Instance.Plugins.ContainsKey(FikaHeadless);
            Sensitivity = Config.Bind("Aiming", "Sensitivity", 1f,
                new ConfigDescription("Speed of the cursor on the view from above.", new AcceptableValueRange<float>(0.1f, 5f)));
            MouseSpeed = Config.Bind("Aiming", "Mouse speed on the mortar", 1f,
                new ConfigDescription("How fast the mouse turns the mortar and raises the barrel, next to your own mouse sensitivity. " +
                    "0: the mouse only looks around.", new AcceptableValueRange<float>(0f, 5f)));
            InvertPitch = Config.Bind("Aiming", "Invert pitch", false,
                "Moving the mouse up lowers the barrel, or moves the cursor down on the view from above, and the other way round.");
            HoldToAim = Config.Bind("Aiming", "Hold to aim", true,
                "The view from above stays open while you hold the aim key. Off: press it to open the view, and again to close it.");
            ZoomIn = Config.Bind("Aiming", "Zoom in", new KeyboardShortcut(KeyCode.WheelUp),
                "Zooms in on the view from above. WheelUp and WheelDown are the mouse wheel; any other key zooms for as long as you hold it.");
            ZoomOut = Config.Bind("Aiming", "Zoom out", new KeyboardShortcut(KeyCode.WheelDown),
                "Zooms out on the view from above. WheelUp and WheelDown are the mouse wheel; any other key zooms for as long as you hold it.");
            TurnView = Config.Bind("Aiming", "Turn with mortar", true,
                "The view from above turns along with the mortar. Off: its top stays where the mortar pointed when you opened it.");
            NorthUp = Config.Bind("Aiming", "North up", false,
                "Keeps north at the top of the view from above, whatever \"Turn with mortar\" says.");
            HoldToSetUp = Config.Bind("Placing", "Hold to set up", true,
                "Hold fire while your character sets something up; letting go stops it. Off: press it once.");
            QueueShots = Config.Bind("Firing", "Queue shots", true,
                "Holding fire when the reload is over fires the next round. Off: every round takes a new press.");
            ControlHints = Config.Bind("Interface", "Control hints", true,
                "Shows the keys you can use while you carry or set something up, or man a mortar, and what the preview says about a spot.");
            WorkTimer = Config.Bind("Interface", "Set-up and pick-up timer", false,
                "Shows the message with the seconds left while you set something up or pick it up.");
            ImpactMark = Config.Bind("Interface", "Impact marker", Client.ImpactMark.Icon,
                "What the view from above shows where your rounds in the air will land. Timer: the seconds left. Icon: a cross. Off: nothing.");
            ShowMarks = Config.Bind("Mortar ping", "Show", true,
                "Shows the targets marked with a rangefinder. Off: you can still mark targets for others.");
            MarkScale = Config.Bind("Mortar ping", "Scale", 1f,
                new ConfigDescription("Size of the marker and its text.", new AcceptableValueRange<float>(0.5f, 3f)));
            MarkColor = Config.Bind("Mortar ping", "Color", Color.white,
                "Color of every marker you see, and its text. White: the color of the Fika pings of whoever marked it.");
            MarkFont = Config.Bind("Mortar ping", "Font", Client.MarkFont.Bender, "Font of the text on the marker.");
            Volume = Config.Bind("Sound", "Volume", 1f,
                new ConfigDescription("Volume of the mortar.", new AcceptableValueRange<float>(0f, 1f)));

            SaniSettings.Load();

            Il2CppInjection.RegisterAll(typeof(Plugin).Assembly, Log);
            AddComponent<SaniRunner>();

            Enable(new SetupItemPatch());
            Enable(new LootPatch());
            Enable(new DestroyLootPatch());
            Enable(new CrateWeightPatch());
            if (!IsHeadless)
            {
                Enable(new ItemMenuPatch());
                Enable(new InteractionMenuPatch());
                Enable(new EquipPatch());
                Enable(new FirstItemPatch());
                Enable(new PickUpPatch());
                Enable(new SlingPatch());
                Enable(new UnslingPatch());
                Enable(new VisualPassPatch());
                Enable(new ArmScalePatch());
                Enable(new MotionPatch());
                Enable(new CommandPatch());
                Enable(new AxesPatch());
                Enable(new FogPatch());
            }
        }

        private static void Enable(ModulePatch patch)
        {
            try
            {
                patch.Enable();
            }
            catch (Exception ex)
            {
                Log.LogError($"{patch.GetType().Name} could not be applied: {ex}");
            }
        }
    }

    public sealed class SaniRunner : MonoBehaviour
    {
        public SaniRunner(IntPtr pointer) : base(pointer)
        {
        }

        private void Update()
        {
            MortarManager.Update();
            try
            {
                Carrier.Update();
                if (Packer.IsActive)
                {
                    Packer.Update();
                }

                if (Placer.IsActive)
                {
                    Placer.Update();
                }

                if (MortarOperator.IsActive)
                {
                    MortarOperator.Update();
                }
            }
            catch (Exception ex)
            {
                LetGo(ex);
            }
        }

        private void LateUpdate()
        {
            try
            {
                if (AimView.IsActive)
                {
                    AimView.LateUpdate();
                }
            }
            catch (Exception ex)
            {
                LetGo(ex);
            }

            try
            {
                TargetMarks.LateUpdate();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError(ex);
                TargetMarks.Clear();
            }
        }

        // An error must not leave you without your controls or your own eyes.
        private static void LetGo(Exception ex)
        {
            Plugin.Log.LogError(ex);
            Packer.Stop();
            Carrier.LetGo();
            MortarOperator.Leave();
        }
    }

    /// <summary>The server's config.json, so everyone in a raid plays by the same numbers.</summary>
    internal sealed class SaniSettings
    {
        public MortarSettings Mortar { get; set; } = new();
        public ExplosionSettings Explosion { get; set; } = new();
        public ItemSettings Items { get; set; } = new();

        public static SaniSettings Current { get; private set; } = new();

        public static void Load()
        {
            try
            {
                string json = RequestHandler.GetJson("/sani/config");
                Current = JsonSerializer.Deserialize<SaniSettings>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new SaniSettings();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Could not load the config from the server, is the server mod installed? Using defaults: {ex.Message}");
            }
        }
    }

    internal sealed class MortarSettings
    {
        public float MinRange { get; set; } = 40f;
        public float MaxRange { get; set; } = 800f;
        public float ReloadSeconds { get; set; } = 4f;
        public float LoadSeconds { get; set; } = 1.5f;
        public float DispersionPercent { get; set; } = 1f;
        public float TraverseSpeed { get; set; } = 25f;
        public float ElevationSpeed { get; set; } = 8f;
        public float FlightSpeed { get; set; } = 1.5f;
        public float SetUpSeconds { get; set; } = 4f;
        public float PickUpSeconds { get; set; } = 4f;
        public float CrateSetUpSeconds { get; set; } = 1.6f;
        public float CratePickUpSeconds { get; set; } = 1.6f;
        public float CrateRange { get; set; } = 5f;
        public float MarkSeconds { get; set; } = 60f;
        public float MarkViewRange { get; set; } = 10f;
        public bool UnlimitedRounds { get; set; }
        public bool SafetyChecks { get; set; }
        public bool AllowAiming { get; set; } = true;
        public bool LightUpView { get; set; }
    }

    internal sealed class ExplosionSettings
    {
        public float FullDamageRadius { get; set; } = 3.5f;
        public float Radius { get; set; } = 18f;
        public float Damage { get; set; } = 110f;
        public int Fragments { get; set; } = 45;
        public string FragmentId { get; set; } = "66ec2aa6daf127599c0c31f1";
        public float ContusionRadius { get; set; } = 28f;
    }

    internal sealed class ItemSettings
    {
        public float CrateWeightReduction { get; set; } = 83f;
    }

    internal static class GameExtensions
    {
        public const string MortarTemplate = "6770d2b11a5a4e1f3c7b0a01";
        public const string RoundTemplate = "6770d2b11a5a4e1f3c7b0a02";
        public const string CrateTemplate = "6770d2b11a5a4e1f3c7b0a03";

        /// <summary>Casts by the game's own type; C#'s "as" only sees the type an object was declared as.</summary>
        public static T As<T>(this object value) where T : Il2CppObjectBase
        {
            return value is Il2CppObjectBase native && native.Pointer != IntPtr.Zero ? native.TryCast<T>() : null;
        }

        /// <summary>Moves someone who is standing still. The game's own speed limit only allows a crawl then.</summary>
        public static void Push(this Player player, Vector3 motion)
        {
            var controller = player.CharacterController;
            float limit = controller.SpeedLimit;
            controller.SpeedLimit = -1f;
            controller.Move(motion, Time.deltaTime);
            controller.SpeedLimit = limit;
        }

        public static bool IsMortar(this Item item) => item != null && item.TemplateId.ToString() == MortarTemplate;

        public static bool IsCrate(this Item item) => item != null && item.TemplateId.ToString() == CrateTemplate;

        public static bool IsRound(this Item item) => item != null && item.TemplateId.ToString() == RoundTemplate;
    }
}
