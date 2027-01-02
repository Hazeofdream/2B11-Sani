using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;
using UnityEngine.AI;

namespace Sani.Client
{
    /// <summary>Every mortar that is set up in this raid, who is on it, and the rounds in the air.</summary>
    public static class MortarManager
    {
        private const float CheckSeconds = 1f;
        private const float ExpectSeconds = 30f;

        private static readonly Dictionary<string, DeployedMortar> Mortars = new();
        private static readonly List<MortarShell> Rounds = new();

        // The host can tell us about a mortar before its loot has arrived.
        private static readonly Dictionary<string, (MortarState State, float Until)> Expected = new();

        private static GameWorld _world;
        private static float _nextCheck;

        /// <summary>Null without Fika.</summary>
        public static ISaniNetwork Network { get; set; }

        public static IEnumerable<MortarState> States => Mortars.Values.Select(GetState);

        internal static bool IsHost => Network == null || Network.IsHost;

        internal static IReadOnlyList<MortarShell> Shells => Rounds;

        internal static void Update()
        {
            UpdateWorld();
            if (_world == null)
            {
                return;
            }

            if (Time.time >= _nextCheck)
            {
                _nextCheck = Time.time + CheckSeconds;
                Check();
            }

            foreach (DeployedMortar mortar in Mortars.Values)
            {
                if (mortar.Loot == null)
                {
                    continue;
                }

                if (mortar != MortarOperator.Mortar)
                {
                    mortar.Follow(Time.deltaTime);
                }

                bool isHeld = HeldItems.IsHeld(mortar.Id);
                if (mortar.IsHidden != isHeld)
                {
                    mortar.IsHidden = isHeld;
                    UpdateMenu();
                }

                mortar.UpdateBody();
            }

            CrateManager.Update();
            HeldItems.Update();

            for (int i = Rounds.Count - 1; i >= 0; i--)
            {
                if (!Rounds[i].Update(Time.deltaTime))
                {
                    Rounds.RemoveAt(i);
                }
            }
        }

        /// <summary>Forgets everything of the previous raid.</summary>
        internal static void UpdateWorld()
        {
            GameWorld world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            // To Unity, a world that was destroyed equals none.
            if (world?.Pointer != _world?.Pointer)
            {
                _world = world;
                Clear();
            }
        }

        /// <summary>The nearest one, if any is that close.</summary>
        internal static DeployedMortar FindNear(Vector3 position, float distance)
        {
            return Mortars.Values.Where(mortar => mortar.Loot != null && Vector3.Distance(mortar.Origin, position) <= distance)
                .OrderBy(mortar => Vector3.Distance(mortar.Origin, position)).FirstOrDefault();
        }

        internal static DeployedMortar Find(LootItem loot)
        {
            return loot != null && loot.ItemId != null ? Find(loot.ItemId) : null;
        }

        internal static DeployedMortar Find(string id) => Mortars.TryGetValue(id, out DeployedMortar mortar) ? mortar : null;

        internal static void OnPlaced(LootItem loot)
        {
            if (Mortars.Remove(loot.ItemId, out DeployedMortar previous))
            {
                previous.Remove();
            }

            HeldItems.OnPlaced(loot.ItemId);
            Mortars[loot.ItemId] = new DeployedMortar(loot);
            if (Expected.Remove(loot.ItemId, out var expected))
            {
                OnState(expected.State);
            }
        }

        internal static void OnRemoved(LootItem loot)
        {
            DeployedMortar mortar = Find(loot);
            if (mortar != null)
            {
                Mortars.Remove(mortar.Id);
                mortar.Remove();
            }
        }

        internal static void RequestUse(DeployedMortar mortar, bool use)
        {
            string playerId = GamePlayerOwner.MyPlayer.ProfileId;
            if (IsHost)
            {
                OnUseRequested(mortar.Id, playerId, use);
            }
            else
            {
                Network.RequestUse(mortar.Id, playerId, use);
            }
        }

        internal static void Fire(MortarShot shot)
        {
            OnShot(shot);
            Network?.SendShot(shot);
        }

        /// <summary>Host only: the first to ask gets it.</summary>
        public static void OnUseRequested(string mortarId, string playerId, bool use)
        {
            if (Mortars.TryGetValue(mortarId, out DeployedMortar mortar) &&
                mortar.OperatorId == (use ? "" : playerId) && !(use && HeldItems.IsHeld(mortarId)))
            {
                SetOperator(mortar, use ? playerId : "");
            }
        }

