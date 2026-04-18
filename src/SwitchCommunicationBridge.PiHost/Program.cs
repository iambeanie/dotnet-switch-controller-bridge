using SwitchCommunicationBridge.Protocol;
using SwitchCommunicationBridge.PiHost;

var options = PiHostOptions.Parse(args);
await using IBackendAdapter backendAdapter = options.BackendMode.Equals("process", StringComparison.OrdinalIgnoreCase)
    ? new BackendProcessAdapter(options.BackendProcessPath ?? throw new InvalidOperationException("Missing --backend-process-path for process backend mode."), options.BackendProcessArguments)
    : new NoopBackendAdapter();

var server = new PiHostServer(
    backendAdapter,
    options.ListenHost,
    options.ListenPort,
    TimeSpan.FromSeconds(options.HeartbeatTimeoutSeconds));

using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    shutdown.Cancel();
};

Console.WriteLine($"Pi host listening on {options.ListenHost}:{options.ListenPort} with backend mode '{options.BackendMode}'.");
await server.RunAsync(shutdown.Token);
