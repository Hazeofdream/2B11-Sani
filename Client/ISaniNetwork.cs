using EFT.UI;
using UnityEngine;

namespace Sani.Client
{
    /// <summary>Who is on a mortar and where it points.</summary>
    public struct MortarState
    {
        public string MortarId;

        /// <summary>Profile of whoever is on it, or empty.</summary>
        public string OperatorId;

        public float Yaw;
        public float Elevation;
    }

    public enum HoldAction : byte
    {
        Carry,
        SetUp,
        PackUp
    }

    /// <summary>A mortar or a crate in someone's hands.</summary>
    public struct HoldState
    {
        public string PlayerId;

        /// <summary>What they hold, or empty when they put it away.</summary>
        public string ItemId;

        public DeployKind Kind;

        public HoldAction Action;

        /// <summary>Where they set it up or pack it up.</summary>
        public Vector3 Spot;

        /// <summary>Which way they face there.</summary>
        public float Yaw;
    }

    /// <summary>A round that was just dropped down the barrel.</summary>
    public struct MortarShot
    {
        public string MortarId;
        public string ShooterId;
        public Trajectory Path;
    }

    /// <summary>A target someone marked with a rangefinder.</summary>
    public struct TargetMark
    {
        public string PlayerId;
        public string PlayerName;
        public Vector3 Position;
        public Color Color;
    }

    /// <summary>How pings look and sound for this player.</summary>
    public struct PingStyle
    {
        /// <summary>Null for a plain dot.</summary>
        public Sprite Icon;
        public Color Color;
        public float Size;
        public EUISoundType Sound;
    }

    /// <summary>Implemented by the Fika add-on; without it you are the host and there is nobody to tell.</summary>
    public interface ISaniNetwork
    {
        /// <summary>The host decides who gets on a mortar, and deals the damage.</summary>
        bool IsHost { get; }

        /// <summary>Asks the host to get on or off.</summary>
        void RequestUse(string mortarId, string playerId, bool use);

        /// <summary>Host only.</summary>
        void SendState(MortarState state);

        void SendPose(string mortarId, float yaw, float elevation, bool final);

        void SendShot(MortarShot shot);

        void SendHold(HoldState state);

        void SendMark(TargetMark mark);

        /// <summary>The player's own settings for Fika's pings.</summary>
        PingStyle PingStyle { get; }
    }
}