        /// <summary>Host only: someone lost the connection, but their character is still there.</summary>
        public static void OnPlayerLeft(string playerId)
        {
            HeldItems.Hold(new HoldState { PlayerId = playerId, ItemId = "" });
            foreach (DeployedMortar mortar in Mortars.Values)
            {
                OnUseRequested(mortar.Id, playerId, false);
            }
        }

        public static void OnState(MortarState state)
        {
            if (!Mortars.TryGetValue(state.MortarId, out DeployedMortar mortar))
            {
                Expected[state.MortarId] = (state, Time.time + ExpectSeconds);
                return;
            }

            Player player = GamePlayerOwner.MyPlayer;
            mortar.OperatorId = state.OperatorId;
            bool isMine = player != null && state.OperatorId == player.ProfileId;
            if (isMine && !MortarOperator.IsActive)
            {
                MortarOperator.Enter(mortar);
            }
            else if (!isMine)
            {
                if (MortarOperator.Mortar == mortar)
                {
                    MortarOperator.Leave();
                }

                mortar.SetTarget(state.Yaw, state.Elevation);
            }

            UpdateMenu();
        }

        public static void OnPose(string mortarId, float yaw, float elevation)
        {
            if (Mortars.TryGetValue(mortarId, out DeployedMortar mortar) && mortar != MortarOperator.Mortar)
            {
                mortar.SetTarget(yaw, elevation);
            }
        }

        public static void OnShot(MortarShot shot)
        {
            Mortars.TryGetValue(shot.MortarId, out DeployedMortar mortar);
            Rounds.Add(new MortarShell(shot, mortar));
        }

        /// <summary>The menu of what you are looking at does not change by itself.</summary>
        internal static void UpdateMenu()
        {
            Player player = GamePlayerOwner.MyPlayer;
            if (player != null)
            {
                player.UpdateInteractionCast();
            }
        }

        private static void SetOperator(DeployedMortar mortar, string playerId)
        {
            MortarState state = GetState(mortar);
            state.OperatorId = playerId;
            OnState(state);
            Network?.SendState(state);
        }

        private static MortarState GetState(DeployedMortar mortar) => new()
        {
            MortarId = mortar.Id,
            OperatorId = mortar.OperatorId,
            Yaw = mortar.TargetYaw,
            Elevation = mortar.TargetElevation
        };

        private static void Check()
        {
            SaniAssets.Load();
            HeldItems.Check(_world);

            foreach ((string id, var expected) in Expected.ToArray())
            {
                LootItem loot = FindLoot(id);
                if (loot != null)
                {
                    OnPlaced(loot);
                }
                else if (Time.time > expected.Until)
                {
                    Expected.Remove(id);
                }
            }

            if (!IsHost)
            {
                return;
            }

            // Whoever was on it died or left the raid.
            foreach (DeployedMortar mortar in Mortars.Values)
            {
                if (mortar.OperatorId != "" && _world.GetAlivePlayerByProfileID(mortar.OperatorId) == null)
                {
                    SetOperator(mortar, "");
                }
            }
        }

        private static LootItem FindLoot(string itemId)
        {
            foreach (IKillable entry in _world.LootList)
            {
                if (entry.As<LootItem>() is { } loot && loot.ItemId == itemId)
                {
                    return loot;
                }
            }

            return null;
        }

        private static void Clear()
        {
            Packer.Stop();
            Carrier.LetGo();
            MortarOperator.Leave();
            HeldItems.Clear();
            foreach (MortarShell round in Rounds)
            {
                round.Remove();
            }

            foreach (DeployedMortar mortar in Mortars.Values)
            {
                mortar.Remove();
            }

            CrateManager.Clear();
            TargetMarks.Clear();
            Rounds.Clear();
            Mortars.Clear();
            Expected.Clear();
            SaniAssets.Unload();
        }
    }

    /// <summary>A mortar or a crate that stands in the raid.</summary>
    internal abstract class Deployed
    {
        public readonly string Id;
        public readonly LootItem Loot;
        public readonly Item Item;

        protected Deployed(LootItem loot)
        {
            Loot = loot;
            Id = loot.ItemId;
            Item = loot.Item;
        }

        public abstract Deployable Kind { get; }

        /// <summary>The ground under it, where it was set up.</summary>
        public abstract Vector3 Origin { get; }

        /// <summary>Someone is packing it up, and holds what there is to see of it.</summary>
        public abstract bool IsHidden { get; set; }

