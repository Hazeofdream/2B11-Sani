using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib.Utils;
using Sani.Client;

namespace Sani.Fika
{
    /// <summary>To the host: someone wants to get on or off.</summary>
    public struct UsePacket : INetSerializable
    {
        public string MortarId;
        public string PlayerId;
        public bool Use;

        public readonly void Serialize(NetDataWriter writer)
        {
            writer.Put(MortarId);
            writer.Put(PlayerId);
            writer.Put(Use);
        }

        public void Deserialize(NetDataReader reader)
        {
            MortarId = reader.GetString();
            PlayerId = reader.GetString();
            Use = reader.GetBool();
        }
    }

    /// <summary>From the host: who is on a mortar now.</summary>
    public struct StatePacket : INetSerializable
    {
        public MortarState State;

        public readonly void Serialize(NetDataWriter writer)
        {
            writer.Put(State.MortarId);
            writer.Put(State.OperatorId);
            writer.Put(State.Yaw);
            writer.Put(State.Elevation);
        }

        public void Deserialize(NetDataReader reader)
        {
            State = new MortarState
            {
                MortarId = reader.GetString(),
                OperatorId = reader.GetString(),
                Yaw = reader.GetFloat(),
                Elevation = reader.GetFloat()
            };
        }
    }

    /// <summary>To the host: someone just loaded in and needs every <see cref="StatePacket"/> and <see cref="HoldPacket"/>.</summary>
    public struct JoinPacket : INetSerializable
    {
        public readonly void Serialize(NetDataWriter writer)
        {
        }

        public readonly void Deserialize(NetDataReader reader)
        {
        }
    }

    /// <summary>From whoever is on a mortar: where it points.</summary>
    public struct PosePacket : INetSerializable
    {
        public string MortarId;
        public float Yaw;
        public float Elevation;

        public readonly void Serialize(NetDataWriter writer)
        {
            writer.Put(MortarId);
            writer.Put(Yaw);
            writer.Put(Elevation);
        }

        public void Deserialize(NetDataReader reader)
        {
            MortarId = reader.GetString();
            Yaw = reader.GetFloat();
            Elevation = reader.GetFloat();
        }
    }

    /// <summary>From whoever has a mortar or a crate in their hands.</summary>
    public struct HoldPacket : INetSerializable
    {
        public HoldState State;

        public readonly void Serialize(NetDataWriter writer)
        {
            writer.Put(State.PlayerId);
            writer.Put(State.ItemId);
            writer.Put((byte)State.Kind);
            writer.Put((byte)State.Action);
            writer.PutUnmanaged(State.Spot);
            writer.Put(State.Yaw);
        }

        public void Deserialize(NetDataReader reader)
        {
            State = new HoldState
            {
                PlayerId = reader.GetString(),
                ItemId = reader.GetString(),
                Kind = (DeployKind)reader.GetByte(),
                Action = (HoldAction)reader.GetByte(),
                Spot = reader.GetUnmanaged<UnityEngine.Vector3>(),
                Yaw = reader.GetFloat()
            };
        }
    }

    /// <summary>From whoever marked a target.</summary>
    public struct MarkPacket : INetSerializable
    {
        public TargetMark Mark;

        public readonly void Serialize(NetDataWriter writer)
        {
            writer.Put(Mark.PlayerId);
            writer.Put(Mark.PlayerName);
            writer.PutUnmanaged(Mark.Position);
            writer.PutUnmanaged(Mark.Color);
        }

        public void Deserialize(NetDataReader reader)
        {
            Mark = new TargetMark
            {
                PlayerId = reader.GetString(),
                PlayerName = reader.GetString(),
                Position = reader.GetUnmanaged<UnityEngine.Vector3>(),
                Color = reader.GetUnmanaged<UnityEngine.Color>()
            };
        }
    }

    /// <summary>From whoever is on a mortar: they fired.</summary>
    public struct ShotPacket : INetSerializable
    {
        public MortarShot Shot;

        public readonly void Serialize(NetDataWriter writer)
        {
            writer.Put(Shot.MortarId);
            writer.Put(Shot.ShooterId);
            writer.PutUnmanaged(Shot.Path.Start);
            writer.PutUnmanaged(Shot.Path.Control);
            writer.PutUnmanaged(Shot.Path.End);
            writer.Put(Shot.Path.Duration);
        }

        public void Deserialize(NetDataReader reader)
        {
            Shot = new MortarShot
            {
                MortarId = reader.GetString(),
                ShooterId = reader.GetString(),
                Path = new Trajectory
                {
                    Start = reader.GetUnmanaged<UnityEngine.Vector3>(),
                    Control = reader.GetUnmanaged<UnityEngine.Vector3>(),
                    End = reader.GetUnmanaged<UnityEngine.Vector3>(),
                    Duration = reader.GetFloat()
                }
            };
        }
    }
}
