namespace SwitchCommunicationBridge.PiHost;

internal sealed record PiHostOptions(
    string ListenHost,
    int ListenPort,
    string BackendMode,
    string? BackendProcessPath,
    string? BackendProcessArguments,
    int HeartbeatTimeoutSeconds)
{
    public static PiHostOptions Parse(string[] args)
    {
        var values = args
            .Chunk(2)
            .Where(chunk => chunk.Length == 2 && chunk[0].StartsWith("--", StringComparison.Ordinal))
            .ToDictionary(chunk => chunk[0], chunk => chunk[1], StringComparer.OrdinalIgnoreCase);

        return new PiHostOptions(
            ListenHost: values.TryGetValue("--listen-host", out var listenHost) ? listenHost : "0.0.0.0",
            ListenPort: values.TryGetValue("--listen-port", out var listenPort) && int.TryParse(listenPort, out var port) ? port : 5000,
            BackendMode: values.TryGetValue("--backend-mode", out var backendMode) ? backendMode : "noop",
            BackendProcessPath: values.TryGetValue("--backend-process-path", out var backendProcessPath) ? backendProcessPath : null,
            BackendProcessArguments: values.TryGetValue("--backend-process-arguments", out var backendProcessArguments) ? backendProcessArguments : null,
            HeartbeatTimeoutSeconds: values.TryGetValue("--heartbeat-timeout-seconds", out var heartbeat) && int.TryParse(heartbeat, out var timeoutSeconds)
                ? timeoutSeconds
                : 10);
    }
}
