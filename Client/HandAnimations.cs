using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using RootMotion.FinalIK;
using UnityEngine;

namespace Sani.Client
{
    /// <summary>Everyone who has a mortar or a crate in their hands, and what that looks like.</summary>
    public static class HeldItems
    {
        private static readonly Dictionary<string, HoldState> Holders = new();
        private static readonly Dictionary<string, HeldItem> Models = new();

        public static IEnumerable<HoldState> States => Holders.Values;

        /// <summary>Others see it as well.</summary>
        internal static void Hold(HoldState state)
        {
            OnHold(state);
            MortarManager.Network?.SendHold(state);
        }

        public static void OnHold(HoldState state)
        {
            if (state.ItemId == "")
            {
                if (!Holders.Remove(state.PlayerId, out HoldState held))
                {
                    return;
                }

                ShowSlung(held, true);
                if (FindDeployed(held.ItemId) != null)
                {
                    // They stopped packing it up, so it is standing there again.
                    Remove(state.PlayerId);
                }
                else if (Models.TryGetValue(state.PlayerId, out HeldItem stowed))
                {
                    stowed.Stow();
                }

                return;
            }

            Holders[state.PlayerId] = state;
            Show(state);
            ShowSlung(state, false);
        }

        public static bool IsHeld(string itemId) => Holders.Values.Any(state => state.ItemId == itemId);

        internal static bool HasModel(string playerId) => Models.ContainsKey(playerId);

        public static bool IsHeldBy(PlayerBody body, Item item)
        {
            return Holders.Values.Any(state => state.ItemId == item.Id && GetPlayer(state) is { } player && player.PlayerBody.Pointer == body.Pointer);
        }

        /// <summary>From here on it is the loot that shows it.</summary>
        internal static void OnPlaced(string itemId)
        {
            foreach (HoldState state in Holders.Values.Where(state => state.ItemId == itemId).ToArray())
            {
                Drop(state.PlayerId);
            }
        }

        internal static void Update()
        {
            if (Models.Count == 0)
            {
                return;
            }

            foreach ((string playerId, HeldItem model) in Models.ToArray())
            {
                if (model.IsGone)
                {
                    Remove(playerId);
                }
                else
                {
                    model.PlaySounds();
                }
            }
        }

        /// <summary>Now and then: people come and go, and their models can take a while to load.</summary>
        internal static void Check(GameWorld world)
        {
            foreach (HoldState state in Holders.Values.ToArray())
            {
                if (world.GetAlivePlayerByProfileID(state.PlayerId) != null)
                {
                    if (!Models.ContainsKey(state.PlayerId))
                    {
                        Show(state);
                    }
                }
                else if (world.GetEverExistedPlayerByProfileId(state.PlayerId) != null)
                {
                    Drop(state.PlayerId);
                }
            }
        }

        internal static void Clear()
        {
            Holders.Clear();
            foreach (string playerId in Models.Keys.ToArray())
            {
                Remove(playerId);
            }
        }

        internal static void PoseYours(Player player)
        {
            Pose(player, player.FirstPersonPointOfView);
            LoadingRound.Pose(player, player.FirstPersonPointOfView);
        }

        /// <summary>Someone else, after their body was posed for this frame.</summary>
        public static void PoseOther(Player player)
        {
            Pose(player, false);
            LoadingRound.Pose(player, false);
        }

        private static void Pose(Player player, bool isFirstPerson)
        {
            if (Models.Count == 0)
            {
                return;
            }

            string playerId = player.ProfileId;
            if (!Models.TryGetValue(playerId, out HeldItem model) || model.IsGone)
            {
                return;
            }

            try
            {
                model.Pose(isFirstPerson);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Could not show what is in someone's hands: {ex}");
                Remove(playerId);
                Holders.Remove(playerId);
            }
        }

        private static void Show(in HoldState state)
        {
            Player player = GetPlayer(state);
            if (player == null || Plugin.IsHeadless)
            {
                return;
            }

            Deployable kind = Deployable.Of(state.Kind);
            if (Models.TryGetValue(state.PlayerId, out HeldItem model) && model.Kind != kind)
            {
                Remove(state.PlayerId);
                model = null;
            }

            if (model == null)
            {
                LoadingRound.End(state.PlayerId);
                Models[state.PlayerId] = model = kind.CreateHeld(player);
            }

            switch (state.Action)
            {
                case HoldAction.SetUp:
                    model.SetUp(state.Spot, state.Yaw);
                    break;
                case HoldAction.PackUp:
                    model.PackUp(state.Spot, state.Yaw, FindDeployed(state.ItemId));
                    break;
                default:
                    model.Carry();
                    break;
            }
        }

        private static Deployed FindDeployed(string itemId) => (Deployed)MortarManager.Find(itemId) ?? CrateManager.Find(itemId);

        private static void ShowSlung(in HoldState state, bool isShown)
        {
            if (GetPlayer(state) is { } player)
            {
                SlungMortar.Show(player, state.ItemId, isShown);
            }
        }

        private static Player GetPlayer(in HoldState state)
        {
            return Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.GetAlivePlayerByProfileID(state.PlayerId) : null;
        }

        private static void Drop(string playerId)
        {
            Holders.Remove(playerId);
            Remove(playerId);
        }

        private static void Remove(string playerId)
        {
            if (Models.Remove(playerId, out HeldItem model))
            {
                model.Release();
            }
        }
    }

    /// <summary>A mortar or a crate in someone's hands: how they carry it, set it up and pack it up.</summary>
    internal abstract class HeldItem
    {
        private const float DrawSeconds = 0.5f;
        private const float StowSeconds = 0.35f;
        private const float ArmsDistance = 60f;

        // It lags a little when you turn.
        private const float TurnSpeed = 9f;
        private const float MaxLag = 10f;

        // It is held closer in front of a wall.
        private const float WallDistance = 1.5f;
        private const float WallClose = 0.8f;

        // From the ribcage to the eyes.
        private static readonly Vector3 EyeOffset = new(0.04f, 0.04f, 0.025f);

        private static readonly Key[] NoKeys = { };
        private static readonly (float Time, string Name)[] NoSounds = { };

        private readonly GameObject _model;
        private readonly Vector3 _shift;
        private readonly Arms _arms;

        private Key[] _keys;
        private Key _from;
        private Key _current;
        private bool _isStowing;
        private bool _isPacking;
        private float _since = Time.time;
        private float _speed = 1f;
        private Vector3 _spot;
        private float _facing;

