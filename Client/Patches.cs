using System;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InputSystem;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.Weather;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Sani.Client.Patches
{
    /// <summary>Everything that equips an item ends up here, and the game has no way to hold a mortar or a crate.</summary>
    internal sealed class EquipPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.TryProceed),
            new[] { typeof(Item), typeof(Callback<IHandsController>), typeof(bool) });

        [PatchPrefix]
        [HarmonyPriority(Priority.Low)]
        private static bool Prefix(Player __instance, Item item, Callback<IHandsController> completeCallback, bool __runOriginal)
        {
            // Another mod may have dealt with it, and asks again when it is done.
            if (!__runOriginal || !__instance.IsYourPlayer)
            {
                return true;
            }

            if (Deployable.Of(item) != null)
            {
                Carrier.TakeOut(__instance, item, completeCallback);
                return false;
            }

            Carrier.LetGo();
            return true;
        }
    }

    /// <summary>With nothing left to hold, the game takes the first thing in your slots. A mortar only comes out when you ask for it.</summary>
    internal sealed class FirstItemPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.SetFirstAvailableItem));

        [PatchPrefix]
        private static bool Prefix(Player __instance, Callback<IHandsController> completeCallback)
        {
            InventoryEquipment equipment = __instance.InventoryController.Inventory.Equipment;
            Item[] items = __instance._slotPriority.Select(slot => equipment.GetSlot(slot).ContainedItem).Where(__instance.IsItemCanBeEquipped).ToArray();
            if (items.Length == 0 || !items[0].IsMortar())
            {
                return true;
            }

            Item other = items.FirstOrDefault(item => !item.IsMortar());
            if (other != null)
            {
                __instance.TryProceed(other, completeCallback);
            }
            else
            {
                __instance.SetEmptyHands(result => Player.Call(result, completeCallback));
            }

            return false;
        }
    }

    /// <summary>Picked up, it goes on your back or your sling when there is room, like a weapon.</summary>
    internal sealed class PickUpPatch : ModulePatch
    {
        private static readonly EquipmentSlot[] Slots = { EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.FirstPrimaryWeapon };

        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InventoryExtension),
            nameof(InventoryExtension.FindSlotToPickUp), new[] { typeof(InventoryEquipment), typeof(Item) });

        [PatchPostfix]
        private static void Postfix(InventoryEquipment equipment, Item item, ref ItemAddress __result)
        {
            if (__result == null && item.IsMortar() && !IsBots(equipment))
            {
                __result = Slots.Select(slot => equipment.GetSlot(slot).FindLocationForItem(item, out _))
                    .FirstOrDefault(address => address != null);
            }
        }

        private static bool IsBots(InventoryEquipment equipment)
        {
            Player player = GamePlayerOwner.MyPlayer;
            return player != null && player.InventoryController.Inventory.Equipment.Pointer != equipment.Pointer;
        }
    }

    /// <summary>On your sling or back. This also shows it on the character in the inventory.</summary>
    internal sealed class SlingPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.CreateAndParent));

        [PatchPostfix]
        private static void Postfix(PlayerBody.SlotView __instance, PlayerBody playerBody)
        {
            if (__instance._item.IsMortar())
            {
                SlungMortar.Attach(__instance, playerBody);
            }
        }
    }

    internal sealed class UnslingPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.DestroyCurrentModel));

        [PatchPrefix]
        private static void Prefix(PlayerBody.SlotView __instance) => SlungMortar.Detach(__instance);
    }

    /// <summary>Puts your hands on it once the game has posed your body.</summary>
    internal sealed class VisualPassPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.VisualPass));

        [PatchPostfix]
        private static void Postfix(Player __instance)
        {
            if (__instance.IsYourPlayer)
            {
                HeldItems.PoseYours(__instance);
            }
        }
    }

    /// <summary>The game flattens your arms to suit the field of view, along with its own weapons. What you carry keeps its size.</summary>
    internal sealed class ArmScalePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.EnqueueLocalSceneFovPlayer));

        [PatchPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Player player)
        {
            if ((Carrier.IsOut || Packer.IsActive || MortarOperator.IsActive) && player != null && player.IsYourPlayer)
            {
                player.RibcageScaleCurrent = player.RibcageScaleCurrentTarget = 1f;
            }
        }
    }

    internal sealed class CommandPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(GamePlayerOwner), nameof(GamePlayerOwner.TranslateCommand));

        [PatchPrefix]
        private static bool Prefix(ECommand command, ref InputNode.ETranslateResult __result)
        {
            if (!TargetMarks.OnCommand(command) &&
                (!Packer.IsActive || !Packer.OnCommand(command)) &&
                (!MortarOperator.IsActive || !MortarOperator.OnCommand(command)) &&
                (!Placer.IsActive || !Placer.OnCommand(command)) &&
                (!Carrier.IsActive || !Carrier.OnCommand(command)))
            {
                return true;
            }

            __result = InputNode.ETranslateResult.BlockAll;
            return false;
        }
    }

    internal sealed class AxesPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(GamePlayerOwner), nameof(GamePlayerOwner.TranslateAxes));

        [PatchPrefix]
        private static void Prefix(Il2CppStructArray<float> axes)
        {
            if (axes == null)
            {
                return;
            }

            var move = new Vector2(axes[(int)EAxis.MoveX], axes[(int)EAxis.MoveY]);
            if (move != Vector2.zero)
            {
                Placer.OnMove();
            }

            if (Packer.IsActive)
            {
                Packer.OnMove(move);
            }
            else if (MortarOperator.IsActive)
            {
                MortarOperator.OnAxes(move, new Vector2(axes[(int)EAxis.TurnX], axes[(int)EAxis.TurnY]));
            }
            else
            {
                return;
            }

            for (int i = 0; i < axes.Length; i++)
            {
                // The key for looking around still works, unless you see the map.
                if (AimView.IsActive || (EAxis)i is EAxis.MoveX or EAxis.MoveY or EAxis.LeanX ||
                    MortarOperator.IsActive && MortarOperator.HasMouse && (EAxis)i is EAxis.TurnX or EAxis.TurnY)
                {
                    axes[i] = 0f;
                }
            }
        }

        [PatchPostfix]
        private static void Postfix()
        {
            if (Walker.IsActive)
            {
                Walker.PressKeys(GamePlayerOwner.MyPlayer);
            }
        }
    }

    /// <summary>"Deploy" in the menu of a mortar or a crate you carry.</summary>
    internal sealed class ItemMenuPatch : ModulePatch
    {
        private const string Deploy = "Deploy";
        private const string Icon = "Characteristics/Icons/Install";

        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(ItemUiContext), nameof(ItemUiContext.GetItemContextInteractions));

        [PatchPostfix]
        private static void Postfix(ContextInteractions<EItemInfoButton> __result)
        {
            if (InGameStatus.InRaid && __result.As<BaseItemContextInteractions>() is { } menu && Deployable.Of(menu.Item) != null &&
                menu.ItemContext.ViewType == EItemViewType.Inventory)
            {
                Item item = menu.Item;
                menu.AddDynamicInteraction("SANI_DEPLOY", Deploy, new Action(() => Carrier.Deploy(item)),
                    Resources.Load<Sprite>(Icon));
            }
        }
    }

    /// <summary>What you can do with a mortar that is set up, or a crate that lies around.</summary>
    internal sealed class InteractionMenuPatch : ModulePatch
    {
        private const string VanillaTake = "Take";
        private const string PickUp = "Pick up";

        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InteractionContextHelper),
            nameof(InteractionContextHelper.GetAvailableActions), new[] { typeof(GamePlayerOwner), typeof(IInteractive) });

        [PatchPostfix]
        private static void Postfix(IInteractive interactive, ref AvailableInteractionState __result)
        {
            if (MortarOperator.IsActive || Packer.IsActive)
            {
                // The panels say enough, and a prompt would take the mouse wheel from the view from above.
                __result = null;
                return;
            }

            LootItem loot = interactive.As<LootItem>();
            if (CrateManager.Find(loot) is { } crate)
            {
                ShowCrate(crate, ref __result);
                return;
            }

            DeployedMortar mortar = MortarManager.Find(loot);
            if (mortar == null)
            {
                return;
            }

            // The game only offers this when there is room for it.
            bool canTake = FindTake(__result) != null;
            bool isFree = mortar.OperatorId == "" && !mortar.IsHidden;
            __result = new AvailableInteractionState();
            Add(__result, "Use", isFree ? new Action(() => Use(mortar)) : null);
            Add(__result, PickUp, isFree && canTake ? new Action(() => Packer.Begin(mortar)) : null);
        }

        // You can also search it. When it lies on its side you just take it, as the game does.
        private static void ShowCrate(DeployedCrate crate, ref AvailableInteractionState state)
        {
            if (crate.IsHidden)
            {
                state = new AvailableInteractionState();
                Add(state, PickUp, null);
            }
            else if (crate.IsReady && FindTake(state) is { } take)
            {
                take.Name = PickUp;
                take.Action = new Action(() => Packer.Begin(crate));
            }
            else if (crate.IsReady && state != null)
            {
                Add(state, PickUp, null);
            }
        }

        private static InteractionAction FindTake(AvailableInteractionState state)
        {
            if (state?.Actions != null)
            {
                foreach (InteractionAction action in state.Actions)
                {
                    if (action.Name == VanillaTake)
                    {
                        return action;
                    }
                }
            }

            return null;
        }

        private static void Use(DeployedMortar mortar)
        {
            if (GamePlayerOwner.MyPlayer.IsInPronePose)
            {
                NotificationManager.DisplayWarningNotification("You cannot use it lying down");
                return;
            }

            MortarManager.RequestUse(mortar, true);
        }

        private static void Add(AvailableInteractionState state, string name, Il2CppSystem.Action action)
        {
            state.Actions.Add(new InteractionAction { Name = name, Action = action, Disabled = action == null });
        }
    }

    /// <summary>
    /// Steers you on your way to the muzzle and back. The game also hardly slows your sprint however much you carry:
    /// with a mortar or a crate, it slows as much as your walk does.
    /// </summary>
    internal sealed class MotionPatch : ModulePatch
    {
        // Your walk can slow to nothing.
        private const float Slowest = 0.7f;

        private static IntPtr _player;
        private static float _weight;
        private static bool _hasLoad;

        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MovementState), nameof(MovementState.ApplyMotion));

        [PatchPrefix]
        private static void Prefix(MovementState __instance, ref Vector3 motion)
        {
            bool isSprint = __instance.Name == EPlayerState.Sprint;
            if (!isSprint && !Walker.IsActive)
            {
                return;
            }

            Player player = __instance.MovementContext._player;
            if (!player.IsYourPlayer)
            {
                return;
            }

            if (Walker.IsActive)
            {
                Walker.Steer(player, ref motion);
                return;
            }

            PhysicalBase physical = player.Physical;
            float weight = physical.PreviousWeight;
            if (_player != player.Pointer || _weight != weight)
            {
                _player = player.Pointer;
                _weight = weight;
                _hasLoad = player.InventoryController.Inventory.Equipment.GetAllItems().Any(item => Deployable.Of(item) != null);
            }

            if (_hasLoad)
            {
                motion *= Mathf.Max(physical.WalkSpeedLimit, Slowest);
            }
        }
    }

    /// <summary>Runs on every machine when someone sets something up.</summary>
    internal sealed class SetupItemPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(GameWorld), nameof(GameWorld.SetupItem));

        [PatchPostfix]
        private static void Postfix(Item item, LootItem __result)
        {
            if (__result == null)
            {
                return;
            }

            if (item.IsMortar())
            {
                MortarManager.OnPlaced(__result);
            }
            else if (item.IsCrate())
            {
                HeldItems.OnPlaced(item.Id);
            }
        }
    }

    /// <summary>Every item that comes to lie in the raid passes here, whatever put it there.</summary>
    internal sealed class LootPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.GetDeclaredMethods(typeof(LootItem))
            .Single(method => method.Name == nameof(LootItem.Init) && method.GetParameters().Length > 0);

        [PatchPostfix]
        private static void Postfix(LootItem __instance, Item item)
        {
            if (item.IsCrate())
            {
                CrateManager.OnAppeared(__instance);
            }
        }
    }

    internal sealed class DestroyLootPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(GameWorld), nameof(GameWorld.DestroyLoot), new[] { typeof(IKillable) });

        [PatchPrefix]
        private static void Prefix(IKillable loot)
        {
            LootItem item = loot.As<LootItem>();
            MortarManager.OnRemoved(item);
            CrateManager.OnRemoved(item);
        }
    }

    /// <summary>Rounds weigh less while they are in a crate.</summary>
    internal sealed class CrateWeightPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.PropertyGetter(typeof(ContainerCollection), nameof(ContainerCollection.TotalWeight));

        [PatchPostfix]
        private static void Postfix(ContainerCollection __instance, ref float __result)
        {
            if (__instance.IsCrate())
            {
                __result = Mathf.Lerp(__result, __instance.Weight, SaniSettings.Current.Items.CrateWeightReduction / 100f);
            }
        }
    }

    /// <summary>From up there, fog would hide the whole map.</summary>
    internal sealed class FogPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(WeatherControllerRs), nameof(WeatherControllerRs.ControlScattering));

        [PatchPrefix]
        private static void Prefix(ref float fog)
        {
            if (AimView.IsActive)
            {
                fog = 0f;
            }
        }
    }
}
