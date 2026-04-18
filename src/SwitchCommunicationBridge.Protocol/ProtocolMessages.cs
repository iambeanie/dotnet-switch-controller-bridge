namespace SwitchCommunicationBridge.Protocol;

public enum ProtocolMessageType
{
    ClientHello,
    ServerHello,
    StateUpdate,
    Ack,
    Heartbeat,
    Error,
    StatusUpdate,
}

public interface IProtocolMessage
{
    ProtocolMessageType MessageType { get; }
}

public sealed record ClientHelloMessage(
    string ClientName,
    string ProtocolVersion,
    DateTimeOffset SentAtUtc) : IProtocolMessage
{
    public ProtocolMessageType MessageType => ProtocolMessageType.ClientHello;
}

public sealed record ServerHelloMessage(
    string ServerName,
    string SessionId,
    string ProtocolVersion,
    DateTimeOffset SentAtUtc) : IProtocolMessage
{
    public ProtocolMessageType MessageType => ProtocolMessageType.ServerHello;
}

public sealed record StateUpdateMessage(
    long Sequence,
    ControllerState State,
    DateTimeOffset SentAtUtc) : IProtocolMessage
{
    public ProtocolMessageType MessageType => ProtocolMessageType.StateUpdate;
}

public sealed record AckMessage(
    long Sequence,
    DateTimeOffset AcceptedAtUtc,
    string? Note = null) : IProtocolMessage
{
    public ProtocolMessageType MessageType => ProtocolMessageType.Ack;
}

public sealed record HeartbeatMessage(
    long Sequence,
    string Role,
    DateTimeOffset SentAtUtc) : IProtocolMessage
{
    public ProtocolMessageType MessageType => ProtocolMessageType.Heartbeat;
}

public sealed record ErrorMessage(
    long Sequence,
    string Code,
    string Message,
    DateTimeOffset SentAtUtc) : IProtocolMessage
{
    public ProtocolMessageType MessageType => ProtocolMessageType.Error;
}

public sealed record StatusUpdateMessage(
    PiControllerStatus Status,
    DateTimeOffset SentAtUtc) : IProtocolMessage
{
    public ProtocolMessageType MessageType => ProtocolMessageType.StatusUpdate;
}
