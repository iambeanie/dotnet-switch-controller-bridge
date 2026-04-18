using System.Text.Json;
using System.Text.Json.Serialization;

namespace SwitchCommunicationBridge.Protocol;

public static class ProtocolJson
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        WriteIndented = false,
    };

    public static string Serialize(IProtocolMessage message)
    {
        var payload = JsonSerializer.SerializeToElement(message, message.GetType(), SerializerOptions);
        var envelope = new ProtocolEnvelope(message.MessageType, payload);
        return JsonSerializer.Serialize(envelope, SerializerOptions);
    }

    public static IProtocolMessage Deserialize(string line)
    {
        var envelope = JsonSerializer.Deserialize<ProtocolEnvelope>(line, SerializerOptions)
            ?? throw new InvalidOperationException("Protocol envelope was empty.");

        return envelope.MessageType switch
        {
            ProtocolMessageType.ClientHello => envelope.Payload.Deserialize<ClientHelloMessage>(SerializerOptions)
                ?? throw new InvalidOperationException("Invalid ClientHello payload."),
            ProtocolMessageType.ServerHello => envelope.Payload.Deserialize<ServerHelloMessage>(SerializerOptions)
                ?? throw new InvalidOperationException("Invalid ServerHello payload."),
            ProtocolMessageType.StateUpdate => envelope.Payload.Deserialize<StateUpdateMessage>(SerializerOptions)
                ?? throw new InvalidOperationException("Invalid StateUpdate payload."),
            ProtocolMessageType.Ack => envelope.Payload.Deserialize<AckMessage>(SerializerOptions)
                ?? throw new InvalidOperationException("Invalid Ack payload."),
            ProtocolMessageType.Heartbeat => envelope.Payload.Deserialize<HeartbeatMessage>(SerializerOptions)
                ?? throw new InvalidOperationException("Invalid Heartbeat payload."),
            ProtocolMessageType.Error => envelope.Payload.Deserialize<ErrorMessage>(SerializerOptions)
                ?? throw new InvalidOperationException("Invalid Error payload."),
            ProtocolMessageType.StatusUpdate => envelope.Payload.Deserialize<StatusUpdateMessage>(SerializerOptions)
                ?? throw new InvalidOperationException("Invalid StatusUpdate payload."),
            _ => throw new ArgumentOutOfRangeException(nameof(envelope.MessageType), envelope.MessageType, "Unknown message type."),
        };
    }

    private sealed record ProtocolEnvelope(ProtocolMessageType MessageType, JsonElement Payload);
}
