using System;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace Sani.Client
{
    /// <summary>A round, from the moment someone takes it in their hands until it lands.</summary>
    internal sealed class MortarShell
    {
        /// <summary>How long it slides down the barrel.</summary>
        public const float DropSeconds = 0.6f;

        private const float DropLength = 1.31f;
        private const float WhistleSeconds = 3f;

        private readonly MortarShot _shot;
        private readonly DeployedMortar _mortar;
        private readonly LoadingRound _loading;
        private GameObject _model;
        private BetterSource _whistle;
        private float _time = -SecondsToFire;
        private bool _isDropped;

        /// <param name="shot">What was fired, and where it goes.</param>
        /// <param name="mortar">What it was fired from, or null when that is not here (yet).</param>
        public MortarShell(MortarShot shot, DeployedMortar mortar)
        {
            _shot = shot;
            _mortar = mortar;
            if (!Plugin.IsHeadless)
            {
                _model = SaniAssets.CreateModel(SaniAssets.Round);
                _model.SetActive(false);
                if (IsLoading && FindShooter() is { } shooter)
                {
                    _loading = new LoadingRound(shooter, _model, shot.Path);
                }
            }
        }

        /// <summary>From taking it in their hands until it leaves the barrel.</summary>
        public static float SecondsToFire => SaniSettings.Current.Mortar.LoadSeconds + DropSeconds;

        private bool IsLoading => _time < -DropSeconds;

        public bool IsMine => GamePlayerOwner.MyPlayer != null && GamePlayerOwner.MyPlayer.ProfileId == _shot.ShooterId;
        public bool IsFlying => _time >= 0f;
        public Vector3 Position => _shot.Path.GetPosition(Mathf.Clamp01(_time / _shot.Path.Duration));
        public Vector3 Target => _shot.Path.End;
        public float SecondsLeft => _shot.Path.Duration - _time;

        /// <returns>False once it has landed, or when whoever was loading it died.</returns>
        public bool Update(float deltaTime)
        {
            bool wasFlying = IsFlying;
            _time += deltaTime;
            if (_loading != null)
            {
                _loading.Elapsed = _time + SecondsToFire;
            }

            if (IsLoading)
            {
                if (FindShooter() != null)
                {
                    return true;
                }

                Remove();
                return false;
            }

            if (!_isDropped)
            {
                _isDropped = true;
                if (_model != null)
                {
                    _model.SetActive(true);
                    SaniSounds.PlayLoad(_shot.Path.Start);
                }
            }

            if (IsFlying && !wasFlying)
            {
                _loading?.End();
                _mortar?.Recoil();
                MuzzleBlast.Fire(_shot);
            }

            if (_time >= _shot.Path.Duration)
            {
                Remove();
                MortarExplosion.Detonate(_shot.Path.End, _shot.ShooterId, _mortar?.Item);
                return false;
            }

            if (_model != null)
            {
                Place();
            }

            return true;
        }

        public void Remove()
        {
            SaniSounds.Stop(_whistle);
            _loading?.End();
            SaniAssets.Release(_model);
            _model = null;
        }

        private Player FindShooter()
        {
            Player player = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.GetAlivePlayerByProfileID(_shot.ShooterId) : null;
            return player != null ? player : null;
        }

        private void Place()
        {
            if (!IsFlying)
            {
                // The path starts at the muzzle and leaves along the barrel.
                float fallen = 1f + _time / DropSeconds;
                Vector3 bore = _shot.Path.GetDirection(0f);
                Vector3 position = _shot.Path.Start + bore * (LoadingRound.SeatHeight - DropLength * fallen * fallen);
                _model.transform.SetPositionAndRotation(position, Quaternion.LookRotation(bore));
                return;
            }

            float t = _time / _shot.Path.Duration;
            _model.transform.SetPositionAndRotation(Position, Quaternion.LookRotation(_shot.Path.GetDirection(t)));
            if (_whistle == null && SecondsLeft < WhistleSeconds)
            {
                _whistle = SaniSounds.PlayWhistle(Position);
            }

            if (_whistle != null)
            {
                _whistle.Position = Position;
            }
        }
    }

    /// <summary>The flight of a round: a quadratic Bezier curve that leaves along the barrel.</summary>
    public struct Trajectory
    {
        private const float Gravity = 9.81f;
        private const int Segments = 48;

        // Anything the round would hit this close to the barrel is in the gunner's way.
        private const float ClearDistance = 25f;

        public Vector3 Start;
        public Vector3 Control;
        public Vector3 End;
        public float Duration;

        public static Trajectory Create(Vector3 muzzle, Vector3 target, float elevation)
        {
            Vector3 level = target - muzzle;
            level.y = 0f;
            float climb = Mathf.Tan(elevation * Mathf.Deg2Rad);
            return new Trajectory
            {
                Start = muzzle,
                Control = muzzle + level / 2f + Vector3.up * (level.magnitude / 2f * climb),
                End = target,
                Duration = Mathf.Sqrt(2f * level.magnitude * climb / Gravity) / SaniSettings.Current.Mortar.FlightSpeed
            };
        }

        public readonly Vector3 GetPosition(float t)
        {
            float u = 1f - t;
            return u * u * Start + 2f * u * t * Control + t * t * End;
        }

        public readonly Vector3 GetDirection(float t)
        {
            return Vector3.Lerp(Control - Start, End - Control, t).normalized;
        }

        /// <summary>Ends the flight at the first thing in its way. False when that is right in front of the barrel.</summary>
        public bool StopAtObstacle()
        {
            Vector3 from = Start;
            for (int i = 1; i <= Segments; i++)
            {
                Vector3 to = GetPosition((float)i / Segments);
                if (Physics.Linecast(from, to, out RaycastHit hit, LayersMaskController.HighPolyWithTerrainMask,
                        QueryTriggerInteraction.Ignore))
                {
                    float t = (i - 1 + hit.distance / Vector3.Distance(from, to)) / Segments;
                    Control = Vector3.Lerp(Start, Control, t);
                    End = hit.point;
                    Duration *= t;
                    return Vector3.Distance(Start, End) > ClearDistance;
                }

                from = to;
            }

            return true;
        }
    }

    /// <summary>What a shot does around the mortar.</summary>
    internal static class MuzzleBlast
    {
        private const float ShakeRadius = 12f;

        // How far bots hear it.
        private const float AiHearing = 250f;

        public static void Fire(MortarShot shot)
        {
            Vector3 muzzle = shot.Path.Start;
            if (!Plugin.IsHeadless)
            {
                SaniSounds.PlayFire(muzzle);
                SaniEffects.PlayMuzzle(muzzle, shot.Path.GetDirection(0f));
                Shake(muzzle, ShakeRadius, 0.6f);
            }

            if (MortarManager.IsHost && Singleton<GlobalEventDispatcher>.Instantiated)
            {
                Player shooter = Singleton<GameWorld>.Instance.GetAlivePlayerByProfileID(shot.ShooterId);
                if (shooter != null)
                {
                    Singleton<GlobalEventDispatcher>.Instance.PlaySound(shooter.Cast<IPlayer>(), muzzle, AiHearing, AISoundType.gun);
                }
            }
        }

        /// <summary>Shakes your view, less the farther away you are.</summary>
        public static void Shake(Vector3 position, float radius, float strength)
        {
            Player player = GamePlayerOwner.MyPlayer;
            if (player == null || !player.HealthController.IsAlive)
            {
                return;
            }

            strength *= Mathf.InverseLerp(radius, 0f, Vector3.Distance(player.Position, position));
            if (strength > 0f)
            {
                var animation = player.ProceduralWeaponAnimation;
                animation.StartCoroutine(animation.ForceReact.GrenadeShake_CO(strength));
            }
        }
    }

    /// <summary>What a round does where it lands.</summary>
    internal static class MortarExplosion
    {
        private const float ArmorDamage = 40f;

        // Off the ground, so that a small bump does not shield anyone.
        private const float Height = 0.5f;

        public static void Detonate(Vector3 position, string shooterId, Item weapon)
        {
            if (!Plugin.IsHeadless)
            {
                SaniEffects.PlayBlast(position);
            }

            position += Vector3.up * Height;
            if (MortarManager.IsHost)
            {
                DealDamage(position, shooterId, weapon);
            }
            else
            {
                Stagger(position);
            }
        }

        /// <summary>Fika passes on what this does to other players, so it must only happen on the host.</summary>
        private static void DealDamage(Vector3 position, string shooterId, Item weapon)
        {
            GameWorld world = Singleton<GameWorld>.Instance;
            Player shooter = world.GetAlivePlayerByProfileID(shooterId);
            int raidId = shooter != null ? shooter.RaidId : -1;
            if (Singleton<GlobalEventDispatcher>.Instantiated)
            {
                Singleton<GlobalEventDispatcher>.Instance.GrenadeExplosion(position, raidId, false, 0f, 0f, 0);
            }

            var getDamage = new Func<DamageInfo>(() => new DamageInfo
            {
                DamageType = EDamageType.Artillery,
                ArmorDamage = ArmorDamage,
                Direction = Vector3.zero,
                Player = shooter != null ? world.GetAlivePlayerBridgeByRaidID(raidId) : null,
                Weapon = weapon,
                IsForwardHit = true
            });
            ExplosionSharedMethods.Explosion(new Warhead().Cast<IExplosiveItem>(), position, raidId,
                world.SharedBallisticsCalculator, weapon, getDamage, 0f, 0f, null, false);
        }

        /// <summary>A client only feels it: the host does the rest.</summary>
        private static void Stagger(Vector3 position)
        {
            Player player = GamePlayerOwner.MyPlayer;
            if (player == null || !player.HealthController.IsAlive)
            {
                return;
            }

            ExplosionSettings settings = SaniSettings.Current.Explosion;
            MuzzleBlast.Shake(position, settings.Radius * 3f, 1f);
            Vector3 contusion = Warhead.GetContusion(settings);
            float distance = Vector3.Distance(player.Position, position);
            float seconds = Mathf.InverseLerp(contusion.y, contusion.x, distance) * contusion.z;
            if (seconds > 2f && !Physics.Linecast(position, player.PlayerBones.Ribcage.position,
                    LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
            {
                player.ActiveHealthController?.DoContusion(seconds, 1f);
            }
        }

        /// <summary>The round, as the game's explosion code sees it.</summary>
        public sealed class Warhead : Il2CppSystem.Object, IExplosiveItem
        {
            private const float ContusionSeconds = 16f;

            public Warhead(IntPtr pointer) : base(pointer)
            {
            }

            public Warhead() : base(ClassInjector.DerivedConstructorPointer<Warhead>())
            {
                ClassInjector.DerivedConstructorBody(this);
            }

            private static ExplosionSettings Settings => SaniSettings.Current.Explosion;

            // These three are a near distance, a far one, and the effect at the near one.
            public Vector3 Blindness => Vector3.zero;
            public Vector3 Contusion => GetContusion(Settings);
            public Vector3 ArmorDistanceDistanceDamage => new(Settings.FullDamageRadius, Settings.Radius, ArmorDamage);
            public float MinExplosionDistance => Settings.FullDamageRadius;
            public float MaxExplosionDistance => Settings.Radius;
            public int FragmentsCount => Settings.Fragments;
            public float GetStrength => Settings.Damage;
            public bool IsDummy => false;

            public Ammo CreateFragment()
            {
                return Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(false), Settings.FragmentId, null).As<Ammo>();
            }

            public static Vector3 GetContusion(ExplosionSettings settings)
            {
                return new Vector3(settings.FullDamageRadius * 2f, settings.ContusionRadius, ContusionSeconds);
            }
        }
    }
}
