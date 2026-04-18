using SwitchCommunicationBridge.Protocol;

namespace SwitchCommunicationBridge.PiHost;

internal interface IBackendAdapter : IAsyncDisposable
{
    Task StartAsync(CancellationToken cancellationToken);

    Task ApplyStateAsync(ControllerState state, CancellationToken cancellationToken);

    Task ResetToNeutralAsync(CancellationToken cancellationToken);

    Task<BackendStatus> GetStatusAsync(CancellationToken cancellationToken);
}