        public virtual bool IsInUse => false;

        /// <summary>Which way someone at a position faces to pack it up.</summary>
        public abstract float GetFacing(Vector3 from);

        /// <summary>Where someone goes next to get to where they pack it up, and whether that is the place.</summary>
        public abstract (Vector3 Point, bool IsLast) GetWay(Vector3 from);

        /// <returns>Where they should be standing by when while they pack it up, in seconds at normal speed.</returns>
        public abstract (Vector3 Point, float Time) GetStep(Vector3 from, float time);

        /// <summary>How its parts are turned towards each other now, for someone who faces this way.</summary>
        public abstract RigPose GetStand(Quaternion facing);
    }

    /// <summary>A mortar that is set up in the raid.</summary>
    internal sealed class DeployedMortar : Deployed
    {
        // Laying from the aim view is quicker than turning the wheels by hand.
        private const float LaySpeed = 3f;

        // How quickly someone else's mortar follows the last pose they sent.
        private const float FollowSpeed = 12f;

        private const float FeetDistance = 1.6f;
        private const float MaxFeetOffset = 0.3f;
        private const float RecoilLength = 0.07f;
        private const float RecoilSeconds = 0.35f;

        // Packing it up, you stand within reach of where your hands go on the barrel, with room to pull it upright.
        private const float GripLength = 0.8f;
        private const float Reach = 0.88f;
        private const float Room = 0.62f;
        private const float UprightRoom = 0.77f;

        // Clear of the bipod, or else you go around it.
        private const float MaxAhead = 0.75f;
        private const float FeetRoom = 0.9f;
        private const float Aside = 1.2f;

        // The range follows the sine of twice the elevation, as it does for a real shell.
        private static readonly float SteepestReach = GetReach(MortarRig.MaxElevation);

        private readonly Transform _root;
        private readonly GameObject _model;
        private readonly Vector3 _shift;
        private readonly MortarRig _rig;
        private readonly Quaternion _baseplate;
        private readonly MortarBody _body;
        private float _firedAt = float.NegativeInfinity;
        private bool _isHidden;

        public DeployedMortar(LootItem loot) : base(loot)
        {
            _root = loot.transform;
            _shift = loot.Shift;
            Transform model = _root.Find("rig");
            _model = model.gameObject;
            _rig = new MortarRig(model);
            Yaw = TargetYaw = _root.eulerAngles.y;
            Elevation = TargetElevation = MortarRig.RestElevation;
            Origin = _root.position - Rotation * _shift;

            _baseplate = Rotation * GetStand(Origin, Rotation).Plate;
            _body = new MortarBody(Origin);
            Pose();
        }

        public override Deployable Kind => Deployable.Mortar;

        /// <summary>The ground under the barrel's ball joint, which everything turns around.</summary>
        public override Vector3 Origin { get; }

        /// <summary>Profile of whoever is on it, or empty.</summary>
        public string OperatorId { get; set; } = "";

        public override bool IsInUse => OperatorId != "";

        public float Yaw { get; private set; }
        public float Elevation { get; private set; }

        /// <summary>Where the barrel is being turned to.</summary>
        public float TargetYaw { get; private set; }

        public float TargetElevation { get; private set; }

        public bool IsLaid => Mathf.Abs(Mathf.DeltaAngle(Yaw, TargetYaw)) < 0.05f &&
                              Mathf.Abs(Elevation - TargetElevation) < 0.05f;

        private RigPose Stand => MortarRig.GetStand(Elevation, GetFeetHeight(Origin, Rotation), Quaternion.Inverse(Rotation) * _baseplate);

        public override bool IsHidden
        {
            get => _isHidden;
            set
            {
                _isHidden = value;
                _model.SetActive(!value);
                _body.SetActive(!value);
            }
        }

        private Quaternion Rotation => Quaternion.Euler(0f, Yaw, 0f);

        public static float GetRange(float elevation)
        {
            MortarSettings settings = SaniSettings.Current.Mortar;
            return Mathf.Lerp(settings.MinRange, settings.MaxRange, Mathf.InverseLerp(SteepestReach, 1f, GetReach(elevation)));
        }

        public static float GetElevation(float range)
        {
            MortarSettings settings = SaniSettings.Current.Mortar;
            float reach = Mathf.Lerp(SteepestReach, 1f, Mathf.InverseLerp(settings.MinRange, settings.MaxRange, range));
            return 90f - Mathf.Asin(reach) * Mathf.Rad2Deg / 2f;
        }

