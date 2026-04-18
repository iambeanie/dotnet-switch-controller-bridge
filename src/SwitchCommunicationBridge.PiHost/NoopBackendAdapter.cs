using SwitchCommunicationBridge.Protocol;

namespace SwitchCommunicationBridge.PiHost;

internal sealed class NoopBackendAdapter : IBackendAdapter
{
    private ControllerState _lastState = ControllerState.Neutral;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    public Task ApplyStateAsync(ControllerState state, CancellationToken cancellationToken)
    {
        _lastState = state;
        return Task.CompletedTask;
    }

    public Task ResetToNeutralAsync(CancellationToken cancellationToken)
    {
        _lastState = ControllerState.Neutral;
        return Task.CompletedTask;
    }

    public Task<BackendStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(new BackendStatus(true, false, "noop", _lastState.ToString()));
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}
