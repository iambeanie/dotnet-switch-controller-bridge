using System.Text.Json.Serialization;

namespace SwitchCommunicationBridge.Protocol;

public enum ControllerButton
{
    A,
    B,
    X,
    Y,
    Plus,
    Minus,
    Home,
    Capture,
    L,
    R,
    ZL,
    ZR,
    LeftStick,
    RightStick,
}

public enum DPadDirection
{
    Neutral,
    Up,
    UpRight,
    Right,
    DownRight,
    Down,
    DownLeft,
    Left,
    UpLeft,
}

public enum StickId
{
    Left,
    Right,
}

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Ready,
    Faulted,
}

public readonly record struct StickPosition(float X, float Y)
{
    public static readonly StickPosition Neutral = new(0f, 0f);

    public StickPosition Clamp()
    {
        return new StickPosition(
            Math.Clamp(X, -1f, 1f),
            Math.Clamp(Y, -1f, 1f));
    }

    public override string ToString()
    {
        return $"({X:0.###}, {Y:0.###})";
    }
}

public sealed record ControllerState
{
    private static readonly ControllerButton[] EmptyButtons = Array.Empty<ControllerButton>();

    public static ControllerState Neutral { get; } = new();

    [JsonConstructor]
    public ControllerState(
        ControllerButton[]? pressedButtons = null,
        DPadDirection dPad = DPadDirection.Neutral,
        StickPosition leftStick = default,
        StickPosition rightStick = default)
    {
        PressedButtons = NormalizeButtons(pressedButtons);
        DPad = dPad;
        LeftStick = leftStick == default ? StickPosition.Neutral : leftStick.Clamp();
        RightStick = rightStick == default ? StickPosition.Neutral : rightStick.Clamp();
    }

    public ControllerButton[] PressedButtons { get; }

    public DPadDirection DPad { get; }

    public StickPosition LeftStick { get; }

    public StickPosition RightStick { get; }

    public bool IsPressed(ControllerButton button)
    {
        return PressedButtons.Contains(button);
    }

    public ControllerState WithButton(ControllerButton button, bool isPressed)
    {
        var updatedButtons = PressedButtons.ToHashSet();
        if (isPressed)
        {
            updatedButtons.Add(button);
        }
        else
        {
            updatedButtons.Remove(button);
        }

        return new ControllerState(updatedButtons.ToArray(), DPad, LeftStick, RightStick);
    }

    public ControllerState WithButtons(IEnumerable<ControllerButton> buttons, bool isPressed)
    {
        var updatedState = this;
        foreach (var button in buttons)
        {
            updatedState = updatedState.WithButton(button, isPressed);
        }

        return updatedState;
    }

    public ControllerState WithDPad(DPadDirection dPad)
    {
        return new ControllerState(PressedButtons.ToArray(), dPad, LeftStick, RightStick);
    }

    public ControllerState WithStick(StickId stickId, StickPosition position)
    {
        var clamped = position.Clamp();
        return stickId switch
        {
            StickId.Left => new ControllerState(PressedButtons.ToArray(), DPad, clamped, RightStick),
            StickId.Right => new ControllerState(PressedButtons.ToArray(), DPad, LeftStick, clamped),
            _ => throw new ArgumentOutOfRangeException(nameof(stickId), stickId, "Unknown stick."),
        };
    }

    public ControllerState Apply(ControllerStateChange change)
    {
        if (change.ResetToNeutral)
        {
            return Neutral;
        }

        var nextState = this
            .WithButtons(change.ButtonsToPress, true)
            .WithButtons(change.ButtonsToRelease, false);

        if (change.DPad is not null)
        {
            nextState = nextState.WithDPad(change.DPad.Value);
        }

        if (change.LeftStick is not null)
        {
            nextState = nextState.WithStick(StickId.Left, change.LeftStick.Value);
        }

        if (change.RightStick is not null)
        {
            nextState = nextState.WithStick(StickId.Right, change.RightStick.Value);
        }

        return nextState;
    }

    public override string ToString()
    {
        var buttons = PressedButtons.Length == 0
            ? "<none>"
            : string.Join(", ", PressedButtons);

        return $"Buttons=[{buttons}] DPad={DPad} Left={LeftStick} Right={RightStick}";
    }

    private static ControllerButton[] NormalizeButtons(IEnumerable<ControllerButton>? pressedButtons)
    {
        if (pressedButtons is null)
        {
            return EmptyButtons;
        }

        return pressedButtons
            .Distinct()
            .OrderBy(button => button)
            .ToArray();
    }
}

public sealed record ControllerStateChange(
    IReadOnlyList<ControllerButton> ButtonsToPress,
    IReadOnlyList<ControllerButton> ButtonsToRelease,
    DPadDirection? DPad = null,
    StickPosition? LeftStick = null,
    StickPosition? RightStick = null,
    bool ResetToNeutral = false)
{
    public static ControllerStateChange Neutralize()
    {
        return new ControllerStateChange(Array.Empty<ControllerButton>(), Array.Empty<ControllerButton>(), ResetToNeutral: true);
    }

    public static ControllerStateChange Press(params ControllerButton[] buttons)
    {
        return new ControllerStateChange(buttons, Array.Empty<ControllerButton>());
    }

    public static ControllerStateChange Release(params ControllerButton[] buttons)
    {
        return new ControllerStateChange(Array.Empty<ControllerButton>(), buttons);
    }
}

public sealed record BackendStatus(
    bool IsReady,
    bool IsControllerEnumerated,
    string Mode,
    string? LastError = null);

public sealed record PiControllerStatus(
    bool IsServerListening,
    bool HasActiveClient,
    long LastAcknowledgedSequence,
    BackendStatus BackendStatus,
    string? LastError = null);
