using SwitchCommunicationBridge.Protocol;

namespace SwitchCommunicationBridge;

public sealed class SwitchControllerClient : IAsyncDisposable
{
    private readonly IControllerTransport _transport;
    private readonly string _clientName;
    private readonly object _stateLock = new();
    private readonly TimeSpan _heartbeatInterval = TimeSpan.FromSeconds(3);
    private long _nextSequence;
    private ControllerState _currentState = ControllerState.Neutral;
    private CancellationTokenSource? _heartbeatCts;
    private Task? _heartbeatTask;

    public SwitchControllerClient(IControllerTransport transport, string? clientName = null)
    {
        _transport = transport;
        _clientName = string.IsNullOrWhiteSpace(clientName) ? Environment.MachineName : clientName;
        _transport.MessageReceived += HandleMessage;
        _transport.StateChanged += HandleTransportStateChanged;
        _transport.TransportFaulted += exception => TransportFaulted?.Invoke(exception);
    }

    public ConnectionState ConnectionState => _transport.State;

    public ControllerState CurrentState
    {
        get
        {
            lock (_stateLock)
            {
                return _currentState;
            }
        }
    }

    public PiControllerStatus? LastStatus { get; private set; }

    public event Action<ConnectionState>? ConnectionStateChanged;

    public event Action<AckMessage>? AckReceived;

    public event Action<PiControllerStatus>? StatusUpdated;

    public event Action<ErrorMessage>? ErrorReceived;

    public event Action<Exception>? TransportFaulted;

    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        await _transport.ConnectAsync(host, port, cancellationToken);
        var hello = new ClientHelloMessage(_clientName, "1.0", DateTimeOffset.UtcNow);
        await _transport.SendAsync(hello, cancellationToken);
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        return _transport.DisconnectAsync(cancellationToken);
    }

    public Task ApplyChangeAsync(ControllerStateChange change, CancellationToken cancellationToken = default)
    {
        ControllerState nextState;
        lock (_stateLock)
        {
            _currentState = _currentState.Apply(change);
            nextState = _currentState;
        }

        return ApplyStateInternalAsync(nextState, cancellationToken);
    }

    public Task ApplyStateAsync(ControllerState state, CancellationToken cancellationToken = default)
    {
        lock (_stateLock)
        {
            _currentState = state;
        }

        return ApplyStateInternalAsync(state, cancellationToken);
    }

    public Task PressAsync(params ControllerButton[] buttons)
    {
        return ApplyChangeAsync(ControllerStateChange.Press(buttons));
    }

    public Task ReleaseAsync(params ControllerButton[] buttons)
    {
        return ApplyChangeAsync(ControllerStateChange.Release(buttons));
    }

    public Task SetStickAsync(StickId stickId, StickPosition position, CancellationToken cancellationToken = default)
    {
        return ApplyChangeAsync(
            new ControllerStateChange(
                Array.Empty<ControllerButton>(),
                Array.Empty<ControllerButton>(),
                LeftStick: stickId == StickId.Left ? position : null,
                RightStick: stickId == StickId.Right ? position : null),
            cancellationToken);
    }

    public Task SetDPadAsync(DPadDirection direction, CancellationToken cancellationToken = default)
    {
        return ApplyChangeAsync(
            new ControllerStateChange(Array.Empty<ControllerButton>(), Array.Empty<ControllerButton>(), DPad: direction),
            cancellationToken);
    }

    public Task ResetToNeutralAsync(CancellationToken cancellationToken = default)
    {
        return ApplyStateAsync(ControllerState.Neutral, cancellationToken);
    }

    public async Task TapAsync(ControllerButton button, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        await TapAsync(new[] { button }, duration, cancellationToken);
    }

    public async Task TapAsync(IReadOnlyCollection<ControllerButton> buttons, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        if (buttons.Count == 0)
        {
            throw new ArgumentException("At least one button is required.", nameof(buttons));
        }

        await PressAsync(buttons.ToArray());
        await Task.Delay(duration, cancellationToken);
        await ReleaseAsync(buttons.ToArray());
    }

    public Task SendHeartbeatAsync(CancellationToken cancellationToken = default)
    {
        var sequence = Interlocked.Increment(ref _nextSequence);
        return _transport.SendAsync(
            new HeartbeatMessage(sequence, "client", DateTimeOffset.UtcNow),
            cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _transport.MessageReceived -= HandleMessage;
        StopHeartbeatLoop();
        await _transport.DisposeAsync();
    }

    private Task ApplyStateInternalAsync(ControllerState state, CancellationToken cancellationToken)
    {
        var sequence = Interlocked.Increment(ref _nextSequence);
        var message = new StateUpdateMessage(sequence, state, DateTimeOffset.UtcNow);
        return _transport.SendAsync(message, cancellationToken);
    }

    private void HandleMessage(IProtocolMessage message)
    {
        switch (message)
        {
            case AckMessage ack:
                AckReceived?.Invoke(ack);
                break;
            case StatusUpdateMessage statusUpdate:
                LastStatus = statusUpdate.Status;
                StatusUpdated?.Invoke(statusUpdate.Status);
                break;
            case ErrorMessage error:
                ErrorReceived?.Invoke(error);
                break;
        }
    }

    private void HandleTransportStateChanged(ConnectionState state)
    {
        if (state == ConnectionState.Ready)
        {
            StartHeartbeatLoop();
        }
        else if (state is ConnectionState.Disconnected or ConnectionState.Faulted)
        {
            StopHeartbeatLoop();
        }

        ConnectionStateChanged?.Invoke(state);
    }

    private void StartHeartbeatLoop()
    {
        StopHeartbeatLoop();

        _heartbeatCts = new CancellationTokenSource();
        var cancellationToken = _heartbeatCts.Token;
        _heartbeatTask = Task.Run(async () =>
        {
            try
            {
                using var timer = new PeriodicTimer(_heartbeatInterval);
                while (await timer.WaitForNextTickAsync(cancellationToken))
                {
                    await SendHeartbeatAsync(cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                TransportFaulted?.Invoke(exception);
            }
        }, cancellationToken);
    }

    private void StopHeartbeatLoop()
    {
        _heartbeatCts?.Cancel();
        _heartbeatCts?.Dispose();
        _heartbeatCts = null;
        _heartbeatTask = null;
    }
}
