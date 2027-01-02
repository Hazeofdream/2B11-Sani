using System.Collections.Generic;
using System.Linq;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace Sani.Client
{
    /// <summary>Every ammo crate that lies in this raid. Which ones supply a mortar, everyone works out for themselves.</summary>
    internal static class CrateManager
    {
        private const float CheckSeconds = 0.25f;

        private static readonly Dictionary<string, DeployedCrate> Crates = new();
        private static float _nextCheck;

        public static DeployedCrate Find(LootItem loot) => loot != null && loot.ItemId != null ? Find(loot.ItemId) : null;

        public static DeployedCrate Find(string id) => Crates.TryGetValue(id, out DeployedCrate crate) ? crate : null;

        public static bool IsNear(Vector3 position, float distance) =>
            Crates.Values.Any(crate => crate.Loot != null && Vector3.Distance(crate.Origin, position) < distance);

        /// <summary>The rounds in the crates around a mortar, nearest crate first.</summary>
        public static IEnumerable<Item> GetRounds(DeployedMortar mortar)
        {
            float range = SaniSettings.Current.Mortar.CrateRange;
            return Crates.Values.Where(crate => crate.Loot != null && crate.IsOpen && !crate.IsHidden)
                .Select(crate => (Crate: crate, Distance: Vector3.Distance(crate.Origin, mortar.Origin)))
                .Where(entry => entry.Distance <= range)
                .OrderBy(entry => entry.Distance)
                .SelectMany(entry => entry.Crate.Rounds);
        }

        public static void OnAppeared(LootItem loot)
        {
            MortarManager.UpdateWorld();
            if (Crates.Remove(loot.ItemId, out DeployedCrate previous))
            {
                previous.Remove();
            }

            Crates[loot.ItemId] = new DeployedCrate(loot);
        }

        public static void OnRemoved(LootItem loot)
        {
            if (Find(loot) is { } crate)
            {
                Crates.Remove(crate.Id);
                crate.Remove();
            }
        }

        public static void Update()
        {
            if (Crates.Count == 0)
            {
                return;
            }

            bool isTimeToCheck = Time.time >= _nextCheck;
            if (isTimeToCheck)
            {
                _nextCheck = Time.time + CheckSeconds;
            }

            foreach (DeployedCrate crate in Crates.Values)
            {
                if (crate.Loot == null)
                {
                    continue;
                }

                bool isHeld = HeldItems.IsHeld(crate.Id);
                if (crate.IsHidden != isHeld)
                {
                    crate.IsHidden = isHeld;
                    MortarManager.UpdateMenu();
                }

                if (isTimeToCheck)
                {
                    crate.Check();
                }

                crate.Update(Time.deltaTime);
            }
        }

        public static void Clear()
        {
            foreach (DeployedCrate crate in Crates.Values)
            {
                crate.Remove();
            }

            Crates.Clear();
        }
    }

    /// <summary>A crate that lies in the raid, whether someone set it up, dropped it or it was there from the start.</summary>
    internal sealed class DeployedCrate : Deployed
    {
        private const float MinUpright = 0.9f;
        private const float RestDistance = 0.005f;
        private const float LidSeconds = 0.6f;

        // Where you walk to before you pick it up, and how far to the side you get past it.
        private static readonly Vector3 Approach = new(0f, 0f, -0.65f);
        private const float Aside = 0.95f;

        private readonly Transform _root;
        private readonly GameObject _rig;
        private readonly CrateModel _model;
        private SolidBody _body;
        private Vector3 _lastPosition = Vector3.positiveInfinity;
        private bool _isResting;
        private bool _isHidden;
        private float _lid;

        public DeployedCrate(LootItem loot) : base(loot)
        {
            _root = loot.transform;
            Transform rig = _root.Find("rig");
            _rig = rig.gameObject;
            _model = new CrateModel(rig);
        }

        public override Deployable Kind => Deployable.Crate;

        public override Vector3 Origin => _root.position - _root.rotation * Loot.Shift;

        /// <summary>It lies still on its underside, so you can use it.</summary>
        public bool IsReady => _isResting && !_isHidden && _root.up.y > MinUpright;

        /// <summary>It supplies a mortar.</summary>
        public bool IsOpen { get; private set; }

        public int RoundsLeft { get; private set; }

        public IEnumerable<Item> Rounds => Item.GetAllItems().Where(item => item.IsRound());

        public override bool IsHidden
        {
            get => _isHidden;
            set
            {
                _isHidden = value;
                _rig.SetActive(!value);
                _body?.SetActive(!value);
            }
        }

        // Towards the side the lid opens to.
        private float Facing
        {
            get
            {
                Vector3 away = _root.right;
                return Mathf.Atan2(away.x, away.z) * Mathf.Rad2Deg;
            }
        }

        /// <summary>Closed, it is the same from both sides.</summary>
        public override float GetFacing(Vector3 from)
        {
            float facing = Facing;
            bool isBehind = Vector3.Dot(from - Origin, Quaternion.Euler(0f, facing, 0f) * Vector3.forward) > 0f;
            return Mathf.Repeat(isBehind && !IsOpen ? facing + 180f : facing, 360f);
        }

        public override (Vector3, bool) GetWay(Vector3 from)
        {
            Quaternion facing = Quaternion.Euler(0f, GetFacing(from), 0f);
            Vector3 local = Quaternion.Inverse(facing) * (from - Origin);
            float side = local.x < 0f ? -1f : 1f;
            float distance = Mathf.Abs(local.x);
            if (local.z > 0.3f && distance < Aside - 0.1f)
            {
                return (Origin + facing * new Vector3(side * Aside, 0f, local.z), false);
            }

            return local.z > -0.5f
                ? (Origin + facing * new Vector3(side * Mathf.Max(distance, 0.8f), 0f, -0.6f), false)
                : (Origin + facing * Approach, true);
        }

        public override (Vector3, float) GetStep(Vector3 from, float time) =>
            (Origin + Quaternion.Euler(0f, GetFacing(from), 0f) * CrateDeployable.WorkPoint, CrateDeployable.StepSeconds);

        public override RigPose GetStand(Quaternion facing)
        {
            bool isBehind = Vector3.Dot(facing * Vector3.forward, _root.right) < 0f;
            Quaternion rotation = _root.rotation * Quaternion.Euler(0f, isBehind ? 180f : 0f, 0f);
            return new RigPose { Plate = HeldCrate.GetTilt(rotation, facing) };
        }

        /// <summary>A few times a second.</summary>
        public void Check()
        {
            Vector3 position = _root.position;
            // The game lets it fall, and is done with that once it lies still.
            bool isSettled = Loot.RigidBody == null || Loot.RigidBody.isKinematic;
            bool isResting = isSettled && Vector3.Distance(position, _lastPosition) < RestDistance;
            _lastPosition = position;
            if (isResting != _isResting)
            {
                _isResting = isResting;
                _body?.Remove();
                _body = isResting ? CreateBody() : null;
            }

            bool isOpen = IsReady && MortarManager.FindNear(Origin, SaniSettings.Current.Mortar.CrateRange) != null;
            if (isOpen)
            {
                RoundsLeft = Rounds.Count();
                _model.ShowRounds(RoundsLeft);
            }

            // Once it is packed up, whoever holds it closes it.
            if (isOpen != IsOpen && !_isHidden)
            {
                IsOpen = isOpen;
                SaniSounds.PlayHandling("lid", Origin);
            }
        }

        public void Update(float deltaTime)
        {
            float lid = Mathf.MoveTowards(_lid, IsOpen ? 1f : 0f, deltaTime / LidSeconds);
            if (lid != _lid)
            {
                _lid = lid;
                _model.SetLid(lid);
            }

            if (!_isHidden)
            {
                _body?.Update();
            }
        }

        public void Remove()
        {
            _body?.Remove();
            if (_rig != null)
            {
                _rig.SetActive(true);
                _model.Reset();
            }
        }

        private SolidBody CreateBody()
        {
            var center = new Vector3(0f, CrateModel.Size.y / 2f, 0f);
            var body = new SolidBody(Origin, _root.rotation);
            body.AddBox(center, CrateModel.Size);
            body.AddObstacle(center, CrateModel.Size);
            body.SetActive(!_isHidden);
            return body;
        }
    }

    /// <summary>Switches a crate between its closed and its open look.</summary>
    internal sealed class CrateModel
    {
        /// <summary>With the lid closed. It stands on its origin, and its lid opens towards x.</summary>
        public static readonly Vector3 Size = new(0.46f, 0.368f, 0.95f);

        public const int Rounds = 4;

        // How far the lid turns from closed until it leans on the ground.
        private const float LidAngle = 232.5f;

        private readonly GameObject _closed;
        private readonly GameObject _open;
        private readonly Transform _lid;
        private readonly GameObject[] _rounds = new GameObject[Rounds];

        public CrateModel(Transform rig)
        {
            _closed = rig.Find("closed").gameObject;
            _open = rig.Find("open").gameObject;
            _lid = rig.Find("open/lid");
            for (int i = 0; i < Rounds; i++)
            {
                _rounds[i] = rig.Find($"open/round_{i + 1}").gameObject;
            }
        }

        /// <param name="share">How far the lid is open.</param>
        public void SetLid(float share)
        {
            _closed.SetActive(share <= 0f);
            _open.SetActive(share > 0f);
            _lid.localRotation = Quaternion.Euler(0f, 0f, LidAngle * (1f - Mathf.SmoothStep(0f, 1f, share)));
        }

        public void ShowRounds(int count)
        {
            // Those on top go first.
            for (int i = 0; i < Rounds; i++)
            {
                _rounds[i].SetActive(i < count);
            }
        }

        /// <summary>The model goes back to a pool.</summary>
        public void Reset()
        {
            SetLid(0f);
            ShowRounds(Rounds);
        }
    }
}