        // Of the model, in the world: now, and when this movement began.
        private float _lowest = float.MaxValue;
        private float _lowestBefore = float.MaxValue;

        private int _advancedFrame = -1;
        private float _heading;
        private float _bobPhase;
        private float _bob;
        private (float Time, string Name)[] _sounds = NoSounds;
        private int _soundsPlayed;

        protected HeldItem(Player player, Deployable kind)
        {
            Player = player;
            Kind = kind;
            _model = SaniAssets.CreateModel(kind.StandIn);
            Root = _model.transform;
            Rig = Root.Find("rig");
            _shift = Rig.localPosition;
            _arms = new Arms(player);
            _heading = player.Rotation.x;
            _from = _current = GetStowed();
        }

        public Deployable Kind { get; }

        public bool IsGone => Player == null || _isStowing && Time.time > _since + StowSeconds;

        protected Player Player { get; }

        protected Transform Root { get; }

        protected Transform Rig { get; }

        /// <summary>Of the wall in front of you: 0 is far away, 1 is close.</summary>
        protected float WallShare { get; private set; }

        /// <summary>Since this movement began, in seconds at normal speed.</summary>
        protected float Elapsed => (Time.time - _since) * _speed;

        /// <summary>The point of the model that the keys move.</summary>
        protected abstract Vector3 Pivot { get; }

        protected abstract (float Time, string Name)[] SetUpSounds { get; }

        protected abstract (float Time, string Name)[] PackUpSounds { get; }

        public void Carry()
        {
            if (_keys != null)
            {
                Begin(null);
            }
        }

        public void Stow()
        {
            if (!_isStowing)
            {
                Key stowed = GetStowed();
                stowed.Time = StowSeconds;
                Begin(new[] { stowed });
                _isStowing = true;
            }
        }

        public void SetUp(Vector3 spot, float facing)
        {
            _spot = spot;
            _facing = facing;
            Begin(GetSetUpKeys(GetStand(spot, Quaternion.Euler(0f, facing, 0f))));
            _sounds = SetUpSounds;
            _speed = Kind.GetWorkSpeed(false);
        }

        /// <param name="spot">Where it stands.</param>
        /// <param name="facing">Which way they face.</param>
        /// <param name="deployed">What stands there, if known.</param>
        public virtual void PackUp(Vector3 spot, float facing, Deployed deployed)
        {
            _spot = spot;
            _facing = facing;
            Quaternion rotation = Quaternion.Euler(0f, facing, 0f);
            Begin(GetPackUpKeys(deployed?.GetStand(rotation) ?? GetStand(spot, rotation), facing, deployed));
            _isPacking = true;
            _sounds = PackUpSounds;
            _speed = Kind.GetWorkSpeed(true);
        }

        public void Release()
        {
            _arms.Release();
            if (_model != null)
            {
                ResetModel();
                SaniAssets.Release(_model);
            }
        }

        /// <summary>After the game has posed the body for this frame.</summary>
        public void Pose(bool isFirstPerson)
        {
            Advance();
            Quaternion heading = Quaternion.Euler(0f, _heading, 0f);
            Vector3 eyes = GetEyes(Player, isFirstPerson);
            GetKeys(out Key from, out Key to, out float share);

            Vector3 point = Vector3.Lerp(GetPoint(from, eyes, heading), GetPoint(to, eyes, heading), share);
            float yaw = Mathf.LerpAngle(GetYaw(from), GetYaw(to), share);
            RigPose rig = RigPose.Lerp(from.Rig, to.Rig, share);
            Place(point, yaw, rig);

            // Nothing of it goes into the ground, however low they crouch, except where it is set up.
            float freedom = Mathf.Lerp(from.IsOnSpot ? 0f : 1f, to.IsOnSpot ? 0f : 1f, share);
            float floor = Player.Position.y;
            if (from.Time == 0f)
            {
                floor = Mathf.Lerp(Mathf.Min(floor, _lowestBefore), floor, share);
            }

            float depth = (floor - GetLowest()) * freedom;
            if (depth > 0f)
            {
                rig = Raise(rig, depth);
                Place(point, yaw, rig);
                point.y += Mathf.Max((floor - GetLowest()) * freedom, 0f);
                Place(point, yaw, rig);
            }

            _lowest = GetLowest();
            _current = new Key
            {
                Point = Quaternion.Inverse(heading) * (point - eyes),
                Turn = Mathf.DeltaAngle(_heading, yaw),
                Rig = rig,
                Left = share < 0.5f ? from.Left : to.Left,
                Right = share < 0.5f ? from.Right : to.Right
            };

            if (isFirstPerson || Player.IsVisible && !IsFar)
            {
                _arms.Hold(HandPose.Lerp(GetHand(from.Left, true), GetHand(to.Left, true), share),
                    HandPose.Lerp(GetHand(from.Right, false), GetHand(to.Right, false), share), heading);
            }
        }

        public void PlaySounds()
        {
            if (_soundsPlayed < _sounds.Length && Elapsed >= _sounds[_soundsPlayed].Time)
            {
                SaniSounds.PlayHandling(_sounds[_soundsPlayed++].Name, Root.position);
            }
        }

        protected abstract Key GetStowed();

        /// <param name="sway">What walking does to it.</param>
        protected abstract Key GetCarried(Vector3 sway);

        protected abstract Key[] GetSetUpKeys(RigPose stand);

        /// <summary>The set-up in reverse, unless it depends on where they stand.</summary>
        protected virtual Key[] GetPackUpKeys(RigPose stand, float facing, Deployed deployed)
        {
            Key[] keys = GetSetUpKeys(stand);
            Array.Reverse(keys);
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i].Time = Kind.WorkSeconds - keys[i].Time;
            }

