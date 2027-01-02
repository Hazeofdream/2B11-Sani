using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Unity.IL2CPP.Configuration;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using EFT.Communications;
using EFT.InputSystem;
using EFT.InventoryLogic;
using EFT.Settings;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace Sani.Client
{
    /// <summary>You, while you are on a mortar.</summary>
    internal static class MortarOperator
    {
        private const float FollowSpeed = 2.5f;

        // You are beside the muzzle at this share of the loading.
        private const float ThereAt = 0.55f;

        private const float TurnSeconds = 0.5f;
        private const float MaxDrift = 3f;
        private const float SendSeconds = 0.05f;
        private const float CountSeconds = 0.5f;

        // How far the mouse turns the mortar, next to how far it would turn you.
        private const float MouseShare = 0.2f;

        // Beside the breech, in the mortar's own axes.
        private static readonly Vector3 Spot = new(-0.45f, 0f, -0.8f);

        private static Vector2 _wheels;
        private static Vector2 _look;
        private static float _enteredAt;
        private static float _loadedAt;
        private static float _launchedAt;
        private static Vector2 _viewBefore;
        private static float _paceBefore;
        private static float _waitingUntil;
        private static bool _fireWhenLaid;
        private static bool _isFireHeld;
        private static bool _isAimHeld;
        private static float _nextCount;
        private static float _nextSend;
        private static Vector2 _sentPose;
        private static bool _sentFinal;

        public static DeployedMortar Mortar { get; private set; }

        public static bool IsActive => Mortar != null;

        /// <summary>The mouse turns the mortar, not your head.</summary>
        public static bool HasMouse => AimView.IsActive || Plugin.MouseSpeed.Value > 0f;

        /// <summary>In your gear.</summary>
        public static int RoundsLeft { get; private set; }

        /// <summary>In the crates around the mortar.</summary>
        public static int RoundsInCrates { get; private set; }

        public static float ReadyAt { get; private set; }

        /// <summary>You have a round in your hands.</summary>
        public static bool IsLoading => Time.time < _launchedAt + SaniSettings.Current.Mortar.LoadSeconds;

        private static bool IsLoaded => Time.time >= ReadyAt && Time.time >= _waitingUntil;

        public static void Enter(DeployedMortar mortar)
        {
            Carrier.LetGo();
            Player player = GamePlayerOwner.MyPlayer;
            Mortar = mortar;
            _enteredAt = Time.time;
            _launchedAt = float.NegativeInfinity;
            _fireWhenLaid = false;
            _isFireHeld = false;
            _nextCount = 0f;
            _sentPose = new Vector2(mortar.TargetYaw, mortar.TargetElevation);
            _sentFinal = true;

            player.MovementContext.EnableSprint(false);
            player.MovementContext.SetPoseLevel(1f);
            _paceBefore = player.MovementContext.CharacterMovementSpeed;
            player.MovementContext.SetCharacterMovementSpeed(player.MovementContext.MaxSpeed);
            player.SetEmptyHands(null);
        }

        public static void Leave()
        {
            if (Mortar == null)
            {
                return;
            }

            DeployedMortar mortar = Mortar;
            Mortar = null;
            Walker.Stop();
            SaniHud.Hide();
            AimView.Close();

            Player player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return;
            }

            if (mortar.OperatorId == player.ProfileId)
            {
                MortarManager.RequestUse(mortar, false);
            }

            if (player.HealthController.IsAlive)
            {
                player.MovementContext.SetCharacterMovementSpeed(_paceBefore);
                player.TrySetLastEquippedWeapon();
                player.UpdateInteractionCast();
            }
        }

        public static void OnAxes(Vector2 wheels, Vector2 look)
        {
            _wheels = wheels;
            _look = look;
        }

        /// <returns>True when the command was for the mortar, or is not possible while on it.</returns>
        public static bool OnCommand(ECommand command)
        {
            switch (command)
            {
                case ECommand.ToggleShooting:
                    _isFireHeld = true;
                    _fireWhenLaid |= IsLoaded;
                    return true;
                case ECommand.EndShooting:
                    _isFireHeld = false;
                    return false;
                case ECommand.ToggleAlternativeShooting or ECommand.PressAlternativeShooting when !SaniSettings.Current.Mortar.AllowAiming:
                    NotificationManager.DisplayWarningNotification("This server has turned off aiming from above");
                    return true;
                case ECommand.ToggleAlternativeShooting or ECommand.PressAlternativeShooting:
                    AimView.Toggle();
                    _isAimHeld = AimView.IsActive && Plugin.HoldToAim.Value && IsAimKeyDown();
                    return true;
                case ECommand.EndAlternativeShooting when AimView.IsActive && Plugin.HoldToAim.Value:
                    AimView.Close();
                    return true;
                case ECommand.BeginInteracting when IsLoading:
                    return true;
                case ECommand.BeginInteracting:
                    Leave();
                    return true;
                case ECommand.Escape when AimView.IsActive:
                    AimView.Close();
                    return true;
                case ECommand.Escape:
                case ECommand.ShowConsole:
                    // You may let go of it in there.
                    _isFireHeld = false;
                    return false;
                case ECommand.MakeScreenshot:
                case ECommand.DisplayTimer:
                case ECommand.DisplayTimerAndExits:
                case ECommand.ToggleGoggles when !AimView.IsActive:
                case ECommand.ToggleHeadLight:
                case ECommand.SwitchHeadLight:
                case ECommand.ToggleTalk:
                case ECommand.StopTalk:
                case ECommand.ToggleVoip:
                case ECommand.MumbleToggle:
                case ECommand.MumbleEnd:
                case ECommand.ToggleMumbleDropdown:
                case ECommand.MumbleDropdownHide:
                case ECommand.QuickMumbleStart:
                    return false;
                default:
                    // Keys held since before still have to be let go of.
                    return !command.ToString().StartsWith("End");
            }
        }

        public static void Update()
        {
            Player player = GamePlayerOwner.MyPlayer;
            if (player == null || !player.HealthController.IsAlive || Mortar.Loot == null ||
                player.IsInPronePose || Vector3.Distance(player.Position, Mortar.GetPoint(Spot)) > MaxDrift)
            {
                Leave();
                return;
            }

            if (_isAimHeld && !IsAimKeyDown())
            {
                _isAimHeld = false;
                AimView.Close();
            }

            if (AimView.IsActive)
            {
                AimView.Zoom();
            }

            float yaw = Mortar.Yaw;
            if (Time.time >= _loadedAt)
            {
                Aim(player);
            }

            _wheels = _look = Vector2.zero;
            Stand(player, Mathf.DeltaAngle(yaw, Mortar.Yaw));
            if (Time.time >= _nextCount)
            {
                _nextCount = Time.time + CountSeconds;
                RoundsLeft = GetRounds(player).Count();
                RoundsInCrates = CrateManager.GetRounds(Mortar).Count();
            }

            if ((_fireWhenLaid || _isFireHeld && Plugin.QueueShots.Value) && Mortar.IsLaid && IsLoaded)
            {
                _fireWhenLaid = false;
                Fire(player);
            }

            SendPose();
            SaniHud.ShowOperator();
        }

        // The game only reports letting go of the key when its own aim setting is on hold.
        private static bool IsAimKeyDown()
        {
            foreach (KeyGroup group in Singleton<SettingsManager>.Instance.Control.Settings.UserKeyBindings.Value)
            {
                if (group.keyName != EGameKey.Aim)
                {
                    continue;
                }

                foreach (InputSource source in group.variants)
                {
                    if (IsDown(source))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsDown(InputSource source)
        {
            foreach (KeyCode key in source.keyCode)
            {
                if (!Input.GetKey(key))
                {
                    return false;
                }
            }

            return source.keyCode.Count > 0;
        }

        private static void Aim(Player player)
        {
            MortarSettings settings = SaniSettings.Current.Mortar;
            if (_look != Vector2.zero && AimView.IsActive)
            {
                AimView.MoveCursor(_look);
            }
            else if (_look != Vector2.zero && HasMouse)
            {
                Vector2 turn = _look * (player.GetRotationMultiplier() * MouseShare * Plugin.MouseSpeed.Value);
                // The game counts moving the mouse down as positive.
                Mortar.SetTarget(Mortar.TargetYaw + turn.x, Mortar.TargetElevation + (Plugin.InvertPitch.Value ? turn.y : -turn.y));
            }

            if (_wheels != Vector2.zero)
            {
                Mortar.SetTarget(Mortar.TargetYaw + _wheels.x * settings.TraverseSpeed * Time.deltaTime,
                    Mortar.TargetElevation + _wheels.y * settings.ElevationSpeed * Time.deltaTime);
            }

            Mortar.Lay(Time.deltaTime);
        }

        /// <summary>Walks you around with the mortar, and turns you along with it.</summary>
        private static void Stand(Player player, float turned)
        {
            if (IsLoading)
            {
                Walker.GoTo(player, Mortar.GetPoint(LoadingRound.GetSpot(Mortar.Elevation)),
                    _launchedAt + SaniSettings.Current.Mortar.LoadSeconds * ThereAt);
            }
            else
            {
                Walker.GoTo(player, Mortar.GetPoint(Spot));
            }

            if (!Walker.IsActive)
            {
                Vector3 step = Walker.GetStep(player);
                if (step.sqrMagnitude > 0.0004f)
                {
                    player.Push(Vector3.ClampMagnitude(step, FollowSpeed * Time.deltaTime));
                }
            }

            float share = GetLoadingShare();
            if (share > 0f)
            {
                Vector2 view = LoadingRound.GetView(Mortar.Elevation, player.Position.y - Mortar.Origin.y);
                player.Rotation = new Vector2(Mortar.Yaw + Mathf.Lerp(_viewBefore.x, view.x, share), Mathf.Lerp(_viewBefore.y, view.y, share));
                return;
            }

            Vector2 rotation = player.Rotation;
            float sinceEntering = Time.time - _enteredAt;
            if (sinceEntering < TurnSeconds)
            {
                float turn = Time.deltaTime / Mathf.Max(TurnSeconds - sinceEntering, Time.deltaTime);
                rotation = new Vector2(Mathf.LerpAngle(rotation.x, Mortar.Yaw, turn), Mathf.Lerp(rotation.y, 0f, turn));
            }

            player.Rotation = new Vector2(rotation.x + turned, rotation.y);
        }

        /// <summary>How far you have turned from where you looked to the muzzle. You turn back while the round slides down.</summary>
        private static float GetLoadingShare()
        {
            float seconds = SaniSettings.Current.Mortar.LoadSeconds;
            float since = Time.time - _launchedAt;
            return since < seconds
                ? Mathf.SmoothStep(0f, 1f, since / (seconds * 0.5f))
                : seconds > 0f ? Mathf.SmoothStep(1f, 0f, (since - seconds) / MortarShell.DropSeconds) : 0f;
        }

        private static void Fire(Player player)
        {
            MortarSettings settings = SaniSettings.Current.Mortar;
            Item round = CrateManager.GetRounds(Mortar).FirstOrDefault() ?? GetRounds(player).FirstOrDefault();
            if (round == null && !settings.UnlimitedRounds)
            {
                Refuse("There are no 120mm rounds in your gear or in a crate nearby");
                return;
            }

            float range = DeployedMortar.GetRange(Mortar.TargetElevation);
            Vector2 scatter = Random.insideUnitCircle * (range * settings.DispersionPercent / 100f);
            if (!Mortar.TryAim(new Vector3(scatter.x, 0f, scatter.y), out Trajectory path) && settings.SafetyChecks)
            {
                Refuse("Something is in the way of the barrel");
                return;
            }

            var shot = new MortarShot { MortarId = Mortar.Id, ShooterId = player.ProfileId, Path = path };
            if (settings.UnlimitedRounds)
            {
                Launch(shot);
                return;
            }

            // The shot waits for the round, so a refused removal never gives a free one.
            InventoryController controller = player.InventoryController;
            var removal = ItemManipulator.Remove(round, controller, true);
            if (removal.Failed)
            {
                _isFireHeld = false;
                Plugin.Log.LogError($"Could not load the round: {removal.Error}");
                return;
            }

            _waitingUntil = Time.time + 5f;
            controller.TryRunNetworkTransaction(removal, new Action<IResult>(result =>
            {
                _waitingUntil = 0f;
                if (!result.Succeed)
                {
                    _isFireHeld = false;
                    Plugin.Log.LogError($"Could not load the round: {result.Error}");
                }
                else if (Mortar?.Id == shot.MortarId)
                {
                    Launch(shot);
                }
            }));
        }

        // Holding fire would try again every frame.
        private static void Refuse(string reason)
        {
            _isFireHeld = false;
            NotificationManager.DisplayWarningNotification(reason);
        }

        private static void Launch(MortarShot shot)
        {
            // It keeps still until the round is out.
            _launchedAt = Time.time;
            _loadedAt = Time.time + MortarShell.SecondsToFire;
            Vector2 view = GamePlayerOwner.MyPlayer.Rotation;
            _viewBefore = new Vector2(Mathf.DeltaAngle(Mortar.Yaw, view.x), view.y);
            _nextCount = 0f;
            ReadyAt = Time.time + Mathf.Max(SaniSettings.Current.Mortar.ReloadSeconds, MortarShell.SecondsToFire);
            MortarManager.Fire(shot);
        }

        private static IEnumerable<Item> GetRounds(Player player)
        {
            return player.InventoryController.Inventory.Equipment.GetAllItems().Where(item => item.IsRound());
        }

        private static void SendPose()
        {
            if (MortarManager.Network == null || Time.time < _nextSend)
            {
                return;
            }

            _nextSend = Time.time + SendSeconds;
            var pose = new Vector2(Mortar.Yaw, Mortar.Elevation);
            bool isFinal = pose == _sentPose;
            if (isFinal && _sentFinal)
            {
                return;
            }

            _sentPose = pose;
            _sentFinal = isFinal;
            MortarManager.Network.SendPose(Mortar.Id, pose.x, pose.y, isFinal);
        }
    }

    /// <summary>Takes you somewhere close by on your own legs: the game walks as if you held the keys, this only steers.</summary>
    internal static class Walker
    {
        // Closer than this is not worth a step.
        private const float StartDistance = 0.35f;

        // Here you let go of the keys: the game needs a moment to stop.
        private const float BrakeDistance = 0.25f;
        private const float ArrivedDistance = 0.05f;

        private const float StartSeconds = 0.3f;
        private const float Pace = 1.5f;
        private const float MaxPushSpeed = 5f;
        private const float Timeout = 2f;

        private static Vector3 _spot;
        private static float _startedAt;
        private static float _dueAt;
        private static bool _isHurried;
        private static bool _isStuck;
        private static float _walked;

        public static bool IsActive { get; private set; }

        /// <summary>Keeps you on your way to a spot that may move.</summary>
        /// <param name="dueAt">When you have to be there. Without it you take your time.</param>
        public static void GoTo(Player player, Vector3 spot, float? dueAt = null)
        {
            if (_isHurried != dueAt.HasValue)
            {
                Stop();
                _isHurried = dueAt.HasValue;
            }

            _spot = spot;
            float distance = GetStep(player).magnitude;
            if (!IsActive)
            {
                _isStuck &= distance >= StartDistance;
                if (_isStuck || distance < StartDistance)
                {
                    return;
                }

                IsActive = true;
                _startedAt = Time.time;
                _walked = 0f;
                _dueAt = dueAt ?? Time.time + StartSeconds + distance / Pace;
                // Or the game may remember that something was in the way.
                player.MovementContext.ObstacleCollisionFacade.Reset();
            }

            _isStuck = Time.time > _dueAt + Timeout;
            if (_isStuck || distance < ArrivedDistance && player.CurrentState.Name == EPlayerState.Idle)
            {
                IsActive = false;
                player.MovementContext.ObstacleCollisionFacade.Reset();
                return;
            }

            CatchUp(player, distance);
        }

        public static void Stop()
        {
            IsActive = false;
            _isStuck = false;
        }

        /// <summary>Across the ground.</summary>
        public static Vector3 GetStep(Player player)
        {
            Vector3 step = _spot - player.Position;
            step.y = 0f;
            return step;
        }

        /// <summary>Right after the game has passed on your own keys.</summary>
        public static void PressKeys(Player player)
        {
            Vector3 step = GetStep(player);
            if (step.magnitude < BrakeDistance)
            {
                return;
            }

            Vector3 way = Quaternion.Inverse(player.MovementContext.TransformRotation) * step.normalized;
            player.Move(new Vector2(GetKey(way.x), GetKey(way.z)));
        }

        /// <summary>Points what the legs do at the spot, and no farther.</summary>
        public static void Steer(Player player, ref Vector3 motion)
        {
            Vector3 step = GetStep(player);
            Vector3 walk = step.normalized * Mathf.Min(new Vector2(motion.x, motion.z).magnitude, step.magnitude);
            _walked += walk.magnitude;
            motion = new Vector3(walk.x, motion.y, walk.z);
        }

        // The legs may be too slow, with a heavy load or a broken leg.
        private static void CatchUp(Player player, float distance)
        {
            float speed = Mathf.Min(distance / Mathf.Max(_dueAt - Time.time, 0.01f), MaxPushSpeed);
            float push = speed * Mathf.Clamp01((Time.time - _startedAt) / StartSeconds) * Time.deltaTime - _walked;
            _walked = 0f;
            if (push > 0f)
            {
                player.Push(GetStep(player).normalized * Mathf.Min(push, distance));
            }
        }

        // A key is down or it is not.
        private static float GetKey(float share) => Mathf.Abs(share) > 0.38f ? Mathf.Sign(share) : 0f;
    }

    /// <summary>The map from above: the mouse moves the point to hit, and the barrel follows it.</summary>
    internal static class AimView
    {
        private const float MinSize = 30f;
        private const float MaxSize = 250f;
        private const float ZoomStep = 1.2f;
        private const float FollowSpeed = 8f;
        private const float MouseScale = 0.012f;
        private const float KeyZoomSpeed = 8f;

        // Metres from the middle of the screen to its top.
        private static float _size = 110f;
        private static Vector3 _focus;
        private static Quaternion _rotation;

        public static bool IsActive { get; private set; }

        /// <summary>Where a round would go now, and whether it may be fired.</summary>
        public static Trajectory Path { get; private set; }

        public static bool IsClear { get; private set; }

        /// <summary>The point under the cursor.</summary>
        public static Vector3 Cursor { get; private set; }

        public static void Toggle()
        {
            if (IsActive)
            {
                Close();
            }
            else
            {
                Open();
            }
        }

        public static void Open()
        {
            Turn();
            UpdateCursor();
            _focus = Cursor;
            MainCamera.Detach(GamePlayerOwner.MyPlayer);
            IsActive = true;
            GamePlayerOwner.MyPlayer.UpdateInteractionCast();
        }

        public static void Close()
        {
            if (!IsActive)
            {
                return;
            }

            IsActive = false;
            MainCamera.Attach(GamePlayerOwner.MyPlayer);
            if (GamePlayerOwner.MyPlayer != null)
            {
                GamePlayerOwner.MyPlayer.UpdateInteractionCast();
            }
        }

        public static void Zoom()
        {
            float steps = GetSteps(Plugin.ZoomIn.Value) - GetSteps(Plugin.ZoomOut.Value);
            _size = Mathf.Clamp(_size * Mathf.Pow(ZoomStep, -steps), MinSize, MaxSize);
        }

        // Not its IsPressed: that fails while you hold any other key, such as the ones that turn the mortar.
        private static float GetSteps(KeyboardShortcut shortcut)
        {
            foreach (KeyCode key in shortcut.Modifiers)
            {
                if (!Input.GetKey(key))
                {
                    return 0f;
                }
            }

            return shortcut.MainKey switch
            {
                KeyCode.None => 0f,
                KeyCode.WheelUp => Mathf.Max(Input.mouseScrollDelta.y, 0f),
                KeyCode.WheelDown => Mathf.Max(-Input.mouseScrollDelta.y, 0f),
                KeyCode key => Input.GetKey(key) ? KeyZoomSpeed * Time.deltaTime : 0f
            };
        }

        public static void MoveCursor(Vector2 look)
        {
            DeployedMortar mortar = MortarOperator.Mortar;
            MortarSettings settings = SaniSettings.Current.Mortar;
            // The game counts moving the mouse down as positive.
            look.y = Plugin.InvertPitch.Value ? look.y : -look.y;
            Vector2 move = look * (_size * MouseScale * Plugin.Sensitivity.Value);
            Vector3 offset = Quaternion.Euler(0f, mortar.TargetYaw, 0f) * Vector3.forward * DeployedMortar.GetRange(mortar.TargetElevation);
            offset += _rotation * new Vector3(move.x, move.y, 0f);
            float range = Mathf.Clamp(offset.magnitude, settings.MinRange, settings.MaxRange);
            mortar.SetTarget(Mathf.Atan2(offset.x, offset.z) * Mathf.Rad2Deg, DeployedMortar.GetElevation(range));
        }

        public static void LateUpdate()
        {
            Camera camera = CameraManager.Instance.Camera;
            if (camera == null)
            {
                return;
            }

            if (Plugin.TurnView.Value)
            {
                Turn();
            }

            UpdateCursor();
            _focus = Vector3.Lerp(_focus, Cursor, 1f - Mathf.Exp(-FollowSpeed * Time.deltaTime));
            float height = _size / Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad / 2f);
            camera.farClipPlane = Mathf.Max(camera.farClipPlane, height + MaxSize * 2f);
            camera.transform.SetPositionAndRotation(_focus + Vector3.up * height, _rotation);
            SaniHud.ShowAim(camera);
        }

        private static void Turn()
        {
            Vector3 up = Plugin.NorthUp.Value ? SaniHud.North : Quaternion.Euler(0f, MortarOperator.Mortar.Yaw, 0f) * Vector3.forward;
            _rotation = Quaternion.LookRotation(Vector3.down, up);
        }

        private static void UpdateCursor()
        {
            DeployedMortar mortar = MortarOperator.Mortar;
            IsClear = mortar.TryAim(Vector3.zero, out Trajectory path) || !SaniSettings.Current.Mortar.SafetyChecks;
            Path = path;
            Vector3 cursor = mortar.Origin + Quaternion.Euler(0f, mortar.TargetYaw, 0f) * Vector3.forward *
                DeployedMortar.GetRange(mortar.TargetElevation);
            Cursor = new Vector3(cursor.x, path.End.y, cursor.z);
        }
    }

    /// <summary>Takes the game's camera off your head and puts it back, with everything that hides what you could not see.</summary>
    internal static class MainCamera
    {
        // The game's lowest: from this high, more detail only costs frames.
        private const float LodBias = 2f;

        private const float LightIntensity = 0.3f;
        private static readonly Color LightColor = new(0.8f, 0.87f, 1f);

        private static readonly List<DisablerCullingObjectBase> Shown = new();
        private static readonly List<PerfectCullingBakeGroup> Unculled = new();
        private static float _lodBias;
        private static float _farClip;
        private static GameObject _light;

        public static void Detach(Player player)
        {
            player.PointOfView = EPointOfView.ThirdPerson;
            player.PlayerBody.PointOfView.Value = EPointOfView.FreeCamera;
            var controller = player.GetComponent<PlayerCameraController>();
            controller.UpdatePointOfView();
            controller.ExternalControl = true;

            _farClip = CameraManager.Instance.Camera.farClipPlane;
            _lodBias = QualitySettings.lodBias;
            QualitySettings.lodBias = LodBias;
            CameraManager.Instance.SetOcclusionCullingEnabled(new Il2CppSystem.Nullable<bool>(false));
            Reveal();
            if (SaniSettings.Current.Mortar.LightUpView)
            {
                Illuminate();
            }

            TakeOffGoggles();
            FollowWithEars(player.CameraPosition);
        }

        public static void Attach(Player player)
        {
            Hide();
            if (_light != null)
            {
                Object.Destroy(_light);
            }

            QualitySettings.lodBias = _lodBias;
            if (CameraManager.Exist && CameraManager.Instance.Camera != null)
            {
                CameraManager.Instance.Camera.farClipPlane = _farClip;
                CameraManager.Instance.SetOcclusionCullingEnabled(new Il2CppSystem.Nullable<bool>(true));
                CameraManager.Instance.EffectsController.VisorEffect.Visible = true;
                FollowWithEars(CameraManager.Instance.Camera.transform);
            }

            // Gone when the raid is over, or when Fika reconnects you.
            PlayerCameraController controller = player != null ? player.GetComponent<PlayerCameraController>() : null;
            if (controller != null)
            {
                controller.ExternalControl = false;
                player.PointOfView = EPointOfView.FirstPerson;
                if (player.HealthController.IsAlive)
                {
                    PutOnGoggles(controller);
                }
            }
        }

        /// <summary>What you look through down there would cover the map.</summary>
        private static void TakeOffGoggles()
        {
            IEffectsController effects = CameraManager.Instance.EffectsController;
            effects.NightVision.StartSwitch(false);
            effects.ThermalVision.StartSwitch(false);
            effects.FaceCoverMask.SetOn(false);
            effects.VisorEffect.Visible = false;
            SkipSwitching(effects);
        }

        private static void PutOnGoggles(PlayerCameraController controller)
        {
            controller.OnNightVisionChanged();
            controller.OnThermalVisionChanged();
            controller.OnFaceCoverMaskChanged();
            SkipSwitching(CameraManager.Instance.EffectsController);
        }

        private static void SkipSwitching(IEffectsController effects)
        {
            effects.NightVision.FastForwardSwitch();
            effects.ThermalVision.FastForwardSwitch();
        }

        /// <summary>You keep hearing what is around you, not what is up there.</summary>
        private static void FollowWithEars(Transform target)
        {
            AudioListenerConsistencyManager listener = Object.FindFirstObjectByType<AudioListenerConsistencyManager>();
            if (listener != null)
            {
                listener.Follow(target);
            }
        }

        private static void Illuminate()
        {
            _light = new GameObject("Sani light");
            _light.transform.rotation = Quaternion.LookRotation(Vector3.down);
            var light = _light.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = LightColor;
            light.intensity = LightIntensity;
            light.shadows = LightShadows.None;
        }

        // The game switches off whatever cannot be seen from where players can stand.
        private static void Reveal()
        {
            foreach (DisablerCullingObjectBase culling in Object.FindObjectsByType<DisablerCullingObjectBase>(FindObjectsSortMode.None))
            {
                if (!culling.HasEntered)
                {
                    culling.SetComponentsEnabled(true);
                    Shown.Add(culling);
                }
            }

            foreach (PerfectCullingCrossSceneGroup scene in GetScenes())
            {
                foreach (PerfectCullingBakeGroup group in scene.bakeGroups)
                {
                    if (!group.IsEnabled)
                    {
                        group.IsEnabled = true;
                        Unculled.Add(group);
                    }
                }

                scene.enabled = false;
            }
        }

        private static void Hide()
        {
            foreach (DisablerCullingObjectBase culling in Shown)
            {
                if (culling != null && !culling.HasEntered)
                {
                    culling.SetComponentsEnabled(false);
                }
            }

            foreach (PerfectCullingBakeGroup group in Unculled)
            {
                group.IsEnabled = false;
            }

            foreach (PerfectCullingCrossSceneGroup scene in GetScenes())
            {
                scene.enabled = true;
            }

            Shown.Clear();
            Unculled.Clear();
        }

        private static IEnumerable<PerfectCullingCrossSceneGroup> GetScenes()
        {
            PerfectCullingAdaptiveGrid grid = PerfectCullingAdaptiveGrid.Instance;
            if (grid == null || grid.RuntimeGroupMapping == null)
            {
                yield break;
            }

            foreach (PerfectCullingCrossSceneGroup scene in grid.RuntimeGroupMapping)
            {
                if (scene != null)
                {
                    yield return scene;
                }
            }
        }
    }
}
