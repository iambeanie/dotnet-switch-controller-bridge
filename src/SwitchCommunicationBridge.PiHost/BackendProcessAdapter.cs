using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using SwitchCommunicationBridge.Protocol;

namespace SwitchCommunicationBridge.PiHost;

internal sealed class BackendProcessAdapter : IBackendAdapter
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
        },
    };

    private readonly string _processPath;
    private readonly string? _processArguments;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _statusLock = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<BackendCommandResult>> _pendingCommands = new();
    private Process? _process;
    private StreamWriter? _writer;
    private BackendStatus _status = new(false, false, "process", "backend process not started");
    private long _nextCommandId;

    public BackendProcessAdapter(string processPath, string? processArguments)
    {
        _processPath = processPath;
        _processArguments = processArguments;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_processPath))
        {
            throw new FileNotFoundException("Backend process path was not found.", _processPath);
        }

        Console.WriteLine($"Starting backend process '{_processPath} {_processArguments}'.");

        var startInfo = new ProcessStartInfo
        {
            FileName = _processPath,
            Arguments = _processArguments ?? string.Empty,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start backend process.");
        _writer = _process.StandardInput;
        Console.WriteLine($"Backend process started with pid {_process.Id}.");

        _ = Task.Run(() => ConsumeOutputAsync(_process.StandardOutput, cancellationToken), cancellationToken);
        _ = Task.Run(() => ConsumeErrorsAsync(_process.StandardError, cancellationToken), cancellationToken);

        Console.WriteLine("Sending backend initialize command.");
        await SendCommandAsync("initialize", ControllerState.Neutral, cancellationToken);
        Console.WriteLine("Backend initialize command sent.");
    }

    public Task ApplyStateAsync(ControllerState state, CancellationToken cancellationToken)
    {
        return SendCommandAsync("applyState", state, cancellationToken);
    }

    public Task ResetToNeutralAsync(CancellationToken cancellationToken)
    {
        return SendCommandAsync("resetToNeutral", ControllerState.Neutral, cancellationToken);
    }

    public Task<BackendStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        lock (_statusLock)
        {
            return Task.FromResult(_status);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_writer is not null)
            {
                await SendCommandAsync("shutdown", ControllerState.Neutral, CancellationToken.None);
                _writer.Dispose();
            }
        }
        catch
        {
        }

        if (_process is not null && !_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }

        _process?.Dispose();
        _writeLock.Dispose();
    }

    private async Task SendCommandAsync(string type, ControllerState state, CancellationToken cancellationToken)
    {
        var writer = _writer ?? throw new InvalidOperationException("Backend process is not started.");
        var command = new BackendCommand(Interlocked.Increment(ref _nextCommandId), type, state);
        var line = JsonSerializer.Serialize(command, SerializerOptions);
        Console.WriteLine($"Backend command -> {line}");
        var completion = new TaskCompletionSource<BackendCommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pendingCommands.TryAdd(command.CommandId, completion))
        {
            throw new InvalidOperationException($"Backend command id collision for {command.CommandId}.");
        }

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken);
            await writer.FlushAsync(cancellationToken);
        }
        catch
        {
            _pendingCommands.TryRemove(command.CommandId, out _);
            throw;
        }
        finally
        {
            _writeLock.Release();
        }

        BackendCommandResult result;
        try
        {
            result = await completion.Task.WaitAsync(cancellationToken);
        }
        catch
        {
            _pendingCommands.TryRemove(command.CommandId, out _);
            throw;
        }

        if (!result.Success)
        {
            throw new InvalidOperationException(result.Error ?? $"Backend command '{type}' failed.");
        }
    }

    private async Task ConsumeOutputAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    break;
                }

                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;

                    if (root.TryGetProperty("eventType", out var eventTypeProperty))
                    {
                        switch (eventTypeProperty.GetString())
                        {
                            case "status":
                            {
                                var evt = JsonSerializer.Deserialize<BackendStatusEvent>(line, SerializerOptions);
                                if (evt is not null)
                                {
                                    Console.WriteLine($"Backend status <- ready={evt.IsReady} enumerated={evt.IsControllerEnumerated} error={evt.LastError ?? "<none>"}");

                                    lock (_statusLock)
                                    {
                                        _status = new BackendStatus(evt.IsReady, evt.IsControllerEnumerated, "process", evt.LastError);
                                    }
                                }

                                break;
                            }
                            case "commandResult":
                            {
                                var result = JsonSerializer.Deserialize<BackendCommandResult>(line, SerializerOptions);
                                if (result is not null && _pendingCommands.TryRemove(result.CommandId, out var completion))
                                {
                                    completion.TrySetResult(result);
                                }

                                break;
                            }
                            default:
                                Console.WriteLine($"Backend stdout (unknown event) <- {line}");
                                break;
                        }

                        continue;
                    }

                    var legacyStatus = JsonSerializer.Deserialize<BackendStatusEvent>(line, SerializerOptions);
                    if (legacyStatus is null)
                    {
                        continue;
                    }

                    Console.WriteLine($"Backend status <- ready={legacyStatus.IsReady} enumerated={legacyStatus.IsControllerEnumerated} error={legacyStatus.LastError ?? "<none>"}");

                    lock (_statusLock)
                    {
                        _status = new BackendStatus(legacyStatus.IsReady, legacyStatus.IsControllerEnumerated, "process", legacyStatus.LastError);
                    }
                }
                catch (JsonException)
                {
                    Console.WriteLine($"Backend stdout (non-json) <- {line}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            FailPendingCommands(new IOException("Backend process output closed before confirming pending command."));
        }
    }

    private async Task ConsumeErrorsAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                break;
            }

            Console.WriteLine($"Backend stderr <- {line}");

            lock (_statusLock)
            {
                _status = _status with { LastError = line };
            }
        }
    }

    private void FailPendingCommands(Exception exception)
    {
        foreach (var pendingCommand in _pendingCommands)
        {
            if (_pendingCommands.TryRemove(pendingCommand.Key, out var completion))
            {
                completion.TrySetException(exception);
            }
        }
    }

    private sealed record BackendCommand(long CommandId, string Type, ControllerState State);

    private sealed record BackendCommandResult(string EventType, long CommandId, bool Success, string? Error);

    private sealed record BackendStatusEvent(string EventType, bool IsReady, bool IsControllerEnumerated, string? LastError);
}