            return keys;
        }

        /// <summary>How it will stand on a spot.</summary>
        protected abstract RigPose GetStand(Vector3 spot, Quaternion facing);

        /// <returns>How the model as a whole is turned.</returns>
        protected abstract Quaternion PoseModel(Quaternion heading, in RigPose rig);

        /// <summary>Height of its lowest point, in the world.</summary>
        protected abstract float GetLowest();

        /// <summary>Another way to hold it that keeps it out of the ground.</summary>
        /// <param name="depth">How far it is in there, in metres.</param>
        protected virtual RigPose Raise(RigPose rig, float depth) => rig;

        protected abstract HandPose GetHand(in Hold hold, bool isLeft);

        /// <summary>Before the model goes back to its pool.</summary>
        protected abstract void ResetModel();

        protected virtual void Begin(Key[] keys)
        {
            _keys = keys;
            _from = _current;
            _from.Time = 0f;
            _lowestBefore = _lowest;
            _since = Time.time;
            _speed = 1f;
            _isStowing = false;
            _isPacking = false;
            _sounds = NoSounds;
            _soundsPlayed = 0;
        }

        private void Place(Vector3 point, float yaw, in RigPose rig)
        {
            Quaternion rotation = PoseModel(Quaternion.Euler(0f, yaw, 0f), rig);
            Root.SetPositionAndRotation(point - rotation * (_shift + Pivot), rotation);
        }

        private bool IsFar => Camera.main is { } camera && camera != null &&
                              Vector3.Distance(camera.transform.position, Player.Position) > ArmsDistance;

        private void GetKeys(out Key from, out Key to, out float share)
        {
            float time = Elapsed;
            from = _from;
            foreach (Key key in _keys ?? NoKeys)
            {
                if (time < key.Time)
                {
                    to = key;
                    share = GetShare(time, from, to);
                    return;
                }

                from = key;
            }

            to = from;
            share = 1f;
            if (_keys == null || _isPacking)
            {
                to = GetCarried(new Vector3(Mathf.Sin(_bobPhase) * 0.012f * _bob,
                    Mathf.Cos(_bobPhase * 2f) * 0.01f * _bob + Mathf.Sin(Time.time * 1.3f) * 0.003f, 0f));
                to.Time = _isPacking ? Kind.WorkSeconds : DrawSeconds;
                share = GetShare(time, from, to);
            }
        }

        // Clamps itself when the time is over.
        private static float GetShare(float time, in Key from, in Key to) =>
            Mathf.SmoothStep(0f, 1f, (time - from.Time) / (to.Time - from.Time));

        private Vector3 GetPoint(in Key key, Vector3 eyes, Quaternion heading) =>
            key.IsOnSpot ? _spot + Quaternion.Euler(0f, _facing, 0f) * key.Point : eyes + heading * key.Point;

        private float GetYaw(in Key key) => (key.IsOnSpot ? _facing : _heading) + key.Turn;

        public static Vector3 GetEyes(Player player, bool isFirstPerson)
        {
            Vector2 view = player.Rotation;
            return isFirstPerson
                ? player.CameraPosition.position
                : player.PlayerBones.Ribcage.Original.position + Quaternion.Euler(view.y, view.x, 0f) * EyeOffset;
        }

        private void Advance()
        {
            if (_advancedFrame == Time.frameCount)
            {
                return;
            }

            _advancedFrame = Time.frameCount;
            float yaw = Player.Rotation.x;
            float lag = Mathf.DeltaAngle(yaw, _heading) * Mathf.Exp(-TurnSpeed * Time.deltaTime);
            _heading = yaw + Mathf.Clamp(lag, -MaxLag, MaxLag);

            Vector3 velocity = Player.Velocity;
            float speed = new Vector2(velocity.x, velocity.z).magnitude;
            _bob = Mathf.MoveTowards(_bob, Mathf.Clamp(speed / 3f, 0f, 1.8f), 3f * Time.deltaTime);
            _bobPhase = (_bobPhase + Mathf.PI * Mathf.Clamp(speed / 0.8f, 0f, 3.5f) * Time.deltaTime) % (2f * Mathf.PI);

            Vector3 chest = Player.PlayerBones.Ribcage.Original.position + Vector3.down * 0.25f;
            float room = Physics.Raycast(chest, Quaternion.Euler(0f, yaw, 0f) * Vector3.forward, out RaycastHit hit, WallDistance,
                LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore)
                ? hit.distance
                : WallDistance;
            WallShare = Mathf.MoveTowards(WallShare, Mathf.InverseLerp(WallDistance, WallClose, room), 2.5f * Time.deltaTime);
        }

        /// <summary>One moment of a movement.</summary>
        protected struct Key
        {
            public float Time;

            /// <summary>Relative to where it is being set up, instead of to the eyes.</summary>
            public bool IsOnSpot;

            /// <summary>Where the <see cref="Pivot"/> is.</summary>
            public Vector3 Point;

            /// <summary>Degrees to the right.</summary>
            public float Turn;

            public RigPose Rig;
            public Hold Left;
            public Hold Right;
        }
    }

    internal sealed class HeldMortar : HeldItem
    {
        /// <summary>At normal speed; the server decides how fast it goes.</summary>
        public const float SetUpSeconds = 4f;

        /// <summary>When the barrel is pushed over onto its feet.</summary>
        public const float PushStart = 2.5f;

        public const float PushEnd = 3.25f;

        // The barrel only follows part of your view up and down.
        private const float ViewShare = 0.5f;

        // From the breech to what hangs lowest at the front, in metres.
        private const float FrontLength = 1.4f;

        private static readonly Hold LeftCarry = new() { Part = HoldPart.Barrel, Along = 0.86f, Side = -20f, Radius = 0.09f, Twist = 30f };
        private static readonly Hold RightCarry = new() { Part = HoldPart.Barrel, Along = 0.45f, Side = 75f, Radius = 0.09f };
        private static readonly Hold LeftUpright = new() { Part = HoldPart.Barrel, Along = 0.7f, Side = -100f, Radius = 0.09f };
        private static readonly Hold RightUpright = new() { Part = HoldPart.Barrel, Along = 0.9f, Side = 155f, Radius = 0.09f };
        private static readonly Hold OnLeg = new() { Part = HoldPart.LeftLeg, Along = 0.3f, Side = 180f, Radius = 0.03f };

        // Packing it up, the feet swing away from you as the barrel comes up, unless they point away enough already.
        private const float MaxTurn = 60f;

        // Upright behind your shoulder, on its way to your back.
        private static readonly Key Stowed = new() { Point = new(0.42f, -0.9f, -0.6f), Rig = RigPose.GetFolded(80f) };

        private static readonly Key Carried = new()
        {
            Point = new(0.27f, -0.42f, -0.5f), Turn = -5f, Rig = RigPose.GetFolded(6f), Left = LeftCarry, Right = RightCarry
        };

        // Upright, in front of a wall.
        private static readonly Key Raised = new()
        {
            Point = new(0.26f, -0.85f, 0.12f), Turn = 0f, Rig = RigPose.GetFolded(86f), Left = LeftUpright, Right = RightUpright
        };

        private readonly MortarRig _rig;

        public HeldMortar(Player player) : base(player, Deployable.Mortar) => _rig = new MortarRig(Rig);

        protected override Vector3 Pivot => MortarRig.Ball;

        protected override (float, string)[] SetUpSounds { get; } = { (1f, "plate"), (1.5f, "legs"), (PushEnd, "feet") };

        protected override (float, string)[] PackUpSounds { get; } = { (SetUpSeconds - PushEnd, "feet"), (1.85f, "legs"), (3f, "plate") };

        protected override Key GetStowed() => Stowed;

        protected override Key GetCarried(Vector3 sway)
        {
            float pitch = Player.Rotation.y * ViewShare * (1f - WallShare);
            Key key = Carried;
            key.Turn = Mathf.Lerp(Carried.Turn, Raised.Turn, WallShare);
            key.Point = Quaternion.Euler(pitch, 0f, 0f) * Vector3.Lerp(Carried.Point, Raised.Point, WallShare) + sway;
            key.Rig = RigPose.GetFolded(Mathf.Lerp(Carried.Rig.Elevation, Raised.Rig.Elevation, WallShare) - pitch);
            if (WallShare > 0.5f)
            {
                key.Left = Raised.Left;
                key.Right = Raised.Right;
            }

            return key;
        }

        protected override Key[] GetSetUpKeys(RigPose stand)
        {
            RigPose upright = RigPose.GetFolded(92f);
            upright.Plate = stand.Plate;
            RigPose spread = upright;
            spread.Legs = 1f;
            return new[]
            {
                new Key { Time = 0.75f, IsOnSpot = true, Point = new(0f, 0.32f, -0.05f), Rig = RigPose.GetFolded(88f), Left = LeftUpright, Right = RightUpright },
                new Key { Time = 1f, IsOnSpot = true, Point = MortarRig.Ball, Rig = upright, Left = LeftUpright, Right = RightUpright },
                new Key { Time = 1.45f, IsOnSpot = true, Point = MortarRig.Ball, Rig = upright, Left = OnLeg, Right = RightUpright },
                new Key { Time = 2.15f, IsOnSpot = true, Point = MortarRig.Ball, Rig = spread, Left = OnLeg, Right = RightUpright },
                new Key { Time = PushStart, IsOnSpot = true, Point = MortarRig.Ball, Rig = spread, Left = LeftUpright, Right = RightUpright },
                new Key { Time = PushEnd, IsOnSpot = true, Point = MortarRig.Ball, Rig = stand, Left = LeftUpright, Right = RightUpright },
                new Key { Time = 3.55f, IsOnSpot = true, Point = MortarRig.Ball, Rig = stand, Left = LeftUpright, Right = RightUpright },
                new Key { Time = SetUpSeconds, IsOnSpot = true, Point = MortarRig.Ball, Rig = stand }
            };
        }

        protected override Key[] GetPackUpKeys(RigPose stand, float facing, Deployed deployed)
        {
            // All turns are as they see it from where they stand.
            float turn = deployed is DeployedMortar mortar ? Mathf.DeltaAngle(facing, mortar.Yaw) : 0f;
            float turned = Mathf.Clamp(turn, -MaxTurn, MaxTurn);
            float lifted = Mathf.Lerp(turned, Carried.Turn, 0.35f);

            // The hand on the side of the legs folds them, while the other one holds the barrel higher up.
            bool isLeft = turn <= 0f;
            var onLeg = new Hold { Part = isLeft ? HoldPart.LeftLeg : HoldPart.RightLeg, Along = 0.4f, Side = isLeft ? 150f : 210f, Radius = 0.03f };
            Key At(float time, float at, RigPose rig, float left, float right) => new()
            {
                Time = time, IsOnSpot = true, Point = MortarRig.Ball, Turn = at, Rig = rig,
                Left = new Hold { Part = HoldPart.Barrel, Along = left, Side = 260f - at, Radius = 0.09f },
                Right = new Hold { Part = HoldPart.Barrel, Along = right, Side = 100f - at, Radius = 0.09f }
            };
            Key Upright(float time, RigPose rig) => At(time, turned, rig, isLeft ? 0.7f : 0.9f, isLeft ? 0.9f : 0.7f);

            // From the side, the barrel leans across your view: the hand on that side takes the top, so that no arm crosses it.
            float across = 0.1f * (1f - 2f * Mathf.Abs(turned) / MaxTurn) * (isLeft ? -1f : 1f);
            Key Leaning(float time) => At(time, turn, stand, 0.8f + across, 0.8f - across);
            Key WithLeg(Key key)
            {
                if (isLeft)
                {
                    key.Left = onLeg;
                }
                else
                {
                    key.Right = onLeg;
                }

                return key;
            }

            // The baseplate stays where it is until it is lifted.
            RigPose upright = RigPose.GetFolded(92f);
            upright.Plate = Quaternion.Euler(0f, turn - turned, 0f) * stand.Plate;
            RigPose spread = upright;
            spread.Legs = 1f;
            Key lift = At(3.25f, lifted, RigPose.GetFolded(88f), 0.75f, 0.5f);
            lift.Point = new Vector3(0f, 0.32f, -0.05f);
            return new[]
            {
                new Key { IsOnSpot = true, Point = MortarRig.Ball, Turn = turn, Rig = stand },
                Leaning(0.45f),
                Leaning(SetUpSeconds - PushEnd),
                Upright(SetUpSeconds - PushStart, spread),
                WithLeg(Upright(1.85f, spread)),
                WithLeg(Upright(2.55f, upright)),
                At(3f, turned, upright, 0.75f, 0.5f),
                lift
            };
        }

        protected override RigPose GetStand(Vector3 spot, Quaternion facing) => DeployedMortar.GetStand(spot, facing);

        protected override Quaternion PoseModel(Quaternion heading, in RigPose rig)
        {
            _rig.Pose(rig);
            return heading;
        }

        protected override float GetLowest() => _rig.GetLowest();

        /// <summary>Muzzle up, unless it points up already and the rear end is what is in the ground.</summary>
        protected override RigPose Raise(RigPose rig, float depth)
        {
            float turn = Mathf.Min(depth / FrontLength * Mathf.Rad2Deg, 40f) * Mathf.InverseLerp(50f, 20f, rig.Elevation);
            rig.Elevation += turn;
            rig.Plate = Quaternion.Euler(-turn, 0f, 0f) * rig.Plate;
            return rig;
        }

        protected override HandPose GetHand(in Hold hold, bool isLeft) => _rig.GetHand(hold, isLeft);

        protected override void ResetModel() => _rig.Reset();
    }

    internal sealed class HeldCrate : HeldItem
    {
        public const float SetUpSeconds = 1.6f;

        private const float DownSeconds = 1f;
        private const float LidSeconds = 0.4f;

        // It stays level, and only moves a little when you look up or down.
        private const float ViewShare = 0.3f;

        // Fingers under the cleats on both ends, in the model's own axes.
        private static readonly Vector3 Grip = new(-0.03f, 0.28f, 0.475f);
        private static readonly Vector3 Fingers = new(0.8f, -0.6f, 0f);
        private const float GripRadius = 0.075f;

        private static readonly Hold OnCleat = new() { Part = HoldPart.Cleat };
        private static readonly RigPose Level = new() { Plate = Quaternion.identity };

        // Past your hip towards your backpack, lengthways.
        private static readonly Key Stowed = new() { Point = new(0.5f, -0.8f, -0.55f), Rig = Level };
        private static readonly Vector3 Carried = new(0f, -0.71f, 0.52f);
        private static readonly Vector3 AtWall = new(0f, -0.78f, 0.4f);

        private readonly CrateModel _model;
        private bool _isClosing;

        public HeldCrate(Player player) : base(player, Deployable.Crate) => _model = new CrateModel(Rig);

        protected override Vector3 Pivot => Vector3.zero;

        protected override (float, string)[] SetUpSounds { get; } = { (DownSeconds, "crate") };

        protected override (float, string)[] PackUpSounds { get; } = { (SetUpSeconds - DownSeconds, "crate") };

        public override void PackUp(Vector3 spot, float facing, Deployed deployed)
        {
            base.PackUp(spot, facing, deployed);
            if (deployed is DeployedCrate { IsOpen: true } crate)
            {
                _isClosing = true;
                _model.SetLid(1f);
                _model.ShowRounds(crate.RoundsLeft);
            }
        }

        protected override Key GetStowed() => Stowed;

        protected override Key GetCarried(Vector3 sway)
        {
            return new Key
            {
                Point = Quaternion.Euler(Player.Rotation.y * ViewShare, 0f, 0f) * Vector3.Lerp(Carried, AtWall, WallShare) + sway,
                Turn = CrateDeployable.Turn, Rig = Level, Left = OnCleat, Right = OnCleat
            };
        }

        protected override Key[] GetSetUpKeys(RigPose stand)
        {
            var lifted = new Key
            {
                Time = 0.55f, IsOnSpot = true, Point = new(0f, 0.28f, -0.08f), Turn = CrateDeployable.Turn, Rig = Level,
                Left = OnCleat, Right = OnCleat
            };
            Key down = lifted;
            down.Time = DownSeconds;
            down.Point = Vector3.zero;
            down.Rig = stand;
            Key held = down;
            held.Time = 1.2f;
            Key done = down;
            done.Time = SetUpSeconds;
            done.Left = done.Right = default;
            return new[] { lifted, down, held, done };
        }

        protected override RigPose GetStand(Vector3 spot, Quaternion facing) =>
            new() { Plate = GetTilt(Kind.GetRotation(spot, facing), facing) };

        /// <summary>How far the ground turns it away from standing level.</summary>
        public static Quaternion GetTilt(Quaternion rotation, Quaternion facing) =>
            Quaternion.Inverse(facing * Quaternion.Euler(0f, CrateDeployable.Turn, 0f)) * rotation;

        protected override Quaternion PoseModel(Quaternion heading, in RigPose rig)
        {
            if (_isClosing)
            {
                float open = 1f - Elapsed / LidSeconds;
                _model.SetLid(open);
                _isClosing = open > 0f;
            }

            return heading * rig.Plate;
        }

        protected override float GetLowest() => Rig.position.y;

        protected override HandPose GetHand(in Hold hold, bool isLeft)
        {
            if (hold.Part != HoldPart.Cleat)
            {
                return default;
            }

            // Its z points to your left.
            float side = isLeft ? 1f : -1f;
            return new HandPose
            {
                Palm = Rig.TransformPoint(new Vector3(Grip.x, Grip.y, Grip.z * side)),
                Rotation = Rig.rotation * Quaternion.LookRotation(Fingers, Vector3.back * side),
                Radius = GripRadius,
                Weight = 1f
            };
        }

        protected override void Begin(Key[] keys)
        {
            base.Begin(keys);
            _isClosing = false;
            _model.SetLid(0f);
        }

        protected override void ResetModel() => _model.Reset();
    }

    /// <summary>A round in someone's hands, on its way into the barrel.</summary>
    internal sealed class LoadingRound
    {
        /// <summary>How far the middle of the round is above the muzzle when they let go: its fins are in the barrel.</summary>
        public const float SeatHeight = 0.26f;

        // Its fins just clear the muzzle.
        private const float LiftHeight = 0.345f;
        private const float LetGoSeconds = 0.35f;

        // Where they stand beside the barrel, seen from the ground under the muzzle.
        private static readonly Vector3 Stand = new(-0.42f, 0f, -0.2f);
        private static readonly float StandYaw = Mathf.Atan2(-Stand.x, -Stand.z) * Mathf.Rad2Deg;

        // Looking up brings the eyes down and back, and they are a little to the right of the feet.
        private const float EyeHeight = 1.5f;
        private const float EyeYaw = -14f;
        private const float MaxLookUp = 26f;

        // Seen from the eyes: out of sight, and in front of the chest.
        private static readonly Vector3 Low = new(0.05f, -1f, 0.3f);
        private static readonly Vector3 Chest = new(0f, -0.4f, 0.38f);
        private const float ViewShare = 0.6f;

        // By the narrow part above the fins, the left hand a little higher than the right one.
        private const float LeftGrip = -0.08f;
        private const float RightGrip = -0.14f;
        private const float GripRadius = 0.04f;
        private const float OpenRadius = 0.2f;
        private const float GripTilt = 35f;

        // At which share of the time it is where.
        private const float ChestAt = 0.42f;
        private const float BesideAt = 0.68f;
        private const float AboveAt = 0.8f;
        private const float SeatedAt = 0.95f;
        private const float GraspedAt = 0.2f;

        private static readonly Dictionary<string, LoadingRound> Loading = new();

        private readonly string _playerId;
        private readonly GameObject _model;
        private readonly Vector3 _muzzle;
        private readonly Vector3 _bore;
        private Arms _arms;

        public LoadingRound(Player player, GameObject model, in Trajectory path)
        {
            _playerId = player.ProfileId;
            _model = model;
            _muzzle = path.Start;
            _bore = path.GetDirection(0f);
            End(_playerId);
            Loading[_playerId] = this;
        }

        /// <summary>Since they began, in seconds.</summary>
        public float Elapsed { get; set; }

        private static float Seconds => SaniSettings.Current.Mortar.LoadSeconds;

        /// <summary>Where you stand to load, in the mortar's own axes.</summary>
        public static Vector3 GetSpot(float elevation) => new(Stand.x, 0f, MortarRig.GetMuzzle(elevation).z + Stand.z);

        /// <summary>Where you look then: degrees to the right of the mortar, and down.</summary>
        /// <param name="elevation">Of the barrel.</param>
        /// <param name="height">Of your feet above the mortar's.</param>
        public static Vector2 GetView(float elevation, float height)
        {
            Vector3 round = MortarRig.GetMuzzle(elevation) + MortarRig.GetBore(elevation) * SeatHeight;
            float pitch = Mathf.Atan2(height + EyeHeight - round.y, Stand.magnitude) * Mathf.Rad2Deg;
            return new Vector2(StandYaw + EyeYaw, Mathf.Clamp(pitch, -MaxLookUp, 30f));
        }

        /// <summary>After the game has posed the body for this frame.</summary>
        public static void Pose(Player player, bool isFirstPerson)
        {
            if (Loading.Count == 0 || !Loading.TryGetValue(player.ProfileId, out LoadingRound round))
            {
                return;
            }

            try
            {
                round.Update(player, isFirstPerson);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Could not show someone loading: {ex}");
                round.End();
            }
        }

        public static void End(string playerId)
        {
            if (Loading.TryGetValue(playerId, out LoadingRound round))
            {
                round.End();
            }
        }

        /// <summary>Gives the arms back to the game.</summary>
        public void End()
        {
            _arms?.Release();
            _arms = null;
            if (Loading.TryGetValue(_playerId, out LoadingRound current) && current == this)
            {
                Loading.Remove(_playerId);
            }
        }

        private void Update(Player player, bool isFirstPerson)
        {
            float letGo = Mathf.Clamp01((Elapsed - Seconds) / LetGoSeconds);
            if (letGo >= 1f)
            {
                End();
                return;
            }

            float share = Mathf.Clamp01(Elapsed / Seconds);
            Quaternion heading = Quaternion.Euler(0f, player.Rotation.x, 0f);
            (Vector3 middle, Vector3 axis) = GetPlace(share, HeldItem.GetEyes(player, isFirstPerson), heading, player.Rotation.y);
            Vector3 forward = heading * Vector3.forward;
            if (letGo <= 0f)
            {
                _model.SetActive(true);
                _model.transform.SetPositionAndRotation(middle, Quaternion.LookRotation(axis, -forward));
            }

            // Until what they carried before is put away, the arms are not free.
            if (HeldItems.HasModel(_playerId) || !isFirstPerson && !player.IsVisible)
            {
                return;
            }

            _arms ??= new Arms(player);
            Vector3 away = Vector3.ProjectOnPlane(forward, axis).normalized;
            Vector3 right = Vector3.Cross(axis, away);
            float weight = Mathf.SmoothStep(0f, 1f, share / GraspedAt) * Mathf.SmoothStep(1f, 0f, letGo);
            _arms.Hold(GetHand(middle + axis * LeftGrip, right, away, axis, letGo, weight),
                GetHand(middle + axis * RightGrip, -right, away, axis, letGo, weight), heading, true);
        }

        /// <summary>Around the round from one side, with the fingers pointing away from them and up.</summary>
        private static HandPose GetHand(Vector3 center, Vector3 inwards, Vector3 away, Vector3 axis, float letGo, float weight)
        {
            float radius = Mathf.Lerp(GripRadius, OpenRadius, letGo);
            Vector3 fingers = Quaternion.AngleAxis(GripTilt, Vector3.Cross(away, axis)) * away;
            return new HandPose
            {
                Palm = center - inwards * radius,
                Rotation = Quaternion.LookRotation(fingers, inwards),
                Radius = radius,
                Weight = weight
            };
        }

        /// <returns>The middle of the round, and where its nose points.</returns>
        private (Vector3 Middle, Vector3 Axis) GetPlace(float share, Vector3 eyes, Quaternion heading, float pitch)
        {
            Vector3 mortar = Quaternion.LookRotation(SaniHud.Flatten(_bore)) * Quaternion.Euler(0f, StandYaw, 0f) * Vector3.forward;
            var low = (eyes + heading * Low, heading * new Vector3(0f, 1f, -0.2f));
            var chest = (eyes + heading * Quaternion.Euler(pitch * ViewShare, 0f, 0f) * Chest, heading * new Vector3(0f, 1f, -0.25f));
            var beside = (_muzzle + _bore * (LiftHeight + 0.01f) - mortar * 0.13f, _bore + Vector3.up * 0.4f);
            var above = (_muzzle + _bore * LiftHeight, _bore);
            var seated = (_muzzle + _bore * SeatHeight, _bore);
            return share switch
            {
                < ChestAt => Blend(low, chest, share / ChestAt),
                < BesideAt => Blend(chest, beside, Mathf.InverseLerp(ChestAt, BesideAt, share)),
                < AboveAt => Blend(beside, above, Mathf.InverseLerp(BesideAt, AboveAt, share)),
                _ => Blend(above, seated, Mathf.InverseLerp(AboveAt, SeatedAt, share))
            };
        }

        private static (Vector3, Vector3) Blend((Vector3 Middle, Vector3 Axis) from, (Vector3 Middle, Vector3 Axis) to, float share)
        {
            share = Mathf.SmoothStep(0f, 1f, share);
            return (Vector3.Lerp(from.Middle, to.Middle, share), Vector3.Slerp(from.Axis.normalized, to.Axis.normalized, share));
        }
    }

    /// <summary>A mortar on someone's sling or back: the baseplate against them, the folded rest behind it.</summary>
    internal static class SlungMortar
    {
        private static readonly EquipmentSlot[] Slots = { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon };

        // The upper spine bone points down with x and to the front with y. This looks back from it, with y up.
        private static readonly Quaternion Behind = Quaternion.LookRotation(Vector3.down, Vector3.left);

        // Behind the spine, and behind a backpack.
        private const float Distance = 0.24f;
        private const float PackDistance = 0.5f;

        private const float Tilt = 35f;

        // The point of the barrel in the middle of the back, in metres from the breech.
        private const float Middle = 0.75f;

        public static void Attach(PlayerBody.SlotView view, PlayerBody body)
        {
            Transform model = view.Model.transform;
            Transform rig = model.Find("rig");
            new MortarRig(rig).Pose(RigPose.Slung);

            float tilt = view.EquipmentSlot == EquipmentSlot.FirstPrimaryWeapon ? Tilt : -Tilt;
            Quaternion rotation = Behind * Quaternion.Euler(0f, 0f, tilt);
            float distance = view._backpackSlot?.ContainedItem != null ? PackDistance : Distance;
            model.SetParent(body.PlayerBones.Spine3.Original, false);
            model.SetLocalPositionAndRotation(
                Behind * Vector3.forward * distance - rotation * (rig.localPosition + MortarRig.Ball + Vector3.up * Middle), rotation);

            // The game does the same with your weapons, and undoes it.
            if (body._isYourPlayer)
            {
                foreach (Renderer renderer in view._renderers)
                {
                    renderer.enabled = false;
                }
            }

            if (HeldItems.IsHeldBy(body, view._item))
            {
                view.Model.SetActive(false);
            }
        }

        /// <summary>Before the model goes back to its pool.</summary>
        public static void Detach(PlayerBody.SlotView view)
        {
            if (view.Model != null && IsMortar(view.Model))
            {
                new MortarRig(view.Model.transform.Find("rig")).Reset();
            }
        }

        public static void Show(Player player, string itemId, bool isShown)
        {
            foreach (EquipmentSlot slot in Slots.Where(slot => player.PlayerBody.SlotViews.ContainsKey(slot)))
            {
                PlayerBody.SlotView view = player.PlayerBody.SlotViews.GetByKey(slot);
                if (view.Model != null && view._item?.Id == itemId)
                {
                    view.Model.SetActive(isShown);
                }
            }
        }

        private static bool IsMortar(GameObject model) => model.transform.Find("rig/barrel") != null;
    }

    internal enum HoldPart
    {
        None,
        Barrel,
        LeftLeg,
        RightLeg,

        /// <summary>At the ends of a crate.</summary>
        Cleat
    }

    /// <summary>A place on a mortar or a crate to hold on to.</summary>
    internal struct Hold
    {
        public HoldPart Part;

        /// <summary>Metres from the breech, or from the top of the leg. This and the rest are for the mortar.</summary>
        public float Along;

        /// <summary>Degrees around the part: 0 is the side of the bipod's feet, 90 the right.</summary>
        public float Side;

        public float Radius;

        /// <summary>Degrees the hand is turned on the surface.</summary>
        public float Twist;
    }

    /// <summary>Where a hand goes: z along the fingers, y the way the palm faces.</summary>
    internal struct HandPose
    {
        public Vector3 Palm;
        public Quaternion Rotation;

        /// <summary>Of what the fingers close around, in metres.</summary>
        public float Radius;

        /// <summary>0 leaves the arm to the game.</summary>
        public float Weight;

        public static HandPose Lerp(in HandPose a, in HandPose b, float share)
        {
            HandPose from = a.Weight > 0f ? a : b, to = b.Weight > 0f ? b : a;
            return new HandPose
            {
                Palm = Vector3.Lerp(from.Palm, to.Palm, share),
                Rotation = from.Weight > 0f ? Quaternion.Slerp(from.Rotation, to.Rotation, share) : Quaternion.identity,
                Radius = Mathf.Lerp(from.Radius, to.Radius, share),
                Weight = Mathf.Lerp(a.Weight, b.Weight, share)
            };
        }
    }

    /// <summary>Puts a player's hands on what they hold.</summary>
    internal sealed class Arms
    {
        private readonly Arm _left;
        private readonly Arm _right;

        public Arms(Player player)
        {
            LimbIK[] limbs = player._limbs;
            if (limbs != null && limbs.Length >= 2)
            {
                _left = Arm.Create(limbs[0].solver, true);
                _right = Arm.Create(limbs[1].solver, false);
            }
        }

        /// <param name="heading">Where they are facing.</param>
        /// <param name="isOverhead">They reach up, which would bring their shoulders in front of their face.</param>
        public void Hold(in HandPose left, in HandPose right, Quaternion heading, bool isOverhead = false)
        {
            _left?.Hold(left, heading, isOverhead);
            _right?.Hold(right, heading, isOverhead);
        }

        public void Release()
        {
            _left?.Release();
            _right?.Release();
        }

        private sealed class Arm
        {
            // From the wrist to the middle of the palm, in metres.
            private const float PalmReach = 0.09f;
            private const float PalmDepth = 0.035f;

            // How far a shoulder gives when the arm is too short.
            private const float MinLean = 0.005f;
            private const float MaxLean = 0.25f;

            // From the middle of the palm to the middle of each finger joint, and how far each one bends.
            private static readonly float[] JointReach = { 0.067f, 0.102f, 0.125f };
            private static readonly float[] MaxBend = { 75f, 135f, 160f };
            private const float ThumbSwing = 35f;

            // Where the elbow points, seen from the shoulder of someone who faces along z.
            private static readonly Vector3 LeftElbow = new(-0.35f, -1f, -0.1f);
            private static readonly Vector3 RightElbow = new(0.6f, -0.6f, -0.8f);

            private readonly IKSolverLimb _solver;
            private readonly Vector3 _weights;
            private readonly Transform _shoulder;
            private readonly Transform _wrist;
            private readonly Transform _elbowGoal;
            private readonly Vector3 _elbowRest;
            private readonly bool _isLeft;
            private readonly Transform[][] _digits = new Transform[5][];

            // In the wrist's own space: z along the fingers, y out of the palm.
            private readonly Quaternion _basis;

            private Vector3 _shoulderRest;
            private bool _isLeaning;

            private Arm(IKSolverLimb solver, bool isLeft)
            {
                _solver = solver;
                _weights = new Vector3(solver.IKPositionWeight, solver.IKRotationWeight, solver.maintainRotationWeight);
                _shoulder = solver.bone1.transform;
                _wrist = solver.bone3.transform;
                _elbowGoal = solver.bendGoal;
                _elbowRest = _elbowGoal.localPosition;
                _isLeft = isLeft;
                for (int digit = 0; digit < 5; digit++)
                {
                    _digits[digit] = GetDigit(_wrist, (char)('1' + digit));
                }

                Vector3 fingers = Vector3.zero;
                for (int digit = 1; digit < 5; digit++)
                {
                    fingers += _digits[digit][0].localPosition.normalized;
                }

                Vector3 across = _digits[1][0].localPosition - _digits[4][0].localPosition;
                _basis = Quaternion.LookRotation(fingers, Vector3.Cross(fingers, across) * (isLeft ? -1f : 1f));
            }

            public static Arm Create(IKSolverLimb solver, bool isLeft)
            {
                try
                {
                    return new Arm(solver, isLeft);
                }
                catch (NullReferenceException)
                {
                    Plugin.Log.LogWarning("This body has other hands than expected, they will not hold anything");
                    return null;
                }
            }

            public void Hold(in HandPose hand, Quaternion heading, bool isOverhead)
            {
                Reset();
                if (hand.Weight <= 0f)
                {
                    return;
                }

                Vector3 fingers = hand.Rotation * Vector3.forward;
                Vector3 palm = hand.Rotation * Vector3.up;
                _solver.IKPosition = hand.Palm - fingers * PalmReach - palm * PalmDepth;
                _solver.IKRotation = hand.Rotation * Quaternion.Inverse(_basis);
                if (isOverhead)
                {
                    Shrug(heading * Vector3.right, hand.Weight);
                }

                _elbowGoal.position = _shoulder.position + heading * (_isLeft ? LeftElbow : RightElbow);
                SetWeights(new Vector3(hand.Weight, hand.Weight, 0f));
                _solver.Update();

                Vector3 missing = _solver.IKPosition - _wrist.position;
                if (hand.Weight >= 1f && missing.magnitude > MinLean)
                {
                    Lean(Vector3.ClampMagnitude(missing, MaxLean));
                }

                // The game may solve them once more, which must not move them.
                SetWeights(Vector3.zero);
                Close(fingers, palm, hand.Radius, hand.Weight);
            }

            /// <summary>Lifts the shoulder just enough for the arm to reach, without moving it sideways.</summary>
            private void Shrug(Vector3 right, float weight)
            {
                Vector3 elbow = _solver.bone2.transform.position;
                float length = Vector3.Distance(_shoulder.position, elbow) + Vector3.Distance(elbow, _wrist.position) - 0.002f;
                Vector3 way = _solver.IKPosition - _shoulder.position;
                if (way.magnitude <= length)
                {
                    return;
                }

                Vector3 forward = Vector3.ProjectOnPlane(way, right);
                float sideways = way.sqrMagnitude - forward.sqrMagnitude;
                float lean = forward.magnitude - Mathf.Sqrt(Mathf.Max(length * length - sideways, 0f));
                Lean(forward.normalized * (Mathf.Min(lean, MaxLean) * weight));
            }

            private void Lean(Vector3 step)
            {
                if (!_isLeaning)
                {
                    _shoulderRest = _shoulder.localPosition;
                    _isLeaning = true;
                }

                _shoulder.position += step;
            }

            public void Release()
            {
                if (_shoulder != null)
                {
                    Reset();
                }
            }

            private void Reset()
            {
                SetWeights(_weights);
                _elbowGoal.localPosition = _elbowRest;
                if (_isLeaning)
                {
                    _shoulder.localPosition = _shoulderRest;
                    _isLeaning = false;
                }
            }

            private void SetWeights(Vector3 weights)
            {
                _solver.IKPositionWeight = weights.x;
                _solver.IKRotationWeight = weights.y;
                _solver.maintainRotationWeight = weights.z;
            }

            private void Close(Vector3 fingers, Vector3 palm, float radius, float weight)
            {
                for (int digit = 1; digit < 5; digit++)
                {
                    Vector3 last = Vector3.zero;
                    for (int joint = 0; joint < 3; joint++)
                    {
                        Transform bone = _digits[digit][joint];
                        if (bone == null)
                        {
                            break;
                        }

                        // The last joint has no next bone; it carries on the way the bone before it pointed.
                        Vector3 current = joint < 2 && _digits[digit][joint + 1] is { } next ? GetDirection(bone, next) : last;
                        float bend = Mathf.Min(JointReach[joint] / radius, MaxBend[joint] * Mathf.Deg2Rad);
                        Vector3 wanted = fingers * Mathf.Cos(bend) + palm * Mathf.Sin(bend);
                        Turn(bone, Quaternion.FromToRotation(current, wanted), weight);
                        last = wanted;
                    }
                }

                Transform root = _digits[0][0];
                if (_digits[0][1] is { } tip)
                {
                    Vector3 thumb = Vector3.Cross(palm, fingers) * (_isLeft ? -1f : 1f);
                    Quaternion swing = Quaternion.FromToRotation(GetDirection(root, tip), thumb + palm * 0.5f + fingers * 0.35f);
                    Turn(root, Quaternion.RotateTowards(Quaternion.identity, swing, ThumbSwing), weight);
                }
            }

            private static void Turn(Transform bone, Quaternion turn, float weight)
            {
                bone.rotation = Quaternion.Slerp(Quaternion.identity, turn, weight) * bone.rotation;
            }

            private static Vector3 GetDirection(Transform bone, Transform next) =>
                bone.rotation * bone.InverseTransformPoint(next.position);

            /// <summary>The bones of a finger, such as "Base HumanRDigit21": finger 2, joint 1.</summary>
            private static Transform[] GetDigit(Transform bone, char digit)
            {
                var joints = new Transform[3];
                for (int joint = 0; joint < 3 && bone != null; joint++)
                {
                    Transform parent = bone;
                    bone = null;
                    for (int i = 0; i < parent.childCount && bone == null; i++)
                    {
                        Transform child = parent.GetChild(i);
                        int at = child.name.IndexOf("Digit", StringComparison.Ordinal);
                        if (at >= 0 && at + 5 < child.name.Length && child.name[at + 5] == digit)
                        {
                            bone = child;
                        }
                    }

                    joints[joint] = bone;
                }

                return joints;
            }
        }
    }
}
