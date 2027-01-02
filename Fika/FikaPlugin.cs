using System;
using System.Collections;
using System.Reflection;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Fika.Core.Main.Factories;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.LiteNetLib.Utils;
using HarmonyLib;
using Sani.Client;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using FikaCore = Fika.Core.FikaPlugin;

namespace Sani.Fika
{
    [BepInPlugin("com.hazeofdream.sani.fika", "2B11 Sani Fika", "1.0.3")]
    [BepInDependency("com.hazeofdream.sani", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("com.fika.core", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency(Plugin.FikaHeadless, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class FikaPlugin : BasePlugin, ISaniNetwork
    {
        private Sprite _icon;

        public bool IsHost => !FikaBackendUtils.IsClient;

        public PingStyle PingStyle
        {
            get
            {
                var settings = FikaCore.Instance.Settings;
                Color color = settings.PingColor.Value;
                color.a = 1f;
                _icon = _icon != null ? _icon : LoadPingIcon();
                return new PingStyle { Icon = _icon, Color = color, Size = settings.PingSize.Value, Sound = PingFactory.GetPingSound() };
            }
        }

        public override void Load()
        {
            MortarManager.Network = this;

            // A headless host registers them too: Fika rejects packets the host does not know.
            FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(e =>
            {
                e.Manager.RegisterPacket<UsePacket>(OnUse);
                e.Manager.RegisterPacket<StatePacket>(OnState);
                e.Manager.RegisterPacket<JoinPacket, NetPeer>(OnJoin);
                e.Manager.RegisterPacket<PosePacket>(OnPose);
                e.Manager.RegisterPacket<ShotPacket>(OnShot);
                e.Manager.RegisterPacket<HoldPacket>(OnHold);
                e.Manager.RegisterPacket<MarkPacket>(OnMark);
            });
            FikaEventDispatcher.SubscribeEvent<FikaRaidStartedEvent>(OnRaidStarted);
            FikaEventDispatcher.SubscribeEvent<PeerDisconnectedEvent>(OnPeerDisconnected);
            if (!FikaBackendUtils.IsHeadless)
            {
                new ObservedLateUpdatePatch().Enable();
            }
        }

        public void RequestUse(string mortarId, string playerId, bool use)
        {
            Send(new UsePacket { MortarId = mortarId, PlayerId = playerId, Use = use }, DeliveryMethod.ReliableOrdered, false);
        }

        public void SendState(MortarState state)
        {
            Send(new StatePacket { State = state }, DeliveryMethod.ReliableOrdered, true);
        }

        public void SendPose(string mortarId, float yaw, float elevation, bool final)
        {
            // Lost ones do not matter, as long as the last one arrives.
            Send(new PosePacket { MortarId = mortarId, Yaw = yaw, Elevation = elevation },
                final ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable, true);
        }

        public void SendShot(MortarShot shot)
        {
            Send(new ShotPacket { Shot = shot }, DeliveryMethod.ReliableOrdered, true);
        }

        public void SendHold(HoldState state)
        {
            Send(new HoldPacket { State = state }, DeliveryMethod.ReliableOrdered, true);
        }

        public void SendMark(TargetMark mark)
        {
            Send(new MarkPacket { Mark = mark }, DeliveryMethod.ReliableOrdered, true);
        }

        private static void OnRaidStarted(FikaRaidStartedEvent e)
        {
            if (FikaBackendUtils.IsClient)
            {
                Send(new JoinPacket(), DeliveryMethod.ReliableOrdered, false);
            }
        }

        private static void OnPeerDisconnected(PeerDisconnectedEvent e)
        {
            if (FikaBackendUtils.IsServer && e.Peer.Player != null)
            {
                MortarManager.OnPlayerLeft(e.Peer.Player.ProfileId);
            }
        }

        private static void OnJoin(JoinPacket packet, NetPeer peer)
        {
            foreach (MortarState state in MortarManager.States)
            {
                var answer = new StatePacket { State = state };
                FikaGlobals.NetworkManager.SendDataToPeer(ref answer, DeliveryMethod.ReliableOrdered, peer);
            }

            foreach (HoldState state in HeldItems.States)
            {
                var answer = new HoldPacket { State = state };
                FikaGlobals.NetworkManager.SendDataToPeer(ref answer, DeliveryMethod.ReliableOrdered, peer);
            }
        }

        private static void OnUse(UsePacket packet) => MortarManager.OnUseRequested(packet.MortarId, packet.PlayerId, packet.Use);

        private static void OnState(StatePacket packet) => MortarManager.OnState(packet.State);

        private static void OnPose(PosePacket packet) => MortarManager.OnPose(packet.MortarId, packet.Yaw, packet.Elevation);

        private static void OnShot(ShotPacket packet) => MortarManager.OnShot(packet.Shot);

        private static void OnHold(HoldPacket packet) => HeldItems.OnHold(packet.State);

        private static void OnMark(MarkPacket packet) => TargetMarks.OnMark(packet.Mark);

        // Fika keeps its sprites to itself.
        private Sprite LoadPingIcon()
        {
            try
            {
                Type loader = AccessTools.TypeByName("Fika.Core.Bundles.InternalBundleLoader");
                object instance = AccessTools.Property(loader, "Instance").GetValue(null);
                foreach (DictionaryEntry entry in (IDictionary)AccessTools.Method(loader, "GetFikaSprites").Invoke(instance, null))
                {
                    if (entry.Key.ToString() == "PingPoint")
                    {
                        return (Sprite)entry.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.LogWarning($"Could not load Fika's ping icon, using a dot: {ex.Message}");
            }

            return null;
        }

        private static void Send<T>(T packet, DeliveryMethod method, bool broadcast) where T : INetSerializable
        {
            FikaGlobals.NetworkManager?.SendData(ref packet, method, broadcast);
        }
    }

    /// <summary>Fika poses the bodies of other players here.</summary>
    internal sealed class ObservedLateUpdatePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(ObservedPlayer), "LateUpdate");

        [PatchPostfix]
        private static void Postfix(ObservedPlayer __instance)
        {
            if (!__instance.IsAI)
            {
                HeldItems.PoseOther(__instance);
            }
        }
    }
}
