using SwitchCommunicationBridge.Protocol;

namespace SwitchCommunicationBridge;

public interface IControllerTransport : IAsyncDisposable
{
    ConnectionState State { get; }

    event Action<ConnectionState>? StateChanged;

    event Action<IProtocolMessage>? MessageReceived;

    event Action<Exception>? TransportFaulted;

    Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default);

    Task SendAsync(IProtocolMessage message, CancellationToken cancellationToken = default);

    Task DisconnectAsync(CancellationToken cancellationToken = default);
}
