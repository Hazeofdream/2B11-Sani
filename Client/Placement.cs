using System;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InputSystem;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Sani.Client
{
    public enum DeployKind : byte
    {
        Mortar,
        Crate
    }

    /// <summary>Something you carry in your hands and set up, and how that goes. "Facing" is the way you look while you do.</summary>
    internal abstract class Deployable
    {
        protected const string Uneven = "The ground is too uneven";

        public static readonly Deployable Mortar = new MortarDeployable();
        public static readonly Deployable Crate = new CrateDeployable();

        public abstract DeployKind Kind { get; }

        public abstract string Name { get; }

        /// <summary>For the timer, with {0} for the seconds.</summary>
        public abstract string SetUpText { get; }

        public abstract string PackUpText { get; }

        /// <summary>An item to make models of.</summary>
        public abstract Item StandIn { get; }

        /// <summary>How long setting it up and packing it up take at normal speed.</summary>
        public abstract float WorkSeconds { get; }

        /// <summary>How long you take to look at it, how far down you look and how far you crouch.</summary>
        public abstract (float Seconds, float Pitch, float PoseLevel) Stoop { get; }

        /// <summary>Where you walk to before you pack it up, and how far to the side you get past it.</summary>
        public abstract (Vector3 Point, float Aside) Approach { get; }

        public static Deployable Of(Item item) => item.IsMortar() ? Mortar : item.IsCrate() ? Crate : null;

        public static Deployable Of(DeployKind kind) => kind == DeployKind.Crate ? Crate : Mortar;

        public virtual float GetWorkSpeed(bool isPacking) => 1f;

        /// <returns>Where you should be standing by when, in seconds at normal speed.</returns>
        public abstract (Vector3 Point, float Time) GetStep(float time, bool isPacking);

        /// <returns>What is wrong with a spot, or null.</returns>
        public abstract string GetProblem(RaycastHit ground, Quaternion facing);

        /// <summary>What it says while you pick a good spot.</summary>
        public abstract string GetAdvice(Vector3 spot);

        /// <summary>How the item itself is turned when it stands there.</summary>
        public abstract Quaternion GetRotation(Vector3 spot, Quaternion facing);

        public abstract HeldItem CreateHeld(Player player);
    }

    internal sealed class MortarDeployable : Deployable
    {
        private const float MaxSlope = 20f;
        private const float MaxStep = 0.3f;
        private const float SkyHeight = 200f;

        // Where you stand to unfold it, and where after pushing it over onto its feet.
        private static readonly Vector3 WorkPoint = new(-0.36f, 0f, -0.7f);
        private static readonly Vector3 PushPoint = new(-0.3f, 0f, -0.42f);
        private const float StepSeconds = 0.6f;

        public override DeployKind Kind => DeployKind.Mortar;
        public override string Name => "mortar";
        public override string SetUpText => "Setting up the mortar {0:F1}";
        public override string PackUpText => "Packing up the mortar {0:F1}";
        public override Item StandIn => SaniAssets.Mortar;
        public override float WorkSeconds => HeldMortar.SetUpSeconds;
        public override (float, float, float) Stoop => (0.6f, 38f, 0.5f);
        public override (Vector3, float) Approach => (new Vector3(-0.4f, 0f, -0.8f), 1.2f);

        public override float GetWorkSpeed(bool isPacking)
        {
            MortarSettings settings = SaniSettings.Current.Mortar;
            return WorkSeconds / (isPacking ? settings.PickUpSeconds : settings.SetUpSeconds);
        }

        public override (Vector3, float) GetStep(float time, bool isPacking)
        {
            if (isPacking)
            {
                return time < WorkSeconds - HeldMortar.PushEnd
                    ? (PushPoint, StepSeconds)
                    : (WorkPoint, WorkSeconds - HeldMortar.PushStart);
            }

            return time < HeldMortar.PushStart ? (WorkPoint, StepSeconds) : (PushPoint, HeldMortar.PushEnd);
        }

        public override string GetProblem(RaycastHit ground, Quaternion facing)
        {
            Vector3 position = ground.point;
            Vector3 level = facing * Vector3.forward;
            if (Vector3.Angle(ground.normal, Vector3.up) > MaxSlope)
            {
                return Uneven;
            }

            if (Physics.CheckCapsule(position + Vector3.up * 0.6f, position + level * 1.4f + Vector3.up * 1.4f, 0.4f,
                    LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
            {
                return "There is not enough room";
            }

            if (CrateManager.IsNear(position, CrateDeployable.MinDistance))
            {
                return "It is too close to an ammo crate";
            }

            if (!DeployedMortar.TryGetGround(position + level * 1.6f, out RaycastHit feet) ||
                Mathf.Abs(feet.point.y - position.y) > MaxStep)
            {
                return Uneven;
            }

            Vector3 muzzle = position + facing * MortarRig.GetMuzzle(MortarRig.RestElevation);
            if (Physics.Raycast(muzzle, Vector3.up, SkyHeight, LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore) ||
                Physics.Raycast(muzzle, facing * MortarRig.GetBore(MortarRig.RestElevation), SkyHeight,
                    LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
            {
                return "It needs open sky";
            }

            return null;
        }

        public override string GetAdvice(Vector3 spot) => "Set up the mortar here";

        public override Quaternion GetRotation(Vector3 spot, Quaternion facing) => facing;

        public override HeldItem CreateHeld(Player player) => new HeldMortar(player);
    }

    internal sealed class CrateDeployable : Deployable
    {
        /// <summary>Between a crate and a mortar, so that the mortar and whoever is on it can still turn around.</summary>
        public const float MinDistance = 2.1f;

        /// <summary>The long side lies across your view, with the lid opening away from you.</summary>
        public const float Turn = -90f;

        private const float MaxSlope = 15f;
        private const float MaxGap = 0.12f;
        private const float StepSeconds = 0.5f;
        private static readonly Vector3 WorkPoint = new(0f, 0f, -0.5f);

        public override DeployKind Kind => DeployKind.Crate;
        public override string Name => "crate";
        public override string SetUpText => "Putting down the crate {0:F1}";
        public override string PackUpText => "Picking up the crate {0:F1}";
        public override Item StandIn => SaniAssets.Crate;
        public override float WorkSeconds => HeldCrate.SetUpSeconds;
        public override (float, float, float) Stoop => (0.4f, 42f, 0f);
        public override (Vector3, float) Approach => (new Vector3(0f, 0f, -0.65f), 0.95f);

        public override (Vector3, float) GetStep(float time, bool isPacking) => (WorkPoint, StepSeconds);

        public override string GetProblem(RaycastHit ground, Quaternion facing)
        {
            if (Vector3.Angle(ground.normal, Vector3.up) > MaxSlope)
            {
                return Uneven;
            }

            Quaternion rotation = GetRotation(ground.point, facing);
            Vector3 half = CrateModel.Size / 2f;
            foreach (float x in new[] { -half.x, half.x })
            {
                foreach (float z in new[] { -half.z, half.z })
                {
                    Vector3 corner = ground.point + rotation * new Vector3(x, 0f, z);
                    if (!DeployedMortar.TryGetGround(corner, out RaycastHit below) || Mathf.Abs(below.point.y - corner.y) > MaxGap)
                    {
                        return Uneven;
                    }
                }
            }

            // Clear of what the ground itself does under it.
            Vector3 middle = ground.point + rotation * Vector3.up * (half.y + MaxGap);
            if (Physics.CheckBox(middle, half, rotation, LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
            {
                return "There is not enough room";
            }

            if (SolidBody.IsInBox(middle, half, rotation))
            {
                return "There is a crate already";
            }

            return MortarManager.FindNear(ground.point, MinDistance) != null ? "It is too close to the mortar" : null;
        }

        public override string GetAdvice(Vector3 spot)
        {
            float range = SaniSettings.Current.Mortar.CrateRange;
            return MortarManager.FindNear(spot, range) != null
                ? "Put the crate down here to supply the mortar"
                : $"Put the crate down here (no mortar within {range:0.#} m)";
        }

        public override Quaternion GetRotation(Vector3 spot, Quaternion facing)
        {
            Vector3 normal = DeployedMortar.TryGetGround(spot, out RaycastHit ground) ? ground.normal : Vector3.up;
            return Quaternion.FromToRotation(Vector3.up, normal) * facing * Quaternion.Euler(0f, Turn, 0f);
        }

        public override HeldItem CreateHeld(Player player) => new HeldCrate(player);
    }

    /// <summary>You, while you have a mortar or a crate in your hands. To the game your hands are empty then.</summary>
    internal static class Carrier
    {
        private const float HandsTimeout = 6f;
        private const float StowSeconds = 0.3f;

        private static bool _placesNext;
        private static float _askedAt;
        private static float _armAt = float.PositiveInfinity;

        /// <summary>What you hold or are about to hold.</summary>
        public static Item Item { get; private set; }

        public static bool IsActive => Item != null;

        public static bool IsOut { get; private set; }

        /// <summary>"Deploy" in the menu of an item.</summary>
        public static void Deploy(Item item)
        {
            Placer.CloseInventory();
            TakeOut(GamePlayerOwner.MyPlayer, item, null);
        }

        /// <summary>Goes on to picking a spot as soon as it is out.</summary>
        public static void TakeOut(Player player, Item item, Callback<IHandsController> callback)
        {
            if (IsOut && Item?.Id == item.Id)
            {
                if (!Placer.IsActive)
                {
                    Placer.Begin();
                }

                callback?.Invoke(new Result<IHandsController>(player.HandsController));
                return;
            }

            if (player.IsInPronePose)
            {
                NotificationManager.DisplayWarningNotification($"Stand up to take the {Deployable.Of(item).Name} in your hands");
                callback?.Invoke(new Result<IHandsController>(null, "It can not be held while prone"));
                return;
            }

            Packer.Stop();
            LetGo();
            MortarOperator.Leave();
            Item = item;
            _askedAt = Time.time;
            player.SetEmptyHands(result =>
            {
                if (Item == item)
                {
                    IsOut = result.Succeed;
                    if (IsOut)
                    {
                        Keep(player, item);
                    }
                    else
                    {
                        Item = null;
                    }
                }

                Player.Call(result, callback);
            });
        }

        /// <summary>It is in your hands already.</summary>
        public static void Keep(Player player, Item item)
        {
            Item = item;
            IsOut = true;
            _placesNext = true;
            HeldItems.Hold(new HoldState { PlayerId = player.ProfileId, ItemId = item.Id, Kind = Deployable.Of(item).Kind });
        }

        /// <summary>Your weapon comes next.</summary>
        public static void PutAway()
        {
            LetGo();
            _armAt = Time.time + StowSeconds;
        }

        /// <summary>Something else comes into your hands, or nothing does.</summary>
        public static void LetGo()
        {
            _armAt = float.PositiveInfinity;
            if (Item == null)
            {
                return;
            }

            Placer.Cancel();
            SaniHud.Hide();
            Item = null;
            if (IsOut)
            {
                IsOut = false;
                if (GamePlayerOwner.MyPlayer is { } player && player != null)
                {
                    HeldItems.Hold(new HoldState { PlayerId = player.ProfileId, ItemId = "" });
                }
            }
        }

        /// <returns>True when the command was for what you hold.</returns>
        public static bool OnCommand(ECommand command)
        {
            switch (command)
            {
                case ECommand.ToggleShooting when IsOut:
                    Placer.Begin();
                    return true;
                case ECommand.ToggleAlternativeShooting or ECommand.PressAlternativeShooting:
                    return true;
                case ECommand.ToggleProne:
                    PutAway();
                    return false;
                default:
                    return false;
            }
        }

        public static void Update()
        {
            Player player = GamePlayerOwner.MyPlayer;
            if (player == null || !player.HealthController.IsAlive)
            {
                LetGo();
                return;
            }

            bool hasEmptyHands = player.HandsController.As<Player.EmptyHandsController>() != null;
            if (Time.time >= _armAt && (hasEmptyHands || Time.time > _armAt + HandsTimeout))
            {
                _armAt = float.PositiveInfinity;
                if (hasEmptyHands && !MortarOperator.IsActive)
                {
                    player.TrySetLastEquippedWeapon();
                }
            }

            if (Item == null)
            {
                return;
            }

            if ((IsOut ? !hasEmptyHands : Time.time > _askedAt + HandsTimeout) || IsInVehicle(player))
            {
                LetGo();
            }
            else if (!IsCarried(player) || player.IsInPronePose)
            {
                PutAway();
            }
            else if (IsOut && _placesNext)
            {
                _placesNext = false;
                Placer.Begin();
            }
            else if (IsOut && !Placer.IsActive)
            {
                SaniHud.ShowCarrying();
            }
        }

        private static bool IsInVehicle(Player player) =>
            player.BtrState is EPlayerBtrState.GoIn or EPlayerBtrState.Inside or EPlayerBtrState.GoOut;

        private static bool IsCarried(Player player)
        {
            return Item.Owner.As<InventoryController>() is { } owner && owner.Pointer == player.InventoryController.Pointer;
        }
    }

    /// <summary>Picking a spot for what is in your hands, and setting it up there.</summary>
    internal static class Placer
    {
        // The game removes what is set up after this many seconds.
        private const float Forever = 1000000f;

        private const float MinDistance = 0.6f;
        private const float MaxDistance = 1.6f;
        private const float MaxStep = 0.6f;

        private static GameObject _ghost;
        private static PreviewMaterialSetter _paint;
        private static string _problem;
        private static bool _isPlanting;
        private static bool _isPlanted;
        private static bool _isLetGo;
        private static Vector3 _spot;
        private static Quaternion _facing;

        public static bool IsActive => _paint != null;

        private static Deployable Kind => Deployable.Of(Carrier.Item);

        public static void Begin()
        {
            Cancel();
            _ghost = SaniAssets.CreateModel(Kind.StandIn);
            _paint = _ghost.AddComponent<PreviewMaterialSetter>();
        }

        /// <summary>It stays in your hands.</summary>
        public static void Cancel()
        {
            if (!IsActive)
            {
                return;
            }

            _isPlanting = false;
            _isPlanted = false;
            Object.DestroyImmediate(_paint);
            _paint = null;
            SaniAssets.Release(_ghost);
            _ghost = null;
            SaniHud.Hide();
        }

        public static void CloseInventory() => DeployWork.GetOwner().CloseInventoryIfOpen();

        /// <returns>True when the command was for placing it.</returns>
        public static bool OnCommand(ECommand command)
        {
            if (command is ECommand.ToggleAlternativeShooting or ECommand.PressAlternativeShooting ||
                _isPlanting && command == ECommand.EndAlternativeShooting)
            {
                return true;
            }

            if (_isPlanting)
            {
                if (command is ECommand.ToggleShooting or ECommand.EndShooting)
                {
                    _isLetGo = command == ECommand.EndShooting && Plugin.HoldToSetUp.Value;
                    return true;
                }

                // Anything else makes you stop, as with everything else you plant.
                DeployWork.Stop();
                if (command == ECommand.Escape)
                {
                    return true;
                }
            }

            switch (command)
            {
                case ECommand.ToggleShooting:
                    Confirm();
                    return true;
                case ECommand.Escape:
                    Cancel();
                    return true;
                case ECommand.ToggleInventory:
                    Cancel();
                    return false;
                default:
                    return false;
            }
        }

        /// <summary>Walking off makes you stop too. The game itself ignores it while you plant something.</summary>
        public static void OnMove()
        {
            if (_isPlanting)
            {
                DeployWork.Stop();
            }
        }

        public static void Update()
        {
            Player player = GamePlayerOwner.MyPlayer;
            if (_isPlanted)
            {
                _isPlanted = false;
                Place(player);
            }
            else if (_isPlanting && _isLetGo)
            {
                DeployWork.Stop();
            }
            else if (_isPlanting)
            {
                DeployWork.Update(player);
            }
            else
            {
                _problem = FindSpot(player);
                _paint.SetAvailable(_problem == null);
                SaniHud.ShowPlacing(_problem ?? Kind.GetAdvice(_spot), _problem == null);
            }
        }

        /// <summary>Moves the preview to where you look.</summary>
        /// <returns>What is wrong with that spot, or null.</returns>
        private static string FindSpot(Player player)
        {
            Transform eyes = player.CameraPosition;
            Vector3 look = eyes.forward;
            Vector3 level = Vector3.ProjectOnPlane(look, Vector3.up).normalized;
            float distance = Physics.Raycast(eyes.position, look, out RaycastHit hit, 10f,
                LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore)
                ? Vector3.Dot(hit.point - player.Position, level)
                : MaxDistance;
            Vector3 above = player.Position + level * Mathf.Clamp(distance, MinDistance, MaxDistance) + Vector3.up * 1.5f;
            Quaternion rotation = Quaternion.LookRotation(level);
            bool hasGround = Physics.Raycast(above, Vector3.down, out RaycastHit ground, 4f,
                LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore);
            Vector3 position = hasGround ? ground.point : above + Vector3.down * 1.5f;
            _spot = position;
            _facing = rotation;
            _ghost.transform.SetPositionAndRotation(position, Kind.GetRotation(position, rotation));
            return hasGround && Mathf.Abs(position.y - player.Position.y) <= MaxStep
                ? Kind.GetProblem(ground, rotation)
                : "The ground is too uneven";
        }

        private static void Confirm()
        {
            if (_problem != null)
            {
                NotificationManager.DisplayWarningNotification(_problem);
                return;
            }

            Player player = GamePlayerOwner.MyPlayer;
            if (player.CurrentState.As<IdlePlayerState>() == null)
            {
                NotificationManager.DisplayWarningNotification($"Stand still to set up the {Kind.Name}");
                return;
            }

            _isPlanting = true;
            _isLetGo = false;
            _ghost.SetActive(false);
            SaniHud.Hide();
            ShowHands(player, true);

            GameObject ghost = _ghost;
            DeployWork.Begin(player, Kind, _spot, _facing, false, isDone =>
            {
                if (_ghost != ghost)
                {
                    return;
                }

                _isPlanting = false;
                _isPlanted = isDone;
                if (!isDone)
                {
                    ghost.SetActive(true);
                    ShowHands(player, false);
                }
            });
        }

        private static void Place(Player player)
        {
            string name = Kind.Name;
            player.InventoryController.SetupItem(Carrier.Item, "", _spot, Kind.GetRotation(_spot, _facing), Forever, new Action<IResult>(result =>
            {
                if (!result.Succeed)
                {
                    Plugin.Log.LogError($"Could not set up the {name}: {result.Error}");
                    if (Carrier.IsActive)
                    {
                        ShowHands(player, false);
                    }
                }
            }));
            Cancel();
        }

        private static void ShowHands(Player player, bool isPlanting)
        {
            HeldItems.Hold(new HoldState
            {
                PlayerId = player.ProfileId,
                ItemId = Carrier.Item.Id,
                Kind = Kind.Kind,
                Action = isPlanting ? HoldAction.SetUp : HoldAction.Carry,
                Spot = _spot,
                Yaw = _facing.eulerAngles.y
            });
        }
    }

    /// <summary>You, while you pick up something that is set up: the set-up in reverse.</summary>
    internal static class Packer
    {
        private const float WalkSpeed = 2.5f;
        private const float WalkSeconds = 3f;
        private const float TurnSpeed = 360f;
        private const float HandsTimeout = 6f;
        private const float TakeTimeout = 5f;

        private enum Stage
        {
            Walking,
            Working,
            Taking
        }

        private static Deployed _deployed;
        private static float _facing;
        private static Stage _stage;
        private static float _since;
        private static bool _isPacked;
        private static bool _hasStoodStill;

        public static bool IsActive => _deployed != null;

        public static void Begin(Deployed deployed)
        {
            Player player = GamePlayerOwner.MyPlayer;
            if (player.IsInPronePose)
            {
                NotificationManager.DisplayWarningNotification($"Stand up to pick up the {deployed.Kind.Name}");
                return;
            }

            Carrier.LetGo();
            _deployed = deployed;
            _facing = deployed.GetFacing(player.Position);
            _stage = Stage.Walking;
            _since = Time.time;
            _isPacked = false;
            _hasStoodStill = false;
            player.MovementContext.EnableSprint(false);
            player.SetEmptyHands(null);
            player.UpdateInteractionCast();
        }

        public static void Stop()
        {
            if (_deployed == null)
            {
                return;
            }

            if (_stage == Stage.Working && GamePlayerOwner.MyPlayer is { } player && player != null && player.HealthController.IsAlive)
            {
                DeployWork.Stop();
            }

            End();
        }

        /// <returns>True when the command was for this.</returns>
        public static bool OnCommand(ECommand command)
        {
            // Letting go of a key stops nothing, but the game would take it as a reason to stop working.
            if (command.ToString().StartsWith("End"))
            {
                return _stage == Stage.Working && command is ECommand.EndInteracting or ECommand.EndShooting;
            }

            if (_stage == Stage.Taking)
            {
                return false;
            }

            Stop();
            return command is ECommand.BeginInteracting or ECommand.Escape;
        }

        /// <summary>Walking off makes you stop, unless you were still walking when you began.</summary>
        public static void OnMove(Vector2 move)
        {
            if (move == Vector2.zero)
            {
                _hasStoodStill = true;
            }
            else if (_hasStoodStill && _stage != Stage.Taking)
            {
                Stop();
            }
        }

        public static void Update()
        {
            Player player = GamePlayerOwner.MyPlayer;
            if (player == null || !player.HealthController.IsAlive || player.IsInPronePose ||
                _stage != Stage.Taking && (_deployed.Loot == null || _deployed.IsInUse))
            {
                Stop();
                return;
            }

            bool hasEmptyHands = player.HandsController.As<Player.EmptyHandsController>() != null;
            switch (_stage)
            {
                case Stage.Walking:
                    if (_deployed.IsHidden || Time.time > _since + HandsTimeout)
                    {
                        Stop();
                    }
                    else if (Walk(player) && hasEmptyHands && player.CurrentState.As<IdlePlayerState>() != null)
                    {
                        Work(player);
                    }

                    break;
                case Stage.Working when !hasEmptyHands:
                case Stage.Taking when Time.time > _since + TakeTimeout:
                    Stop();
                    break;
                case Stage.Working when _isPacked:
                    Take(player);
                    break;
                case Stage.Working:
                    DeployWork.Update(player);
                    break;
            }
        }

        /// <summary>Takes you around it to where you pack it up.</summary>
        /// <returns>True once you are there, or can not get any closer.</returns>
        private static bool Walk(Player player)
        {
            Quaternion facing = Quaternion.Euler(0f, _facing, 0f);
            Vector3 start = _deployed.Kind.Approach.Point;
            Vector3 way = GetWay(Quaternion.Inverse(facing) * (player.Position - _deployed.Origin));
            Vector3 step = _deployed.Origin + facing * way - player.Position;
            step.y = 0f;
            player.Push(Vector3.ClampMagnitude(step, WalkSpeed * Time.deltaTime));

            Vector2 view = player.Rotation;
            player.Rotation = new Vector2(Mathf.MoveTowardsAngle(view.x, _facing, TurnSpeed * Time.deltaTime), view.y);
            bool isThere = way == start && step.magnitude < 0.1f && Mathf.Abs(Mathf.DeltaAngle(player.Rotation.x, _facing)) < 2f;
            return isThere || Time.time > _since + WalkSeconds;
        }

        private static Vector3 GetWay(Vector3 from)
        {
            (Vector3 start, float aside) = _deployed.Kind.Approach;
            float side = from.x < 0f ? -1f : 1f;
            float distance = Mathf.Abs(from.x);
            if (from.z > 0.3f && distance < aside - 0.1f)
            {
                return new Vector3(side * aside, 0f, from.z);
            }

            return from.z > -0.5f ? new Vector3(side * Mathf.Max(distance, 0.8f), 0f, -0.6f) : start;
        }

        private static void Work(Player player)
        {
            Deployed deployed = _deployed;
            _stage = Stage.Working;
            HeldItems.Hold(new HoldState
            {
                PlayerId = player.ProfileId, ItemId = deployed.Id, Kind = deployed.Kind.Kind, Action = HoldAction.PackUp,
                Spot = deployed.Origin, Yaw = _facing
            });
            DeployWork.Begin(player, deployed.Kind, deployed.Origin, Quaternion.Euler(0f, _facing, 0f), true, isDone =>
            {
                if (_deployed != deployed)
                {
                    return;
                }

                _isPacked = isDone;
                if (!isDone)
                {
                    End();
                }
            });
        }

        private static void Take(Player player)
        {
            Deployed deployed = _deployed;
            _stage = Stage.Taking;
            _since = Time.time;
            InventoryController controller = player.InventoryController;
            var targets = new CompoundItem[] { controller.Inventory.Equipment }.ToIl2CppList();
            var place = ItemManipulator.QuickFindAppropriatePlace(deployed.Item, controller,
                targets.Cast<Il2CppSystem.Collections.Generic.IEnumerable<CompoundItem>>(), ItemManipulator.EMoveItemOrder.PickUp, true);
            if (place.Failed)
            {
                NotificationManager.DisplayWarningNotification($"There is no room for the {deployed.Kind.Name}");
                End();
                return;
            }

            controller.TryRunNetworkTransaction(place, new Action<IResult>(result =>
            {
                if (!result.Succeed)
                {
                    Plugin.Log.LogError($"Could not pick up the {deployed.Kind.Name}: {result.Error}");
                }

                if (_deployed != deployed)
                {
                    return;
                }

                if (result.Succeed)
                {
                    _deployed = null;
                    Carrier.Keep(player, deployed.Item);
                }
                else
                {
                    End();
                }
            }));
        }

        /// <summary>It stays where it is.</summary>
        private static void End()
        {
            if (_deployed == null)
            {
                return;
            }

            _deployed = null;
            Player player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return;
            }

            if (_stage != Stage.Walking)
            {
                HeldItems.Hold(new HoldState { PlayerId = player.ProfileId, ItemId = "" });
            }

            Carrier.PutAway();
            player.UpdateInteractionCast();
        }
    }

    /// <summary>You, crouching to set something up or to pack it up.</summary>
    internal static class DeployWork
    {
        private const float RiseSeconds = 0.4f;

        private static Deployable _kind;
        private static bool _isPacking;
        private static float _speed;
        private static float _startedAt;
        private static float _poseLevel;
        private static Vector3 _spot;
        private static Quaternion _rotation;

        /// <param name="onEnd">Whether you finished it. This runs inside the animation, where Unity destroys nothing at once.</param>
        public static void Begin(Player player, Deployable kind, Vector3 spot, Quaternion rotation, bool isPacking, Action<bool> onEnd)
        {
            _kind = kind;
            _isPacking = isPacking;
            _speed = kind.GetWorkSpeed(isPacking);
            _startedAt = Time.time;
            _poseLevel = player.MovementContext.PoseLevel;
            _spot = spot;
            _rotation = rotation;

            float seconds = kind.WorkSeconds / _speed;
            GamePlayerOwner owner = GetOwner();
            bool hasTimer = Plugin.WorkTimer.Value;
            if (hasTimer)
            {
                owner.ShowObjectivesPanel(isPacking ? kind.PackUpText : kind.SetUpText, seconds);
            }

            float poseLevel = _poseLevel;
            player.CurrentManagedState.Plant(true, true, seconds, new Action<bool>(isDone =>
            {
                if (hasTimer)
                {
                    owner.CloseObjectivesPanel();
                }

                player.MovementContext.SetPoseLevel(poseLevel);
                onEnd(isDone);
            }));
            player.MovementContext.SetRotationLimit(new Vector2(player.Rotation.x - 20f, player.Rotation.x + 20f),
                new Vector2(kind.Stoop.Pitch - 30f, kind.Stoop.Pitch + 20f));
        }

        public static void Stop() => GamePlayerOwner.MyPlayer.CurrentManagedState.Cancel();

        /// <summary>Steps up to it, crouches and looks at it.</summary>
        public static void Update(Player player)
        {
            float time = (Time.time - _startedAt) * _speed;
            (float seconds, float pitch, float poseLevel) = _kind.Stoop;
            if (time < seconds)
            {
                float share = GetShare(seconds - time);
                Vector2 view = player.Rotation;
                player.Rotation = new Vector2(Mathf.LerpAngle(view.x, _rotation.eulerAngles.y, share), Mathf.Lerp(view.y, pitch, share));
            }

            (Vector3 point, float by) = _kind.GetStep(time, _isPacking);
            if (time < by)
            {
                Vector3 step = _spot + _rotation * point - player.Position;
                step.y = 0f;
                player.Push(step * GetShare(by - time));
            }

            player.MovementContext.SetPoseLevel(time < _kind.WorkSeconds - RiseSeconds ? Mathf.Min(_poseLevel, poseLevel) : _poseLevel);
        }

        // After reconnecting with Fika, your player can still have the previous one too.
        public static EftGamePlayerOwner GetOwner() => GamePlayerOwner.MyPlayer.GetComponents<EftGamePlayerOwner>().Last();

        /// <summary>How much of the way to go in this frame.</summary>
        private static float GetShare(float secondsLeft) => Mathf.Clamp01(Time.deltaTime * _speed / secondsLeft);
    }
}
