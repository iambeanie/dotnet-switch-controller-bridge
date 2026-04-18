# SwitchCommunicationBridge

`SwitchCommunicationBridge` is a .NET client and Raspberry Pi host for sending ordered Nintendo Switch Pro Controller state over the network.

The design center is deterministic controller state, not ad hoc button commands:

- The PC client sends full state snapshots or atomic state changes.
- The Pi host is the authoritative owner of the currently applied controller state.
- Held inputs remain active until explicitly released or until the Pi host neutralizes on fault, timeout, or disconnect.

## Projects

- `src/SwitchCommunicationBridge`: client library for other C# applications
- `src/SwitchCommunicationBridge.Protocol`: shared controller and protocol models
- `src/SwitchCommunicationBridge.PiHost`: Raspberry Pi daemon/service
- `src/SwitchCommunicationBridge.ConsoleHarness`: interactive manual test client
- `tests/SwitchCommunicationBridge.Tests`: lightweight unit coverage
- `tests/SwitchCommunicationBridge.IntegrationTests`: transport/client integration coverage

## Requirements

- .NET SDK `10.0.106` is the current verified local SDK
- The client library currently targets `net10.0`
- The Pi host currently listens on TCP and uses newline-delimited JSON messages

If you want to consume this library from another C# project today, the supported path is a `ProjectReference`. NuGet packaging is not set up yet.

## Add To Another C# Project

Add a project reference to `src/SwitchCommunicationBridge/SwitchCommunicationBridge.csproj`.

From a shell:

```bash
dotnet add /path/to/YourApp.csproj reference /path/to/switchcommunicationbridge/src/SwitchCommunicationBridge/SwitchCommunicationBridge.csproj
```

Or in your `.csproj`:

```xml
<ItemGroup>
  <ProjectReference Include="/path/to/switchcommunicationbridge/src/SwitchCommunicationBridge/SwitchCommunicationBridge.csproj" />
</ItemGroup>
```

Because `SwitchCommunicationBridge` already references `SwitchCommunicationBridge.Protocol`, you do not need to add the protocol project separately.

## Namespaces To Import

```csharp
using SwitchCommunicationBridge;
using SwitchCommunicationBridge.Protocol;
```

## Quick Start

This is the minimal client setup:

```csharp
using SwitchCommunicationBridge;
using SwitchCommunicationBridge.Protocol;

await using var transport = new TcpControllerTransport();
await using var client = new SwitchControllerClient(transport, "MyApp");

await client.ConnectAsync("10.0.0.45", 5000);

await client.PressAsync(ControllerButton.A);
await client.ReleaseAsync(ControllerButton.A);

await client.DisconnectAsync();
```

## Full Example

This example shows connection, event subscription, button presses, stick movement, D-pad updates, full-state application, and neutral reset:

```csharp
using SwitchCommunicationBridge;
using SwitchCommunicationBridge.Protocol;

await using var transport = new TcpControllerTransport();
await using var client = new SwitchControllerClient(transport, "MyAutomationClient");

client.ConnectionStateChanged += state =>
{
    Console.WriteLine($"Connection state: {state}");
};

client.AckReceived += ack =>
{
    Console.WriteLine($"Ack received for sequence {ack.Sequence}");
};

client.StatusUpdated += status =>
{
    Console.WriteLine(
        $"Backend ready={status.BackendStatus.IsReady}, " +
        $"enumerated={status.BackendStatus.IsControllerEnumerated}, " +
        $"lastAck={status.LastAcknowledgedSequence}, " +
        $"error={status.LastError ?? "<none>"}");
};

client.ErrorReceived += error =>
{
    Console.WriteLine($"Protocol error: {error.Code} - {error.Message}");
};

client.TransportFaulted += exception =>
{
    Console.WriteLine($"Transport fault: {exception.Message}");
};

await client.ConnectAsync("10.0.0.45", 5000);

await client.PressAsync(ControllerButton.ZR);
await client.SetStickAsync(StickId.Left, new StickPosition(0.6f, 0.0f));
await client.SetDPadAsync(DPadDirection.Up);

await client.ApplyStateAsync(new ControllerState(
    pressedButtons: new[] { ControllerButton.B, ControllerButton.R },
    dPad: DPadDirection.Right,
    leftStick: new StickPosition(0.25f, -0.75f),
    rightStick: StickPosition.Neutral));

await client.TapAsync(ControllerButton.A, TimeSpan.FromMilliseconds(100));

await client.ResetToNeutralAsync();
await client.DisconnectAsync();
```

