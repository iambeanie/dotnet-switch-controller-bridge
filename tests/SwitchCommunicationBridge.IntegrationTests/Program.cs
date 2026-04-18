using System.Net;
using System.Net.Sockets;
using System.Text;
using SwitchCommunicationBridge;
using SwitchCommunicationBridge.IntegrationTests;
using SwitchCommunicationBridge.Protocol;

var tests = new (string Name, Func<Task> Run)[]
{
    ("Client transport and ack flow", ClientTransportAndAckFlowAsync),
    ("Client keeps heartbeats and state updates in one ordered sequence", ClientInterleavesHeartbeatAndStateUpdateSequencesAsync),
    ("Client multi-button tap sends one composite press and one composite release", ClientTapSendsCompositePressAndReleaseAsync),
};

foreach (var (name, run) in tests)
{
    await run();
    Console.WriteLine($"[pass] {name}");
}

Console.WriteLine($"Completed {tests.Length} integration tests.");
return 0;

static async Task ClientTransportAndAckFlowAsync()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;

    var acceptTask = Task.Run(async () =>
    {
        using var serverClient = await listener.AcceptTcpClientAsync();
        serverClient.NoDelay = true;
        using var stream = serverClient.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, false, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

        var hello = ProtocolJson.Deserialize(await reader.ReadLineAsync() ?? throw new InvalidOperationException("Missing hello."));
        AssertEx.True(hello is ClientHelloMessage, "First message should be client hello.");

        await writer.WriteLineAsync(ProtocolJson.Serialize(new ServerHelloMessage("fake-server", Guid.NewGuid().ToString("N"), "1.0", DateTimeOffset.UtcNow)));
        await writer.WriteLineAsync(ProtocolJson.Serialize(new StatusUpdateMessage(
            new PiControllerStatus(true, true, 0, new BackendStatus(true, false, "fake"), null),
            DateTimeOffset.UtcNow)));

        var stateUpdate = ProtocolJson.Deserialize(await reader.ReadLineAsync() ?? throw new InvalidOperationException("Missing state update."));
        AssertEx.True(stateUpdate is StateUpdateMessage, "Second message should be a state update.");

        var typedStateUpdate = (StateUpdateMessage)stateUpdate;
        AssertEx.True(typedStateUpdate.State.IsPressed(ControllerButton.A), "The client should send A as pressed.");

        await writer.WriteLineAsync(ProtocolJson.Serialize(new AckMessage(typedStateUpdate.Sequence, DateTimeOffset.UtcNow, "ok")));
    });

    await using var transport = new TcpControllerTransport();
    await using var client = new SwitchControllerClient(transport, "IntegrationTests");

    var ackReceived = new TaskCompletionSource<AckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    client.AckReceived += ack => ackReceived.TrySetResult(ack);

    await client.ConnectAsync("127.0.0.1", port);
    await client.PressAsync(ControllerButton.A);

    var ack = await ackReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
    AssertEx.Equal(1L, ack.Sequence, "First ack should acknowledge sequence 1.");
    AssertEx.True(client.LastStatus is not null && client.LastStatus.BackendStatus.IsReady, "Status update should mark backend ready.");

    await client.DisconnectAsync();
    await acceptTask.WaitAsync(TimeSpan.FromSeconds(5));
    listener.Stop();
}

static async Task ClientInterleavesHeartbeatAndStateUpdateSequencesAsync()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;

    var acceptTask = Task.Run(async () =>
    {
        using var serverClient = await listener.AcceptTcpClientAsync();
        serverClient.NoDelay = true;
        using var stream = serverClient.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, false, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

        var hello = ProtocolJson.Deserialize(await reader.ReadLineAsync() ?? throw new InvalidOperationException("Missing hello."));
        AssertEx.True(hello is ClientHelloMessage, "First message should be client hello.");

        await writer.WriteLineAsync(ProtocolJson.Serialize(new ServerHelloMessage("fake-server", Guid.NewGuid().ToString("N"), "1.0", DateTimeOffset.UtcNow)));
        await writer.WriteLineAsync(ProtocolJson.Serialize(new StatusUpdateMessage(
            new PiControllerStatus(true, true, 0, new BackendStatus(true, false, "fake"), null),
            DateTimeOffset.UtcNow)));

        var heartbeat = ProtocolJson.Deserialize(await reader.ReadLineAsync() ?? throw new InvalidOperationException("Missing heartbeat."));
        AssertEx.True(heartbeat is HeartbeatMessage, "Second message should be a heartbeat.");
        var typedHeartbeat = (HeartbeatMessage)heartbeat;
        AssertEx.Equal(1L, typedHeartbeat.Sequence, "Heartbeat should use the first sequence number.");
        await writer.WriteLineAsync(ProtocolJson.Serialize(new HeartbeatMessage(typedHeartbeat.Sequence, "server", DateTimeOffset.UtcNow)));

        var stateUpdate = ProtocolJson.Deserialize(await reader.ReadLineAsync() ?? throw new InvalidOperationException("Missing state update."));
        AssertEx.True(stateUpdate is StateUpdateMessage, "Third message should be a state update.");
        var typedStateUpdate = (StateUpdateMessage)stateUpdate;
        AssertEx.Equal(2L, typedStateUpdate.Sequence, "State update should continue after the heartbeat sequence.");
        AssertEx.True(typedStateUpdate.State.IsPressed(ControllerButton.A), "The client should send A as pressed.");

        await writer.WriteLineAsync(ProtocolJson.Serialize(new AckMessage(typedStateUpdate.Sequence, DateTimeOffset.UtcNow, "ok")));
    });

    await using var transport = new TcpControllerTransport();
    await using var client = new SwitchControllerClient(transport, "IntegrationTests");

    var ackReceived = new TaskCompletionSource<AckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    client.AckReceived += ack => ackReceived.TrySetResult(ack);

    await client.ConnectAsync("127.0.0.1", port);
    await client.SendHeartbeatAsync();
    await client.PressAsync(ControllerButton.A);

    var ack = await ackReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
    AssertEx.Equal(2L, ack.Sequence, "State update ack should follow the heartbeat sequence.");

    await client.DisconnectAsync();
    await acceptTask.WaitAsync(TimeSpan.FromSeconds(5));
    listener.Stop();
}

