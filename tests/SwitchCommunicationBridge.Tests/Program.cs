using SwitchCommunicationBridge.Protocol;
using SwitchCommunicationBridge.PiHost;
using SwitchCommunicationBridge.Tests;
using System.Diagnostics;

var tests = new (string Name, Func<Task> Run)[]
{
    ("ControllerState applies button and stick changes", () =>
    {
        ControllerStateAppliesChanges();
        return Task.CompletedTask;
    }),
    ("ControllerState neutral reset clears all input", () =>
    {
        ControllerStateNeutralizes();
        return Task.CompletedTask;
    }),
    ("ControllerState repeated press and release preserve expected state", () =>
    {
        ControllerStateRepeatedPressAndRelease();
        return Task.CompletedTask;
    }),
    ("ProtocolJson round-trips a state update", () =>
    {
        ProtocolJsonRoundTrips();
        return Task.CompletedTask;
    }),
    ("BackendProcessAdapter waits for backend command success", BackendProcessAdapterSurfacesFailedApplyStateAsync),
};

foreach (var (name, run) in tests)
{
    await run();
    Console.WriteLine($"[pass] {name}");
}

Console.WriteLine($"Completed {tests.Length} unit tests.");
return 0;

static void ControllerStateAppliesChanges()
{
    var state = ControllerState.Neutral
        .Apply(ControllerStateChange.Press(ControllerButton.A, ControllerButton.B))
        .Apply(new ControllerStateChange(Array.Empty<ControllerButton>(), Array.Empty<ControllerButton>(), LeftStick: new StickPosition(0.5f, -0.25f)));

    AssertEx.True(state.IsPressed(ControllerButton.A), "A should be pressed.");
    AssertEx.True(state.IsPressed(ControllerButton.B), "B should be pressed.");
    AssertEx.Equal(new StickPosition(0.5f, -0.25f), state.LeftStick, "Left stick should match.");
}

static void ControllerStateNeutralizes()
{
    var activeState = new ControllerState(
        new[] { ControllerButton.X, ControllerButton.Y },
        DPadDirection.DownLeft,
        new StickPosition(1f, 1f),
        new StickPosition(-1f, 0.25f));

    var neutral = activeState.Apply(ControllerStateChange.Neutralize());
    AssertEx.Equal(ControllerState.Neutral, neutral, "Neutralize should reset controller state.");
}

static void ControllerStateRepeatedPressAndRelease()
{
    var heldState = ControllerState.Neutral
        .Apply(ControllerStateChange.Press(ControllerButton.A))
        .Apply(ControllerStateChange.Press(ControllerButton.A));

    AssertEx.True(heldState.IsPressed(ControllerButton.A), "A should still be pressed after a repeated press.");
    AssertEx.Equal(1, heldState.PressedButtons.Length, "Repeated press should not duplicate held buttons.");

    var releasedState = heldState.Apply(ControllerStateChange.Release(ControllerButton.B));
    AssertEx.True(releasedState.IsPressed(ControllerButton.A), "Releasing a non-held button should not change other held buttons.");
    AssertEx.Equal(1, releasedState.PressedButtons.Length, "Releasing a non-held button should not remove held buttons.");
}

static void ProtocolJsonRoundTrips()
{
    var message = new StateUpdateMessage(
        42,
        new ControllerState(new[] { ControllerButton.Home }, DPadDirection.Up, new StickPosition(0.25f, 0.5f), StickPosition.Neutral),
        DateTimeOffset.UtcNow);

    var serialized = ProtocolJson.Serialize(message);
    var deserialized = ProtocolJson.Deserialize(serialized);

    AssertEx.True(deserialized is StateUpdateMessage, "Round-tripped message should still be a StateUpdateMessage.");
    var stateUpdate = (StateUpdateMessage)deserialized;
    AssertEx.Equal(42L, stateUpdate.Sequence, "Sequence should round-trip.");
    AssertEx.True(stateUpdate.State.IsPressed(ControllerButton.Home), "Home should remain pressed.");
    AssertEx.Equal(DPadDirection.Up, stateUpdate.State.DPad, "DPad should round-trip.");
}

static async Task BackendProcessAdapterSurfacesFailedApplyStateAsync()
{
    var backendPath = Path.Combine(Path.GetTempPath(), $"switchbridge-fake-backend-{Guid.NewGuid():N}.sh");
    await File.WriteAllTextAsync(backendPath, """
#!/bin/sh
printf '%s\n' '{"eventType":"status","isReady":false,"isControllerEnumerated":false,"lastError":"booting"}'
while IFS= read -r line; do
  case "$line" in
    *'"type":"initialize"'*)
      printf '%s\n' '{"eventType":"commandResult","commandId":1,"success":true}'
      printf '%s\n' '{"eventType":"status","isReady":true,"isControllerEnumerated":true}'
      ;;
    *'"type":"applyState"'*)
      printf '%s\n' '{"eventType":"commandResult","commandId":2,"success":false,"error":"write failed"}'
      printf '%s\n' '{"eventType":"status","isReady":false,"isControllerEnumerated":false,"lastError":"write failed"}'
      ;;
    *'"type":"shutdown"'*)
      printf '%s\n' '{"eventType":"commandResult","commandId":3,"success":true}'
      printf '%s\n' '{"eventType":"status","isReady":false,"isControllerEnumerated":false}'
      exit 0
      ;;
  esac
done
""");

    var chmod = Process.Start(new ProcessStartInfo
    {
        FileName = "chmod",
        ArgumentList = { "+x", backendPath },
        RedirectStandardError = true,
        RedirectStandardOutput = true,
        UseShellExecute = false,
    }) ?? throw new InvalidOperationException("Failed to start chmod.");
    await chmod.WaitForExitAsync();
    AssertEx.Equal(0, chmod.ExitCode, "chmod should succeed.");

    await using var adapter = new BackendProcessAdapter(backendPath, null);
    await adapter.StartAsync(CancellationToken.None);

    await AssertEx.ThrowsAsync<InvalidOperationException>(
        () => adapter.ApplyStateAsync(new ControllerState(new[] { ControllerButton.A }), CancellationToken.None),
        "ApplyStateAsync should fail when the backend reports a failed command result.");

    var status = await adapter.GetStatusAsync(CancellationToken.None);
    AssertEx.Equal("write failed", status.LastError ?? string.Empty, "Failed backend command should update backend status.");

    File.Delete(backendPath);
}
