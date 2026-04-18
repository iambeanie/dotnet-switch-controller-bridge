using System.Net.Sockets;
using System.Text;
using SwitchCommunicationBridge.Protocol;

namespace SwitchCommunicationBridge;

public sealed class TcpControllerTransport : IControllerTransport
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private TcpClient? _client;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private CancellationTokenSource? _receiveLoopCts;
    private Task? _receiveLoopTask;

    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;

    public event Action<ConnectionState>? StateChanged;

    public event Action<IProtocolMessage>? MessageReceived;

    public event Action<Exception>? TransportFaulted;

    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        if (_client is not null)
        {
            throw new InvalidOperationException("Transport is already connected.");
        }

        SetState(ConnectionState.Connecting);

        var client = new TcpClient();
        await client.ConnectAsync(host, port, cancellationToken);
        client.NoDelay = true;

        var stream = client.GetStream();
        _reader = new StreamReader(stream, Encoding.UTF8, false, leaveOpen: true);
        _writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        _receiveLoopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _receiveLoopTask = ReceiveLoopAsync(_receiveLoopCts.Token);
        _client = client;

        SetState(ConnectionState.Connected);
    }

    public async Task SendAsync(IProtocolMessage message, CancellationToken cancellationToken = default)
    {
        var writer = _writer ?? throw new InvalidOperationException("Transport is not connected.");
        var line = ProtocolJson.Serialize(message);

        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (_client is null)
        {
            SetState(ConnectionState.Disconnected);
            return;
        }

        _receiveLoopCts?.Cancel();
        _client.Close();

        if (_receiveLoopTask is not null)
        {
            try
            {
                await _receiveLoopTask.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _reader?.Dispose();
        _writer?.Dispose();
        _client.Dispose();
        _receiveLoopCts?.Dispose();

        _reader = null;
        _writer = null;
        _client = null;
        _receiveLoopCts = null;
        _receiveLoopTask = null;

        SetState(ConnectionState.Disconnected);
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        _sendLock.Dispose();
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var reader = _reader ?? throw new InvalidOperationException("Transport is not connected.");

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var message = ProtocolJson.Deserialize(line);
                if (message is ServerHelloMessage)
                {
                    SetState(ConnectionState.Ready);
                }

                MessageReceived?.Invoke(message);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            SetState(ConnectionState.Faulted);
            TransportFaulted?.Invoke(exception);
        }
        finally
        {
            if (State != ConnectionState.Faulted)
            {
                SetState(ConnectionState.Disconnected);
            }
        }
    }

    private void SetState(ConnectionState state)
    {
        if (State == state)
        {
            return;
        }

        State = state;
        StateChanged?.Invoke(state);
    }
}