        public static bool TryGetGround(Vector3 position, out RaycastHit hit)
        {
            return Physics.Raycast(position + Vector3.up * 0.5f, Vector3.down, out hit, 1.5f,
                LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore);
        }

        /// <summary>How a mortar stands there when it was just set up.</summary>
        public static RigPose GetStand(Vector3 origin, Quaternion rotation)
        {
            Vector3 normal = TryGetGround(origin, out RaycastHit ground) ? ground.normal : Vector3.up;
            Quaternion plate = Quaternion.Inverse(rotation) * Quaternion.FromToRotation(Vector3.up, normal) * rotation;
            return MortarRig.GetStand(MortarRig.RestElevation, GetFeetHeight(origin, rotation), plate);
        }

        /// <summary>Towards the barrel.</summary>
        public override float GetFacing(Vector3 from)
        {
            Vector3 way = GetPoint(new Vector3(0f, 0f, GripAhead / 2f)) - from;
            return Mathf.Repeat(Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg, 360f);
        }

        public override (Vector3, bool) GetWay(Vector3 from)
        {
            Vector3 local = GetLocal(from);
            return local.z > Ahead + 0.35f && Mathf.Abs(local.x) < Aside - 0.1f
                ? (GetPoint(new Vector3(local.x < 0f ? -Aside : Aside, 0f, local.z)), false)
                : (GetStance(local, false), true);
        }

        public override (Vector3, float) GetStep(Vector3 from, float time)
        {
            bool isPulling = time > HeldMortar.SetUpSeconds - HeldMortar.PushEnd;
            return (GetStance(GetLocal(from), isPulling),
                isPulling ? HeldMortar.SetUpSeconds - HeldMortar.PushStart : MortarDeployable.StepSeconds);
        }

        // Of where you hold the barrel, on the ground.
        private float GripAhead => GripLength * Mathf.Cos(Elevation * Mathf.Deg2Rad);

        private float Ahead => Mathf.Min(MaxAhead, _rig.Bipod.localPosition.z - FeetRoom);

        /// <summary>The nearest place from which the barrel is within reach: where they are already, if possible.</summary>
        private Vector3 GetStance(Vector3 local, bool isUpright)
        {
            var grip = new Vector3(0f, 0f, isUpright ? 0f : GripAhead);
            Vector3 away = local - grip;
            Vector3 stance = grip + away.normalized * Mathf.Clamp(away.magnitude, isUpright ? UprightRoom : Room, Reach);
            float ahead = Ahead;
            if (stance.z > ahead)
            {
                float side = Mathf.Sqrt(Reach * Reach - (ahead - grip.z) * (ahead - grip.z));
                stance = new Vector3(local.x < 0f ? -side : side, 0f, ahead);
            }

            return GetPoint(stance);
        }

        private Vector3 GetLocal(Vector3 position)
        {
            Vector3 local = Quaternion.Inverse(Rotation) * (position - Origin);
            local.y = 0f;
            return local;
        }

        public override RigPose GetStand(Quaternion facing) => Stand;

        /// <summary>From the mortar's own axes to the world's.</summary>
        public Vector3 GetPoint(Vector3 local) => Origin + Rotation * local;

        public void SetTarget(float yaw, float elevation)
        {
            TargetYaw = Mathf.Repeat(yaw, 360f);
            TargetElevation = Mathf.Clamp(elevation, MortarRig.MinElevation, MortarRig.MaxElevation);
        }

