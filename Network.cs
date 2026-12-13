using System.Text;
using System.Text.Json;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using TacticalRequests.Core;

namespace TacticalRequests;

public sealed class RequestMessage : INetMessage
{
    internal const byte Protocol = 7;
    public ulong Context;
    public int Round;
    public Command Command = new(Operation.Create, 0, Need.Vulnerable, 0, Reply.Take);
    public bool ShouldBroadcast => false;
    public bool ShouldBuffer => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.VeryDebug;
    public void Serialize(PacketWriter w)
    {
        if (!Enum.IsDefined(Command.Voice)) throw new InvalidDataException("Invalid tactical voice");
        w.WriteByte(Protocol); w.WriteULong(Context); w.WriteInt(Round);
        w.WriteByte((byte)Command.Op); w.WriteInt(Command.RequestId); w.WriteByte((byte)Command.Need);
        w.WriteUInt(Command.Target); w.WriteByte((byte)Command.Reply); w.WriteByte((byte)Command.Voice);
        w.WriteByte(Command.Potion == null ? (byte)0 : (byte)1);
        if (Command.Potion is { } potion)
        {
            if (!Board.ValidPotion(potion)) throw new InvalidDataException("Invalid potion offer");
            w.WriteULong(potion.Provider); w.WriteInt(potion.Slot);
            var bytes = Encoding.UTF8.GetBytes(potion.Id); w.WriteUShort((ushort)bytes.Length); w.WriteBytes(bytes, bytes.Length);
        }
        w.WriteByte(Command.Card == null ? (byte)0 : (byte)1);
        if (Command.Card is { } card)
        {
            if (!Board.ValidCard(card)) throw new InvalidDataException("Invalid card offer");
            w.WriteULong(card.Provider); w.WriteInt(card.Slot);
            w.WriteByte(card.CombatIndex.HasValue ? (byte)1 : (byte)0);
            if (card.CombatIndex is uint index) w.WriteUInt(index);
            var bytes = Encoding.UTF8.GetBytes(card.Id); w.WriteUShort((ushort)bytes.Length); w.WriteBytes(bytes, bytes.Length);
        }
    }
    public void Deserialize(PacketReader r)
    {
        if (r.ReadByte() != Protocol) throw new InvalidDataException("Unsupported tactical protocol");
        Context = r.ReadULong(); Round = r.ReadInt();
        Command = new((Operation)r.ReadByte(), r.ReadInt(), (Need)r.ReadByte(), r.ReadUInt(), (Reply)r.ReadByte(), Voice: (VoiceChoice)r.ReadByte());
        if (!Enum.IsDefined(Command.Voice)) throw new InvalidDataException("Invalid tactical voice");
        byte flag = r.ReadByte();
        if (flag > 1) throw new InvalidDataException("Invalid potion flag");
        if (flag == 1)
        {
            ulong provider = r.ReadULong(); int slot = r.ReadInt(), count = r.ReadUShort();
            if (count > 400) throw new InvalidDataException("Potion id too large");
            var bytes = new byte[count]; for (int i = 0; i < count; i++) bytes[i] = r.ReadByte();
            var potion = new PotionOffer(provider, slot, Encoding.UTF8.GetString(bytes));
            if (!Board.ValidPotion(potion)) throw new InvalidDataException("Invalid potion offer");
            Command = Command with { Potion = potion };
        }
        byte cardFlag = r.ReadByte();
        if (cardFlag > 1) throw new InvalidDataException("Invalid card flag");
        if (cardFlag == 1)
        {
            ulong provider = r.ReadULong(); int slot = r.ReadInt();
            byte indexed = r.ReadByte();
            if (indexed > 1) throw new InvalidDataException("Invalid combat card flag");
            uint? combatIndex = indexed == 1 ? r.ReadUInt() : null;
            int count = r.ReadUShort();
            if (count > 400) throw new InvalidDataException("Card id too large");
            var bytes = new byte[count]; for (int i = 0; i < count; i++) bytes[i] = r.ReadByte();
            var card = new CardOffer(provider, slot, Encoding.UTF8.GetString(bytes), combatIndex);
            if (!Board.ValidCard(card)) throw new InvalidDataException("Invalid card offer");
            Command = Command with { Card = card };
        }
    }
}

public sealed class SnapshotMessage : INetMessage
{
    public ulong Context;
    public int Round;
    public int Revision;
    public List<Request> Requests = new();
    public bool ShouldBroadcast => false;
    public bool ShouldBuffer => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.VeryDebug;
    public void Serialize(PacketWriter w)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(Requests);
        if (data.Length > 16384) throw new InvalidDataException("Tactical snapshot too large");
        w.WriteByte(RequestMessage.Protocol); w.WriteULong(Context); w.WriteInt(Round); w.WriteInt(Revision);
        w.WriteUShort((ushort)data.Length); w.WriteBytes(data, data.Length);
    }
    public void Deserialize(PacketReader r)
    {
        if (r.ReadByte() != RequestMessage.Protocol) throw new InvalidDataException("Unsupported tactical protocol");
        Context = r.ReadULong(); Round = r.ReadInt(); Revision = r.ReadInt();
        int count = r.ReadUShort();
        if (count > 16384) throw new InvalidDataException("Tactical snapshot too large");
        byte[] data = new byte[count];
        for (int i = 0; i < count; i++) data[i] = r.ReadByte();
        var requests = JsonSerializer.Deserialize<List<Request>>(data);
        if (!SnapshotValidation.IsValid(requests))
            throw new InvalidDataException("Invalid tactical snapshot");
        Requests = requests!;
    }
}