static async Task ClientTapSendsCompositePressAndReleaseAsync()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;

    var acceptTask = Task.Run(async () =>
    {
        using var serverClient = await listener.AcceptTcpClientAsync();
        serverClient.NoDelay = true;
        using var stream = serverClient.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, false, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

        var hello = ProtocolJson.Deserialize(await reader.ReadLineAsync() ?? throw new InvalidOperationException("Missing hello."));
        AssertEx.True(hello is ClientHelloMessage, "First message should be client hello.");

        await writer.WriteLineAsync(ProtocolJson.Serialize(new ServerHelloMessage("fake-server", Guid.NewGuid().ToString("N"), "1.0", DateTimeOffset.UtcNow)));
        await writer.WriteLineAsync(ProtocolJson.Serialize(new StatusUpdateMessage(
            new PiControllerStatus(true, true, 0, new BackendStatus(true, false, "fake"), null),
            DateTimeOffset.UtcNow)));

        var pressedStateMessage = ProtocolJson.Deserialize(await reader.ReadLineAsync() ?? throw new InvalidOperationException("Missing pressed state update."));
        AssertEx.True(pressedStateMessage is StateUpdateMessage, "Second message should be the pressed state update.");
        var pressedStateUpdate = (StateUpdateMessage)pressedStateMessage;
        AssertEx.True(pressedStateUpdate.State.IsPressed(ControllerButton.A), "Pressed state should include A.");
        AssertEx.True(pressedStateUpdate.State.IsPressed(ControllerButton.B), "Pressed state should include B.");
        AssertEx.Equal(2, pressedStateUpdate.State.PressedButtons.Length, "Pressed state should include exactly two buttons.");

        await writer.WriteLineAsync(ProtocolJson.Serialize(new AckMessage(pressedStateUpdate.Sequence, DateTimeOffset.UtcNow, "pressed")));

        var releasedStateMessage = ProtocolJson.Deserialize(await reader.ReadLineAsync() ?? throw new InvalidOperationException("Missing released state update."));
        AssertEx.True(releasedStateMessage is StateUpdateMessage, "Third message should be the released state update.");
        var releasedStateUpdate = (StateUpdateMessage)releasedStateMessage;
        AssertEx.Equal(pressedStateUpdate.Sequence + 1, releasedStateUpdate.Sequence, "Release should immediately follow the press update.");
        AssertEx.Equal(0, releasedStateUpdate.State.PressedButtons.Length, "Released state should clear tapped buttons.");

        await writer.WriteLineAsync(ProtocolJson.Serialize(new AckMessage(releasedStateUpdate.Sequence, DateTimeOffset.UtcNow, "released")));
    });

    await using var transport = new TcpControllerTransport();
    await using var client = new SwitchControllerClient(transport, "IntegrationTests");

    var ackReceived = new TaskCompletionSource<AckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    client.AckReceived += ack =>
    {
        if (ack.Note == "released")
        {
            ackReceived.TrySetResult(ack);
        }
    };

    await client.ConnectAsync("127.0.0.1", port);
    await client.TapAsync(new[] { ControllerButton.A, ControllerButton.B }, TimeSpan.FromMilliseconds(20));

    var ack = await ackReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
    AssertEx.Equal(2L, ack.Sequence, "Release ack should acknowledge the second tap update.");
    AssertEx.Equal(ControllerState.Neutral, client.CurrentState, "Tap should restore the prior neutral state.");

    await client.DisconnectAsync();
    await acceptTask.WaitAsync(TimeSpan.FromSeconds(5));
    listener.Stop();
}