## Main Types

### `SwitchControllerClient`

This is the main public client entry point. It is defined in `src/SwitchCommunicationBridge/SwitchControllerClient.cs`.

Responsibilities:

- connect and disconnect from the Pi host
- track the current local controller state
- send ordered state updates
- send heartbeats
- expose events for connection, acknowledgements, status, protocol errors, and transport faults

### `TcpControllerTransport`

This is the default transport implementation. It connects to the Pi host over TCP and sends newline-delimited JSON protocol messages.

### `ControllerState`

This is the full controller snapshot model. It contains:

- `PressedButtons`
- `DPad`
- `LeftStick`
- `RightStick`

Use `ControllerState` when you want to apply the complete controller state in one operation.

### `ControllerStateChange`

This is the atomic delta model. It contains:

- buttons to press
- buttons to release
- optional D-pad update
- optional left stick update
- optional right stick update
- optional reset-to-neutral flag

Use `ControllerStateChange` when you want to modify part of the current state while preserving everything else.

### `StickPosition`

Represents a stick position using `X` and `Y` float values. Values are clamped to `[-1, 1]`.

Neutral is:

```csharp
StickPosition.Neutral
```

## Public Client API

The current client functionality includes:

- `ConnectAsync(string host, int port, CancellationToken cancellationToken = default)`
- `DisconnectAsync(CancellationToken cancellationToken = default)`
- `ApplyStateAsync(ControllerState state, CancellationToken cancellationToken = default)`
- `ApplyChangeAsync(ControllerStateChange change, CancellationToken cancellationToken = default)`
- `PressAsync(params ControllerButton[] buttons)`
- `ReleaseAsync(params ControllerButton[] buttons)`
- `SetStickAsync(StickId stickId, StickPosition position, CancellationToken cancellationToken = default)`
- `SetDPadAsync(DPadDirection direction, CancellationToken cancellationToken = default)`
- `ResetToNeutralAsync(CancellationToken cancellationToken = default)`
- `TapAsync(ControllerButton button, TimeSpan duration, CancellationToken cancellationToken = default)`
- `TapAsync(IReadOnlyCollection<ControllerButton> buttons, TimeSpan duration, CancellationToken cancellationToken = default)`
- `SendHeartbeatAsync(CancellationToken cancellationToken = default)`

The client also exposes:

- `ConnectionState`
- `CurrentState`
- `LastStatus`

And these events:

- `ConnectionStateChanged`
- `AckReceived`
- `StatusUpdated`
- `ErrorReceived`
- `TransportFaulted`

## Supported Controller Inputs

Buttons:

- `A`
- `B`
- `X`
- `Y`
- `Plus`
- `Minus`
- `Home`
- `Capture`
- `L`
- `R`
- `ZL`
- `ZR`
- `LeftStick`
- `RightStick`

D-pad values:

- `Neutral`
- `Up`
- `UpRight`
- `Right`
- `DownRight`
- `Down`
- `DownLeft`
- `Left`
- `UpLeft`

Stick identifiers:

- `Left`
- `Right`

## Usage Patterns

### Hold A Button Until Explicit Release

```csharp
await client.PressAsync(ControllerButton.A);

// A remains held until you release it or the Pi host neutralizes.

await client.ReleaseAsync(ControllerButton.A);
```

### Move A Stick

```csharp
await client.SetStickAsync(StickId.Left, new StickPosition(1.0f, 0.0f));
await client.SetStickAsync(StickId.Left, StickPosition.Neutral);
```

### Update Multiple Inputs Atomically

Use `ApplyStateAsync` when you want one full snapshot:

```csharp
await client.ApplyStateAsync(new ControllerState(
    pressedButtons: new[] { ControllerButton.ZL, ControllerButton.A },
    dPad: DPadDirection.Up,
    leftStick: new StickPosition(-0.5f, 0.8f),
    rightStick: StickPosition.Neutral));
```

