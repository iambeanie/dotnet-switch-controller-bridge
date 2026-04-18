using SwitchCommunicationBridge;
using SwitchCommunicationBridge.Protocol;
using System.Globalization;

await using var transport = new TcpControllerTransport();
await using var client = new SwitchControllerClient(transport, "ConsoleHarness");

client.ConnectionStateChanged += state => Console.WriteLine($"[connection] {state}");
client.AckReceived += ack => Console.WriteLine($"[ack] seq={ack.Sequence} note={ack.Note}");
client.StatusUpdated += status => Console.WriteLine($"[status] backendReady={status.BackendStatus.IsReady} enumerated={status.BackendStatus.IsControllerEnumerated} ack={status.LastAcknowledgedSequence} error={status.LastError ?? "<none>"}");
client.ErrorReceived += error => Console.WriteLine($"[error] seq={error.Sequence} code={error.Code} message={error.Message}");
client.TransportFaulted += exception => Console.WriteLine($"[transport-fault] {exception.Message}");

Console.WriteLine("SwitchCommunicationBridge console harness");
Console.WriteLine("Commands: connect [host] [port], disconnect, press <button...>, release <button...>, tap <button...> [ms], stick <left|right> <x> <y>, dpad <direction>, state, neutral, status, ping, quit");
Console.WriteLine("`press` holds buttons until released. Repeating `press` on a held button re-sends the same state. Use `tap` for momentary actions.");

while (true)
{
    Console.Write("> ");
    var input = Console.ReadLine();
    if (string.IsNullOrWhiteSpace(input))
    {
        continue;
    }

    var parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    var command = parts[0].ToLowerInvariant();

    try
    {
        switch (command)
        {
            case "connect":
            {
                var host = parts.Length > 1 ? parts[1] : "127.0.0.1";
                var port = parts.Length > 2 ? int.Parse(parts[2]) : 5000;
                await client.ConnectAsync(host, port);
                break;
            }
            case "disconnect":
                await client.DisconnectAsync();
                break;
            case "press":
            {
                var buttons = ParseButtons(parts.Skip(1)).ToArray();
                var alreadyHeld = buttons.Where(client.CurrentState.IsPressed).ToArray();
                if (alreadyHeld.Length > 0)
                {
                    Console.WriteLine($"[warn] already held: {string.Join(", ", alreadyHeld)}");
                }

                await client.PressAsync(buttons);
                PrintState(client);
                break;
            }
            case "release":
            {
                var buttons = ParseButtons(parts.Skip(1)).ToArray();
                var alreadyReleased = buttons.Where(button => !client.CurrentState.IsPressed(button)).ToArray();
                if (alreadyReleased.Length > 0)
                {
                    Console.WriteLine($"[warn] not currently held: {string.Join(", ", alreadyReleased)}");
                }

                await client.ReleaseAsync(buttons);
                PrintState(client);
                break;
            }
            case "tap":
            {
                var (buttons, durationMs) = ParseTapArguments(parts);
                await client.TapAsync(buttons, TimeSpan.FromMilliseconds(durationMs));
                PrintState(client);
                break;
            }
            case "stick":
            {
                var stickId = Enum.Parse<StickId>(parts[1], ignoreCase: true);
                var x = float.Parse(parts[2], CultureInfo.InvariantCulture);
                var y = float.Parse(parts[3], CultureInfo.InvariantCulture);
                await client.SetStickAsync(stickId, new StickPosition(x, y));
                PrintState(client);
                break;
            }
            case "dpad":
                await client.SetDPadAsync(ParseDPad(parts[1]));
                PrintState(client);
                break;
            case "state":
                PrintState(client);
                break;
            case "neutral":
                await client.ResetToNeutralAsync();
                PrintState(client);
                break;
            case "status":
                Console.WriteLine(client.LastStatus is null ? "No status received yet." : client.LastStatus.ToString());
                break;
            case "ping":
                await client.SendHeartbeatAsync();
                break;
            case "quit":
            case "exit":
                await client.DisconnectAsync();
                return;
            default:
                Console.WriteLine($"Unknown command '{command}'.");
                break;
        }
    }
    catch (Exception exception)
    {
        Console.WriteLine($"Command failed: {exception.Message}");
    }
}

static IEnumerable<ControllerButton> ParseButtons(IEnumerable<string> values)
{
    foreach (var value in values)
    {
        yield return ParseButton(value);
    }
}

static ControllerButton ParseButton(string value)
{
    return Enum.Parse<ControllerButton>(value, ignoreCase: true);
}

static DPadDirection ParseDPad(string value)
{
    var normalized = value.Replace("-", string.Empty, StringComparison.OrdinalIgnoreCase);
    return Enum.Parse<DPadDirection>(normalized, ignoreCase: true);
}

static (ControllerButton[] Buttons, int DurationMs) ParseTapArguments(string[] parts)
{
    if (parts.Length < 2)
    {
        throw new ArgumentException("tap requires at least one button.");
    }

    var durationIndex = parts.Length - 1;
    var hasExplicitDuration = int.TryParse(parts[durationIndex], out var durationMs);
    var buttonValues = hasExplicitDuration ? parts.Skip(1).Take(parts.Length - 2) : parts.Skip(1);
    var buttons = ParseButtons(buttonValues).ToArray();
    if (buttons.Length == 0)
    {
        throw new ArgumentException("tap requires at least one button.");
    }

    return (buttons, hasExplicitDuration ? durationMs : 100);
}

static void PrintState(SwitchControllerClient client)
{
    Console.WriteLine($"[state] {client.CurrentState}");
}
