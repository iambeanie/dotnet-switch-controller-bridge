# SwitchCommunicationBridge Agent Instructions

## Project Intent
- Build a C#/.NET 10 solution that lets a PC connect to a Raspberry Pi over the network and drive Nintendo Switch Pro Controller inputs through the Pi's USB gadget connection to a Nintendo Switch.
- Treat this as a greenfield project. Do not preserve or adapt the existing Python button-input service on the Raspberry Pi.
- Optimize for correctness under sustained play, not quick proof-of-concept behavior.

## Required Solution Shape
- Create a multi-project .NET 10 solution with:
- `src/SwitchCommunicationBridge` for the public PC-side client library.
- `src/SwitchCommunicationBridge.PiHost` for the Raspberry Pi daemon/service.
- `tests/` projects for protocol, state, and integration-focused tests.
- Keep the implementation in C# on both sides unless a later repo decision explicitly changes that.

## Core Design Rules
- The Pi daemon is the source of truth for currently applied controller state.
- The PC side sends ordered controller state updates, not fire-and-forget text commands.
- Support the full Nintendo Switch Pro Controller surface:
- Face buttons: `A`, `B`, `X`, `Y`.
- Center/system buttons: `Plus`, `Minus`, `Home`, `Capture`.
- Shoulder buttons: `L`, `R`, `ZL`, `ZR`.
- Stick buttons: left stick press, right stick press.
- Directional pad: up, down, left, right, including simultaneous directional combinations only if the Switch backend supports them correctly.
- Both analog sticks with independent X/Y values.
- Multi-inputs must be representable atomically, such as holding a stick while tapping one or more buttons.
- Never model the main input path as synthetic timed taps or pulse-only button commands.

## Protocol Direction
- Use a persistent TCP stream for v1 between the PC and the Pi.
- Define a framed binary or structured message protocol with:
- Session establishment / hello.
- Monotonic sequence numbers.
- Positive acknowledgements from the Pi.
- Heartbeats / keepalive.
- Status messages from the Pi to the PC.
- Explicit error reporting.
- Prefer full-state or atomic state-delta messages over per-button textual commands.
- The Pi must reject stale or out-of-order updates and must only apply state in-order.
- The protocol must support reconnect and state resynchronization without leaving stuck inputs behind.

## Reliability Requirements
- Input ordering is critical. Design for deterministic sequencing under bursty input.
- Held inputs must remain held until explicitly released or until the fail-safe reset path triggers.
- On disconnect, heartbeat timeout, protocol error, daemon shutdown, or backend failure, the Pi must immediately emit a neutral controller state:
- Release all buttons.
- Reset D-pad to neutral.
- Reset both sticks to neutral.
- Do not rely on the PC to send cleanup after a broken connection.
- Avoid hidden background timers that synthesize release events for normal button presses.
- If debouncing, smoothing, or batching is introduced, it must preserve ordering and cannot change semantic intent.

## Public API Direction
- Expose strongly typed controller abstractions from the PC library.
- Minimum model types should include:
- `ControllerButton`
- `StickId`
- `StickPosition`
- `ControllerState`
- `ControllerStateChange` or equivalent atomic update object
- `ConnectionStatus` / `ControllerStatus`
- Provide API operations equivalent to:
- Connect / disconnect.
- Apply a full controller state.
- Apply an atomic state change.
- Press and release helpers for buttons.
- Set left/right stick positions.
- Subscribe to status and error updates.
- Default all public types toward explicit state, not implicit timing behavior.

## Raspberry Pi Integration
- The Pi daemon is responsible for:
- Accepting the PC connection.
- Tracking session health.
- Maintaining the authoritative controller state.
- Forwarding that state into the local Switch controller backend.
- Reporting status such as service readiness, backend health, and whether the gadget appears enumerated and accepted by the Switch.
- Investigate `omakoto/raspberry-switch-control` carefully before finalizing the backend adapter:
- Use it to understand gadget setup, expected controller data shape, and device behavior.
- Do not blindly copy its stream protocol design.
- Its line-based, pulse-oriented command flow is not the target design for this project.
- Treat upstream licensing conservatively until reviewed. Use it as a behavior and interoperability reference unless the repo owner later makes a clear licensing decision allowing deeper reuse.

## Backend Adapter Expectations
- Implement a backend adapter layer so the Pi daemon's transport/protocol code is separated from the controller-emulation backend.
- The adapter should translate `ControllerState` into the actual backend writes required by the Raspberry Pi.
- Prefer explicit button-down/button-up semantics and stable analog stick values if the selected backend supports them.
- If the chosen backend only exposes snapshot-style writes, then maintain an accurate state snapshot and emit the correct full snapshot every time state changes.

## Testing Requirements
- Add unit tests for:
- Every button mapping.
- Both stick axes and neutral handling.
- Composite/multi-input updates.
- Sequence-number ordering, duplicate handling, and stale-message rejection.
- Fail-safe neutralization on disconnect and timeout.
- Add integration tests for:
- Pi daemon startup.
- Protocol connect / reconnect.
- Backend adapter behavior from neutral to active and back to neutral.
- Long-held inputs.
- Rapid mixed button and analog changes.
- Add end-to-end validation on the Raspberry Pi once SSH access is functioning:
- Service starts cleanly.
- Gadget backend is initialized.
- Switch enumeration state is observable.
- Inputs are not missed, delayed excessively, or applied out of order.
- No stuck inputs remain after forced disconnects.

## Operational Notes
- Raspberry Pi target: `switchcontroller@10.0.0.45`.
- Current environment note: noninteractive SSH auth helper was not functioning during initial planning, so verify working SSH access before depending on remote inspection, deployment, or integration testing.
- Prefer service-style deployment on the Pi with structured logs and clear health/status output.

## Implementation Priorities
- First establish the domain model and authoritative state machine.
- Then implement the transport with ordering, acknowledgements, and heartbeat handling.
- Then implement the Pi-side backend adapter and fail-safe neutralization.
- Then add integration tests and Pi deployment validation.
- If any design choice conflicts with reliability, choose the more deterministic option even if it is less convenient.