Use `ApplyChangeAsync` when you want to preserve the rest of the current state:

```csharp
await client.ApplyChangeAsync(new ControllerStateChange(
    ButtonsToPress: new[] { ControllerButton.A },
    ButtonsToRelease: new[] { ControllerButton.B },
    DPad: DPadDirection.Left,
    LeftStick: new StickPosition(-1.0f, 0.0f)));
```

### Reset To Neutral

```csharp
await client.ResetToNeutralAsync();
```

This releases all buttons, resets the D-pad to `Neutral`, and resets both sticks to neutral.

### Tap Convenience Helper

```csharp
await client.TapAsync(ControllerButton.A, TimeSpan.FromMilliseconds(80));
await client.TapAsync(new[] { ControllerButton.A, ControllerButton.B }, TimeSpan.FromMilliseconds(100));
```

`TapAsync` is a convenience helper. It should not be treated as the core controller model. The core model is explicit state and state changes.

## Connection Lifecycle

Typical lifecycle:

1. Create `TcpControllerTransport`
2. Create `SwitchControllerClient`
3. Subscribe to events if needed
4. Call `ConnectAsync(host, port)`
5. Send state updates with `PressAsync`, `ApplyStateAsync`, `SetStickAsync`, and related methods
6. Call `ResetToNeutralAsync()` if you want to explicitly leave a neutral state before shutdown
7. Call `DisconnectAsync()`
8. Dispose the client and transport with `await using`

When the transport reaches `Ready`, the client starts an internal heartbeat loop automatically.

## Default Pi Host Settings

The current Pi host defaults are:

- listen host: `0.0.0.0`
- listen port: `5000`
- backend mode: `noop`
- heartbeat timeout: `10` seconds

The checked-in deployment/service configuration currently expects a process backend and a Raspberry Pi host at `10.0.0.45`, but your consuming C# app only needs the reachable host and port.

## Reliability Model

This library is built around these semantics:

- state updates are ordered and sequence-numbered
- the Pi host accepts one active client session at a time
- the Pi host rejects unexpected state update sequences
- held inputs are explicit and remain active until released
- the Pi host neutralizes immediately on disconnect, heartbeat timeout, protocol error, daemon shutdown, or backend failure

If your application logic cares about correctness, prefer explicit `ApplyStateAsync` and `ApplyChangeAsync` calls over timing-heavy helper patterns.

## Error Handling

Subscribe to these events:

- `ErrorReceived` for protocol-level rejections or server-side errors
- `TransportFaulted` for local transport/read/write failures
- `StatusUpdated` for backend and server state visibility

Minimal example:

```csharp
client.ErrorReceived += error =>
{
    Console.WriteLine($"Server rejected a message: {error.Code} - {error.Message}");
};

client.TransportFaulted += exception =>
{
    Console.WriteLine($"Connection failed: {exception}");
};
```

## Manual Testing

The console harness in `src/SwitchCommunicationBridge.ConsoleHarness` is a simple reference client and is useful for checking the expected usage style.

Example:

```bash
dotnet run --project src/SwitchCommunicationBridge.ConsoleHarness/SwitchCommunicationBridge.ConsoleHarness.csproj
```

## Build And Verify

Verified in this repository baseline:

- `dotnet build src/SwitchCommunicationBridge/SwitchCommunicationBridge.csproj`
- `dotnet build src/SwitchCommunicationBridge.PiHost/SwitchCommunicationBridge.PiHost.csproj`
- `dotnet run --project tests/SwitchCommunicationBridge.Tests/SwitchCommunicationBridge.Tests.csproj`

Known baseline issue:

- `dotnet build` and `dotnet run` for `tests/SwitchCommunicationBridge.IntegrationTests` do not currently complete cleanly in this environment
- `dotnet build SwitchCommunicationBridge.slnx` currently fails as part of that broader baseline issue

## Current Limitations

- no NuGet package metadata or publish flow yet
- the client library currently targets `net10.0`
- the backend helper under `pi-backend/` is still an in-progress boundary and not a finalized production gadget implementation

## Next Step

If you want package-based consumption instead of a project reference, the next practical step is to add NuGet pack metadata to `src/SwitchCommunicationBridge/SwitchCommunicationBridge.csproj` and publish to a local or private feed.
