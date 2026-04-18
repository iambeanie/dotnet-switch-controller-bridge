using System.Net;
using System.Net.Sockets;
using System.Text;
using SwitchCommunicationBridge.Protocol;

namespace SwitchCommunicationBridge.PiHost;

internal sealed class PiHostServer
{
    private readonly IBackendAdapter _backendAdapter;
    private readonly string _listenHost;
    private readonly int _listenPort;
    private readonly TimeSpan _heartbeatTimeout;
    private long _lastAcknowledgedSequence;
    private string? _lastError;
    private int _activeClient;

    public PiHostServer(IBackendAdapter backendAdapter, string listenHost, int listenPort, TimeSpan heartbeatTimeout)
    {
        _backendAdapter = backendAdapter;
        _listenHost = listenHost;
        _listenPort = listenPort;
        _heartbeatTimeout = heartbeatTimeout;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await _backendAdapter.StartAsync(cancellationToken);

        var ipAddress = _listenHost == "0.0.0.0" ? IPAddress.Any : IPAddress.Parse(_listenHost);
        using var listener = new TcpListener(ipAddress, _listenPort);
        listener.Start();
        Console.WriteLine($"PiHostServer bound to {ipAddress}:{_listenPort}");

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            Console.WriteLine($"Accepted connection from {client.Client.RemoteEndPoint}");

            if (Interlocked.CompareExchange(ref _activeClient, 1, 0) != 0)
            {
                Console.WriteLine("Rejecting connection because another client is already active.");
                await RejectClientAsync(client, cancellationToken);
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), cancellationToken);
        }
    }

    private async Task RejectClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using var _ = client;
        using var stream = client.GetStream();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        var error = new ErrorMessage(0, "client_already_connected", "Another client session is already active.", DateTimeOffset.UtcNow);
        Console.WriteLine($"Sending rejection to {client.Client.RemoteEndPoint}.");
        await writer.WriteLineAsync(ProtocolJson.Serialize(error).AsMemory(), cancellationToken);
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCancellationToken)
    {
        long expectedSequence = 1;
        var sessionId = Guid.NewGuid().ToString("N");
        var remoteEndPoint = client.Client.RemoteEndPoint?.ToString() ?? "<unknown>";

        try
        {
            client.NoDelay = true;
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, false, leaveOpen: true);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

            while (!serverCancellationToken.IsCancellationRequested)
            {
                var line = await ReadLineWithTimeoutAsync(reader, _heartbeatTimeout, serverCancellationToken);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                Console.WriteLine($"Received from {remoteEndPoint}: {line}");
                var message = ProtocolJson.Deserialize(line);
                Console.WriteLine($"Parsed {message.MessageType} from {remoteEndPoint}.");

                switch (message)
                {
                    case ClientHelloMessage:
                        _lastError = null;
                        Console.WriteLine($"Sending server hello to {remoteEndPoint} with session {sessionId}.");
                        if (!await TrySendAsync(
                                writer,
                                new ServerHelloMessage(Environment.MachineName, sessionId, "1.0", DateTimeOffset.UtcNow),
                                remoteEndPoint,
                                serverCancellationToken))
                        {
                            return;
                        }

                        if (!await SendStatusAsync(writer, remoteEndPoint, serverCancellationToken))
                        {
                            return;
                        }
                        break;

                    case StateUpdateMessage stateUpdate:
                        if (stateUpdate.Sequence != expectedSequence)
                        {
                            _lastError = $"Unexpected sequence {stateUpdate.Sequence}. Expected {expectedSequence}.";
                            Console.WriteLine(_lastError);
                            if (!await TrySendAsync(
                                    writer,
                                    new ErrorMessage(stateUpdate.Sequence, "sequence_mismatch", _lastError, DateTimeOffset.UtcNow),
                                    remoteEndPoint,
                                    serverCancellationToken))
                            {
                                return;
                            }

                            continue;
                        }

                        await _backendAdapter.ApplyStateAsync(stateUpdate.State, serverCancellationToken);
                        Interlocked.Exchange(ref _lastAcknowledgedSequence, stateUpdate.Sequence);
                        expectedSequence++;
                        _lastError = null;

                        if (!await TrySendAsync(
                                writer,
                                new AckMessage(stateUpdate.Sequence, DateTimeOffset.UtcNow, "state_applied"),
                                remoteEndPoint,
                                serverCancellationToken))
                        {
                            return;
                        }

                        if (!await SendStatusAsync(writer, remoteEndPoint, serverCancellationToken))
                        {
                            return;
                        }

                        break;

                    case HeartbeatMessage heartbeat:
                        if (heartbeat.Sequence != expectedSequence)
                        {
                            _lastError = $"Unexpected sequence {heartbeat.Sequence}. Expected {expectedSequence}.";
                            Console.WriteLine(_lastError);
                            if (!await TrySendAsync(
                                    writer,
                                    new ErrorMessage(heartbeat.Sequence, "sequence_mismatch", _lastError, DateTimeOffset.UtcNow),
                                    remoteEndPoint,
                                    serverCancellationToken))
                            {
                                return;
                            }

                            continue;
                        }

                        expectedSequence++;
                        _lastError = null;
                        if (!await TrySendAsync(
                                writer,
                                new HeartbeatMessage(heartbeat.Sequence, "server", DateTimeOffset.UtcNow),
                                remoteEndPoint,
                                serverCancellationToken))
                        {
                            return;
                        }

                        break;

                    default:
                        Console.WriteLine($"Unsupported message type {message.MessageType} from {remoteEndPoint}.");
                        if (!await TrySendAsync(
                                writer,
                                new ErrorMessage(0, "unsupported_message", $"Unsupported message '{message.MessageType}'.", DateTimeOffset.UtcNow),
                                remoteEndPoint,
                                serverCancellationToken))
                        {
                            return;
                        }

                        break;
                }
            }
        }
        catch (TimeoutException)
        {
            _lastError = "Heartbeat timeout expired.";
            Console.WriteLine($"{remoteEndPoint}: {_lastError}");
        }
        catch (Exception exception)
        {
            _lastError = exception.Message;
            Console.WriteLine($"{remoteEndPoint}: {exception}");
        }
        finally
        {
            try
            {
                await _backendAdapter.ResetToNeutralAsync(CancellationToken.None);
            }
            catch
            {
            }

            Console.WriteLine($"Closing connection for {remoteEndPoint}.");
            client.Dispose();
            Interlocked.Exchange(ref _activeClient, 0);
        }
    }

    private async Task<bool> SendStatusAsync(StreamWriter writer, string remoteEndPoint, CancellationToken cancellationToken)
    {
        var backendStatus = await _backendAdapter.GetStatusAsync(cancellationToken);
        var status = new PiControllerStatus(
            IsServerListening: true,
            HasActiveClient: Volatile.Read(ref _activeClient) == 1,
            LastAcknowledgedSequence: Interlocked.Read(ref _lastAcknowledgedSequence),
            BackendStatus: backendStatus,
            LastError: _lastError);

        Console.WriteLine($"Sending status: ready={status.BackendStatus.IsReady} enumerated={status.BackendStatus.IsControllerEnumerated} ack={status.LastAcknowledgedSequence} error={status.LastError ?? "<none>"}");
        return await TrySendAsync(writer, new StatusUpdateMessage(status, DateTimeOffset.UtcNow), remoteEndPoint, cancellationToken);
    }

    private static async Task SendAsync(StreamWriter writer, IProtocolMessage message, CancellationToken cancellationToken)
    {
        await writer.WriteLineAsync(ProtocolJson.Serialize(message).AsMemory(), cancellationToken);
    }

    private static async Task<bool> TrySendAsync(StreamWriter writer, IProtocolMessage message, string remoteEndPoint, CancellationToken cancellationToken)
    {
        try
        {
            await SendAsync(writer, message, cancellationToken);
            return true;
        }
        catch (IOException exception) when (exception.InnerException is SocketException socketException && IsClientDisconnect(socketException))
        {
            Console.WriteLine($"{remoteEndPoint}: client disconnected while sending {message.MessageType}.");
            return false;
        }
        catch (SocketException exception) when (IsClientDisconnect(exception))
        {
            Console.WriteLine($"{remoteEndPoint}: client disconnected while sending {message.MessageType}.");
            return false;
        }
    }

    private static bool IsClientDisconnect(SocketException exception)
    {
        return exception.SocketErrorCode is SocketError.ConnectionReset or SocketError.Shutdown
            || (int)exception.SocketErrorCode == 32;
    }

    private static async Task<string?> ReadLineWithTimeoutAsync(StreamReader reader, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var readTask = reader.ReadLineAsync(cancellationToken).AsTask();
        var completedTask = await Task.WhenAny(readTask, Task.Delay(timeout, cancellationToken));
        if (completedTask != readTask)
        {
            throw new TimeoutException("No data received before heartbeat timeout.");
        }

        return await readTask;
    }
}
