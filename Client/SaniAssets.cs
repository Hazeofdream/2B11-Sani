using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Comfort.Common;
using CommonAssets.Scripts.ArtilleryShelling.Client.Audio;
using Diz.Jobs;
using Diz.Resources;
using EFT;
using EFT.AssetsManager;
using EFT.CameraControl;
using EFT.InventoryLogic;
using EFT.Particles;
using Il2CppSystems.Effects;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Sani.Client
{
    /// <summary>The models and the game's own sounds, loaded before anyone needs them.</summary>
    internal static class SaniAssets
    {
        private const string SoundBundle = "assets/content/audio/data/soundcontainers/artilleryshellingsounds.bundle";
        private const string SoundAsset = "ArtilleryShellingSounds";

        private const string RoundId = "6770d2b11a5a4e1f3c7b0aff";
        private const string MortarId = "6770d2b11a5a4e1f3c7b0afe";
        private const string CrateId = "6770d2b11a5a4e1f3c7b0afd";

        private static bool _isRequested;
        private static Il2CppSystem.Threading.Tasks.Task _soundTask;
        private static Item _round;
        private static Item _mortar;
        private static Item _crate;

        /// <summary>The sounds of the game's own artillery, or null until they are loaded.</summary>
        public static ArtilleryShellingSoundsSO Sounds { get; private set; }

        /// <summary>Called now and then: raids load the models of what players bring in, but these can also turn up later.</summary>
        public static void Load()
        {
            if (!_isRequested && Singleton<ObjectsFactory>.Instantiated && Singleton<ItemFactory>.Instantiated &&
                Singleton<ObjectsFactory>.Instance.GetPools(ObjectsFactory.PoolsCategory.Raid) is { } pools)
            {
                _isRequested = true;
                LoadModels(pools);
                if (!Plugin.IsHeadless)
                {
                    _soundTask = EasyAssetsExtensions.LoadBundles(
                        Singleton<IEasyAssets>.Instance.Retain(new[] { SoundBundle }.ToIl2CppList()));
                }
            }

            if (_soundTask != null && _soundTask.IsCompleted)
            {
                _soundTask = null;
                Sounds = Singleton<IEasyAssets>.Instance.GetAsset<ArtilleryShellingSoundsSO>(SoundBundle, SoundAsset);
            }
        }

        public static void Unload()
        {
            _isRequested = false;
            _soundTask = null;
            _round = null;
            _mortar = null;
            _crate = null;
        }

        /// <summary>A stand-in for every round that was fired.</summary>
        public static Item Round =>
            _round ??= Singleton<ItemFactory>.Instance.CreateItem(RoundId, GameExtensions.RoundTemplate, null);

        /// <summary>A stand-in for the mortars in people's hands.</summary>
        public static Item Mortar =>
            _mortar ??= Singleton<ItemFactory>.Instance.CreateItem(MortarId, GameExtensions.MortarTemplate, null);

        /// <summary>The same for crates.</summary>
        public static Item Crate =>
            _crate ??= Singleton<ItemFactory>.Instance.CreateItem(CrateId, GameExtensions.CrateTemplate, null);

        /// <summary>The item to look at, without anything that could be hit or picked up.</summary>
        public static GameObject CreateModel(Item item)
        {
            GameObject model = Singleton<ObjectsFactory>.Instance.CreateCleanLootPrefab(item, ECameraType.Default);
            model.SetActive(true);
            return model;
        }

        public static void Release(GameObject model)
        {
            if (model != null)
            {
                AssetPoolObject.ReturnToPool(model);
            }
        }

        private static void LoadModels(ObjectsFactory.Pools pools)
        {
            var templates = Singleton<ItemFactory>.Instance.ItemTemplates;
            ResourceKey[] keys = new[] { GameExtensions.MortarTemplate, GameExtensions.RoundTemplate, GameExtensions.CrateTemplate }
                .Where(id => templates.ContainsKey(id))
                .Select(id => templates[id].Prefab)
                .Where(key => !pools.PoolsDictionary.ContainsKey(key))
                .ToArray();
            if (keys.Length > 0)
            {
                Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid,
                    ObjectsFactory.AssemblyType.Local,
                    keys.ToIl2CppList().Cast<Il2CppSystem.Collections.Generic.ICollection<ResourceKey>>(),
                    JobYieldPriority.General, null, new Il2CppSystem.Threading.CancellationToken());
            }
        }
    }

    /// <summary>Copies of the game's own explosions, at the size of a mortar's.</summary>
    internal static class SaniEffects
    {
        // The game's own 82mm artillery.
        private const string Artillery = "Artillery_mine";
        private const float BlastScale = 3f;
        private const string Smoky = "big_smoky_explosion";
        private const float MuzzleScale = 0.5f;

        private static BasicParticleSystemMediator _blast;
        private static BasicParticleSystemMediator _muzzle;

        public static void PlayBlast(Vector3 position)
        {
            // The original brings the sound and the crater.
            Singleton<Effects>.Instance.EmitGrenade(Artillery, position, Vector3.up);
            Play(ref _blast, Artillery, BlastScale, position, Vector3.up);
        }

        public static void PlayMuzzle(Vector3 position, Vector3 direction)
        {
            Play(ref _muzzle, Smoky, MuzzleScale, position, direction);
        }

        private static void Play(ref BasicParticleSystemMediator effect, string name, float scale, Vector3 position, Vector3 direction)
        {
            // It goes with the raid, like the original.
            if (effect == null)
            {
                effect = Create(name, scale);
            }

            if (effect != null)
            {
                effect.Emit(position, Quaternion.LookRotation(direction));
            }
        }

        private static BasicParticleSystemMediator Create(string name, float scale)
        {
            Effects effects = Singleton<Effects>.Instance;
            BasicParticleSystemMediator original = effects.EffectsArray.FirstOrDefault(effect => effect.Name == name)?.BasicParticleSystemMediator;
            if (original == null)
            {
                return null;
            }

            BasicParticleSystemMediator copy = Object.Instantiate(original, effects.transform);
            copy.transform.localScale = Vector3.one * scale;
            foreach (ParticleSystem particles in copy.GetComponentsInChildren<ParticleSystem>(true))
            {
                ParticleSystem.MainModule main = particles.main;
                main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            }

            return copy;
        }
    }

    internal static class SaniSounds
    {
        private const int HandlingRange = 25;
        private const int LoadRange = 30;
        private const int FireRange = 350;
        private const int WhistleRange = 160;

        private static readonly Dictionary<string, AudioClip> Clips = new();

        public static void PlayLoad(Vector3 position)
        {
            Play(GetClip("load"), position, BetterAudio.AudioSourceGroupType.Character, LoadRange, false);
        }

        /// <summary>While someone sets it up: "plate", "legs" or "feet" of a mortar, "crate" or "lid" of a crate.</summary>
        public static void PlayHandling(string part, Vector3 position)
        {
            if (!Plugin.IsHeadless)
            {
                Play(GetClip(part), position, BetterAudio.AudioSourceGroupType.Character, HandlingRange, false);
            }
        }

        public static void PlayFire(Vector3 position)
        {
            Play(GetClip("fire"), position, BetterAudio.AudioSourceGroupType.Gunshots, FireRange, false);

            // From afar it is the game's own artillery.
            if (SaniAssets.Sounds?.mortarShots is { IsValid: true } far)
            {
                Play(far.GetClip(false), position, BetterAudio.AudioSourceGroupType.Gunshots, far.GetMaxDistance(), false);
            }
        }

        /// <summary>Plays until it is given to <see cref="Stop"/>. Null when the game's sound is not there.</summary>
        public static BetterSource PlayWhistle(Vector3 position)
        {
            return SaniAssets.Sounds?.shellWhistleLoop is { IsValid: true } whistle
                ? Play(whistle.GetClip(false), position, BetterAudio.AudioSourceGroupType.Environment, WhistleRange, true)
                : null;
        }

        public static void Stop(BetterSource source)
        {
            if (source != null)
            {
                source.Release(0.05f);
            }
        }

        private static BetterSource Play(AudioClip clip, Vector3 position, BetterAudio.AudioSourceGroupType group, int range, bool isLooped)
        {
            try
            {
                if (clip == null || !Singleton<BetterAudio>.Instantiated)
                {
                    return null;
                }

                PlayOptions options = PlayOptions.Default;
                options.volume = Plugin.Volume.Value;
                options.isLooped = isLooped;
                BetterSource source = Singleton<BetterAudio>.Instance.PlayAtPoint(position, clip, group, range, ref options);
                if (source != null)
                {
                    source.SetBaseVolume(options.volume);
                    source.UpdateSourceVolume();
                }

                return source;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Could not play {clip.name}: {ex.Message}");
                return null;
            }
        }

        private static AudioClip GetClip(string name)
        {
            if (Clips.TryGetValue(name, out AudioClip clip) && clip != null)
            {
                return clip;
            }

            using var reader = new BinaryReader(typeof(SaniSounds).Assembly.GetManifestResourceStream(name + ".wav"));
            reader.ReadBytes(12);
            int channels = 1, rate = 48000;
            while (true)
            {
                string chunk = Encoding.ASCII.GetString(reader.ReadBytes(4));
                byte[] data = reader.ReadBytes(reader.ReadInt32());
                if (chunk == "fmt ")
                {
                    channels = BitConverter.ToInt16(data, 2);
                    rate = BitConverter.ToInt32(data, 4);
                }
                else if (chunk == "data")
                {
                    var samples = new float[data.Length / 2];
                    for (int i = 0; i < samples.Length; i++)
                    {
                        samples[i] = BitConverter.ToInt16(data, i * 2) / 32768f;
                    }

                    clip = AudioClip.Create("Sani_" + name, samples.Length / channels, channels, rate, false);
                    clip.SetData(samples, 0);
                    clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    return Clips[name] = clip;
                }
            }
        }
    }
}