        /// <summary>The flight of a round fired at the current target, if nothing blocks the barrel.</summary>
        public bool TryAim(Vector3 scatter, out Trajectory path)
        {
            Quaternion rotation = Quaternion.Euler(0f, TargetYaw, 0f);
            Vector3 muzzle = Origin + rotation * MortarRig.GetMuzzle(TargetElevation);
            Vector3 target = Origin + rotation * Vector3.forward * GetRange(TargetElevation) + scatter;
            if (Physics.Raycast(target + Vector3.up * 1000f, Vector3.down, out RaycastHit hit, 2000f,
                    LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
            {
                target = hit.point;
            }

            path = Trajectory.Create(muzzle, target, TargetElevation);
            return path.StopAtObstacle();
        }

        /// <summary>Your own: turns the wheels as fast as they go.</summary>
        public void Lay(float deltaTime)
        {
            MortarSettings settings = SaniSettings.Current.Mortar;
            Yaw = Mathf.MoveTowardsAngle(Yaw, TargetYaw, settings.TraverseSpeed * LaySpeed * deltaTime);
            Elevation = Mathf.MoveTowards(Elevation, TargetElevation, settings.ElevationSpeed * LaySpeed * deltaTime);
            Pose();
        }

        /// <summary>Someone else's: smooths over the gaps between the poses they send.</summary>
        public void Follow(float deltaTime)
        {
            if (IsLaid && Time.time > _firedAt + RecoilSeconds)
            {
                return;
            }

            float share = 1f - Mathf.Exp(-FollowSpeed * deltaTime);
            Yaw = Mathf.LerpAngle(Yaw, TargetYaw, share);
            Elevation = Mathf.Lerp(Elevation, TargetElevation, share);
            Pose();
        }

        public void Recoil() => _firedAt = Time.time;

        /// <summary>Blocks the way, except for someone it would trap.</summary>
        public void UpdateBody()
        {
            if (!_isHidden)
            {
                _body.Update();
            }
        }

        public void Remove()
        {
            _model.SetActive(true);
            _rig.Reset();
            _body.Remove();
        }

        private void Pose()
        {
            Quaternion rotation = Rotation;
            _root.SetPositionAndRotation(Origin + rotation * _shift, rotation);

            float recoil = Mathf.Clamp01(1f - (Time.time - _firedAt) / RecoilSeconds);
            _rig.Pose(Stand, recoil * recoil * RecoilLength);
            _body.Follow(_rig, rotation, _baseplate);
        }

        private static float GetFeetHeight(Vector3 origin, Quaternion rotation)
        {
            return TryGetGround(origin + rotation * Vector3.forward * FeetDistance, out RaycastHit ground)
                ? Mathf.Clamp(ground.point.y - origin.y, -MaxFeetOffset, MaxFeetOffset)
                : 0f;
        }

        private static float GetReach(float elevation) => Mathf.Sin(2f * elevation * Mathf.Deg2Rad);
    }

    /// <summary>How the parts of a mortar are turned towards each other.</summary>
    internal struct RigPose
    {
        /// <summary>Angle of the barrel above the ground, in degrees.</summary>
        public float Elevation;

        /// <summary>Degrees between the bipod and where the model has it, towards the breech.</summary>
        public float Bipod;

        /// <summary>Metres the elevation screw is wound out.</summary>
        public float Screw;

        /// <summary>0 with the bipod's legs folded, 1 with them spread.</summary>
        public float Legs;

        public Quaternion Plate;

        /// <summary>How far the baseplate is taken off the ball joint, in metres.</summary>
        public Vector3 PlateShift;

        /// <summary>The bipod against the barrel, and the baseplate square to it.</summary>
        public static RigPose GetFolded(float elevation) => new()
        {
            Elevation = elevation, Bipod = 63f, Plate = Quaternion.Euler(90f - elevation, 0f, 0f)
        };

        /// <summary>The barrel upright, with the baseplate lying against its back.</summary>
        public static RigPose Slung
        {
            get
            {
                RigPose pose = GetFolded(90f);
                pose.Plate = Quaternion.Euler(90f, 0f, 0f);
                pose.PlateShift = new Vector3(0f, 0.7f, -0.1f);
                return pose;
            }
        }

        public static RigPose Lerp(in RigPose a, in RigPose b, float share) => new()
        {
            Elevation = Mathf.Lerp(a.Elevation, b.Elevation, share),
            Bipod = Mathf.Lerp(a.Bipod, b.Bipod, share),
            Screw = Mathf.Lerp(a.Screw, b.Screw, share),
            Legs = Mathf.Lerp(a.Legs, b.Legs, share),
            Plate = Quaternion.Slerp(a.Plate, b.Plate, share),
            PlateShift = Vector3.Lerp(a.PlateShift, b.PlateShift, share)
        };
    }

    /// <summary>Moves the model: the barrel tilts on its ball joint, and the bipod hangs from the barrel.</summary>
    internal sealed class MortarRig
    {
        public const float MinElevation = 45f;
        public const float MaxElevation = 80f;

        /// <summary>The elevation the model was made at.</summary>
        public const float RestElevation = 65.45f;

        // The joints of the model at rest, in metres (tools/port_model.py stores them with the meshes).
        public static readonly Vector3 Ball = new(0f, 0.07f, 0f);
        private static readonly Vector3 Yoke = new(0.008f, 1.259f, 1.011f);
        private static readonly Vector3 Feet = new(0f, 0f, 1.637f);
        private static readonly Vector3 Muzzle = new(0f, 1.714f, 0.756f);
        private static readonly Vector3 Pin = new(0.007f, 0.848f, 1.227f);
        private static readonly Vector3 Clamp = new(0.101f, 0.355f, 1.42f);
        private static readonly Vector3 Ring = new(0.348f, 0.625f, 1.275f);
        private static readonly float RestLength = Vector3.Distance(Yoke, Feet);

        // The bipod's column points down this way, and its legs fold around the second direction.
        private static readonly Vector3 Column = new(0f, -0.885f, 0.465f);
        private static readonly Vector3 LegAxis = new(0f, 0.465f, 0.885f);
        private const float LegFold = 35f;

        /// <summary>The solid parts of the barrel, relative to <see cref="Barrel"/>: from, to and radius.</summary>
        public static readonly (Vector3 From, Vector3 To, float Radius)[] BarrelShape =
        {
            (Vector3.zero, new(0f, 1.59f, 0.73f), 0.1f),
            (new(0f, 0.46f, 0.32f), new(0f, 1f, 0.57f), 0.1f),
            (new(0f, 1.32f, 0.6f), Yoke - Ball, 0.08f)
        };

        /// <summary>The same for <see cref="Bipod"/>.</summary>
        public static readonly (Vector3 From, Vector3 To, float Radius)[] BipodShape =
        {
            (Yoke - Feet, Yoke - Feet + Column * 1.2f, 0.07f),
            (Pin - Feet, new(-0.71f, 0.03f, 0.02f), 0.04f),
            (Pin - Feet, new(0.71f, 0.03f, 0.02f), 0.04f)
        };

        // Around the parts that can touch the ground while it is folded: x and z of the baseplate, and down the bipod.
        private static readonly Vector3 PlateCorner = new(0.48f, -0.074f, 0.48f);
        private const float FoldedLength = 1.45f;
        private const float FoldedRadius = 0.15f;

        // The elevation screw winds out as the barrel goes up.
        private const float ScrewPerDegree = 0.15f / 19f;

        private readonly Transform _base;
        private readonly Transform _screw;
        private readonly Transform _legLeft;
        private readonly Transform _legRight;
        private readonly Transform _leveller;

        public MortarRig(Transform rig)
        {
            _base = rig.Find("base");
            Barrel = rig.Find("barrel");
            _screw = rig.Find("screw");
            Bipod = rig.Find("bipod");
            _legLeft = Bipod.Find("leg_left");
            _legRight = Bipod.Find("leg_right");
            _leveller = Bipod.Find("leveller");
        }

        public Transform Barrel { get; }

        public Transform Bipod { get; }

        public static Vector3 GetMuzzle(float elevation) => Ball + GetTilt(elevation) * (Muzzle - Ball);

        public static Vector3 GetBore(float elevation) => GetTilt(elevation) * (Muzzle - Ball).normalized;

        /// <summary>Set up on the ground.</summary>
        /// <param name="feetHeight">Height of the ground under the bipod, in metres above that under the baseplate.</param>
        /// <param name="plate">Rotation of the baseplate, which stays dug in while the rest turns.</param>
        public static RigPose GetStand(float elevation, float feetHeight, Quaternion plate)
        {
            Vector3 yoke = Ball + GetTilt(elevation) * (Yoke - Ball);
            float drop = yoke.y - feetHeight;
            float length = Mathf.Max(RestLength + (elevation - RestElevation) * ScrewPerDegree, drop);
            var feet = new Vector3(0f, feetHeight, yoke.z + Mathf.Sqrt(length * length - drop * drop));
            return new RigPose
            {
                Elevation = elevation,
                Bipod = GetSlope(Yoke - Feet) - GetSlope(yoke - feet) - (RestElevation - elevation),
                Screw = length - RestLength,
                Legs = 1f,
                Plate = plate
            };
        }

        /// <param name="recoil">How far the barrel is pushed back, in metres.</param>
        public void Pose(in RigPose pose, float recoil = 0f)
        {
            Quaternion tilt = GetTilt(pose.Elevation);
            Vector3 yoke = Ball + tilt * (Yoke - Ball);
            Quaternion swing = tilt * Quaternion.Euler(pose.Bipod, 0f, 0f);

            _base.SetLocalPositionAndRotation(Ball + pose.PlateShift - pose.Plate * Ball, pose.Plate);
            Barrel.SetLocalPositionAndRotation(Ball - GetBore(pose.Elevation) * recoil, tilt);
            _screw.SetLocalPositionAndRotation(yoke, swing);
            Bipod.SetLocalPositionAndRotation(yoke + swing * (Feet - Yoke) * (1f + pose.Screw / RestLength), swing);

            Quaternion fold = Quaternion.AngleAxis(LegFold * (1f - pose.Legs), LegAxis);
            _legLeft.localRotation = fold;
            _legRight.localRotation = Quaternion.Inverse(fold);

            // The levelling rod slides through a ring on the right leg.
            Vector3 ring = Pin + Quaternion.Inverse(fold) * (Ring - Pin);
            _leveller.localRotation = Quaternion.FromToRotation(Ring - Clamp, ring - Clamp);
        }

        /// <summary>About how high its lowest point is in the world, with the legs folded.</summary>
        public float GetLowest()
        {
            (Vector3 breech, Vector3 muzzle, float radius) = BarrelShape[0];
            float lowest = Mathf.Min(GetHeight(Barrel, breech), GetHeight(Barrel, muzzle)) - radius;
            lowest = Mathf.Min(lowest, GetHeight(Bipod, Yoke - Feet) - FoldedRadius);
            lowest = Mathf.Min(lowest, GetHeight(Bipod, Yoke - Feet + Column * FoldedLength) - FoldedRadius);
            for (int i = 0; i < 4; i++)
            {
                var corner = new Vector3(i < 2 ? PlateCorner.x : -PlateCorner.x, PlateCorner.y, i % 2 == 0 ? PlateCorner.z : -PlateCorner.z);
                lowest = Mathf.Min(lowest, GetHeight(_base, corner));
            }

            return lowest;
        }

        private static float GetHeight(Transform part, Vector3 point) => part.TransformPoint(point).y;

        /// <summary>The model goes back to a pool that also serves mortars that are not set up.</summary>
        public void Reset() => Pose(GetStand(RestElevation, 0f, Quaternion.identity));

        /// <summary>Where a hand goes that holds on to one of the parts.</summary>
        public HandPose GetHand(in Hold hold, bool isLeft)
        {
            if (hold.Part == HoldPart.None)
            {
                return default;
            }

            (Transform piece, Vector3 start, Vector3 axis, Vector3 front) = hold.Part switch
            {
                HoldPart.LeftLeg => (_legLeft, GetLeg(-0.077f, -0.054f), GetLeg(-0.576f, 0.817f), LegAxis),
                HoldPart.RightLeg => (_legRight, GetLeg(0.077f, -0.054f), GetLeg(0.576f, 0.817f), LegAxis),
                _ => (Barrel, Vector3.zero, GetBore(RestElevation), Vector3.Cross(Vector3.right, GetBore(RestElevation)))
            };

            Vector3 right = Vector3.Cross(axis, front);
            right = right.x < 0f ? -right : right;
            float angle = hold.Side * Mathf.Deg2Rad;
            Vector3 outwards = front * Mathf.Cos(angle) + right * Mathf.Sin(angle);
            Vector3 fingers = isLeft ? Vector3.Cross(axis, outwards) : Vector3.Cross(outwards, axis);
            Quaternion turn = Quaternion.AngleAxis(hold.Twist, outwards) * Quaternion.LookRotation(fingers, -outwards);
            return new HandPose
            {
                Palm = piece.TransformPoint(start + axis * hold.Along + outwards * hold.Radius),
                Rotation = piece.rotation * turn,
                Radius = hold.Radius,
                Weight = 1f
            };
        }

        private static Vector3 GetLeg(float across, float down) => Vector3.right * across + Column * down;

        private static Quaternion GetTilt(float elevation) => Quaternion.Euler(RestElevation - elevation, 0f, 0f);

        private static float GetSlope(Vector3 leg) => Mathf.Atan2(leg.y, leg.z) * Mathf.Rad2Deg;
    }

    /// <summary>What players and bots bump into. Shots go through, as they do with other loot.</summary>
    internal class SolidBody
    {
        private const float NearDistance = 4f;

        // Touching it is not being stuck in it.
        private const float MaxOverlap = 0.05f;

        private const string Name = "SaniBody";

        private readonly List<Collider> _colliders = new();

        public SolidBody(Vector3 origin, Quaternion rotation)
        {
            Root = CreateNode(Name, null);
            Root.SetPositionAndRotation(origin, rotation);
        }

        protected Transform Root { get; }

        /// <summary>Whether something else that was set up is in the way there.</summary>
        public static bool IsInBox(Vector3 center, Vector3 half, Quaternion rotation) =>
            Physics.OverlapBox(center, half, rotation, 1 << LayersMaskController.LowPolyColliderLayer, QueryTriggerInteraction.Ignore)
                .Any(collider => collider.transform.root.name == Name);

        /// <summary>Lets you out when it was put, or turned, into you.</summary>
        public void Update()
        {
            Player you = GamePlayerOwner.MyPlayer;
            if (you == null || Vector3.Distance(you.Position, Root.position) > NearDistance)
            {
                return;
            }

            Collider yours = you.CharacterController.GetCollider();
            foreach (Collider collider in _colliders)
            {
                // Only what is switched on can be compared.
                collider.enabled = true;
                collider.enabled = !Physics.ComputePenetration(yours, yours.transform.position, yours.transform.rotation, collider,
                    collider.transform.position, collider.transform.rotation, out _, out float overlap) || overlap < MaxOverlap;
            }
        }

        public void SetActive(bool isActive) => Root.gameObject.SetActive(isActive);

        public void Remove()
        {
            if (Root != null)
            {
                Object.Destroy(Root.gameObject);
            }
        }

        public void AddBox(Vector3 center, Vector3 size) => AddBox(Root, center, size);

        /// <summary>Bots walk around it. Only the host moves them.</summary>
        public void AddObstacle(Vector3 center, Vector3 size)
        {
            if (MortarManager.IsHost)
            {
                var obstacle = Root.gameObject.AddComponent<NavMeshObstacle>();
                obstacle.shape = NavMeshObstacleShape.Box;
                obstacle.center = center;
                obstacle.size = size;
                obstacle.carving = true;
            }
        }

        protected void AddBox(Transform parent, Vector3 center, Vector3 size)
        {
            var box = parent.gameObject.AddComponent<BoxCollider>();
            box.center = center;
            box.size = size;
            _colliders.Add(box);
        }

        protected void AddCapsule(Transform parent, Vector3 from, Vector3 to, float radius)
        {
            Transform node = CreateNode("capsule", parent);
            node.SetLocalPositionAndRotation((from + to) / 2f, Quaternion.LookRotation(to - from));
            var capsule = node.gameObject.AddComponent<CapsuleCollider>();
            capsule.direction = 2;
            capsule.radius = radius;
            capsule.height = Vector3.Distance(from, to) + radius * 2f;
            _colliders.Add(capsule);
        }

        protected static Transform CreateNode(string name, Transform parent)
        {
            var node = new GameObject(name) { layer = LayersMaskController.LowPolyColliderLayer };
            node.transform.SetParent(parent, false);
            return node.transform;
        }
    }

    /// <summary>The solid parts of a mortar, which move along with it.</summary>
    internal sealed class MortarBody : SolidBody
    {
        private readonly Transform _plate;
        private readonly Transform _barrel;
        private readonly Transform _bipod;

        public MortarBody(Vector3 origin) : base(origin, Quaternion.identity)
        {
            _plate = CreateNode("plate", Root);
            _barrel = CreateNode("barrel", Root);
            _bipod = CreateNode("bipod", Root);

            AddBox(_plate, new Vector3(0f, 0.02f, 0f), new Vector3(0.8f, 0.16f, 0.8f));
            foreach ((Vector3 from, Vector3 to, float radius) in MortarRig.BarrelShape)
            {
                AddCapsule(_barrel, from, to, radius);
            }

            foreach ((Vector3 from, Vector3 to, float radius) in MortarRig.BipodShape)
            {
                AddCapsule(_bipod, from, to, radius);
            }

            // Between the legs, which you could climb otherwise.
            AddBox(_bipod, new Vector3(0f, 0.45f, -0.1f), new Vector3(0.8f, 0.9f, 0.24f));
            AddObstacle(new Vector3(0f, 0.9f, 0.8f), new Vector3(1.3f, 1.8f, 1.9f));
        }

        public void Follow(MortarRig rig, Quaternion heading, Quaternion plate)
        {
            Root.rotation = heading;
            _plate.rotation = plate;
            _barrel.SetPositionAndRotation(rig.Barrel.position, rig.Barrel.rotation);
            _bipod.SetPositionAndRotation(rig.Bipod.position, rig.Bipod.rotation);
        }
    }
}
