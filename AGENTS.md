# SwitchCommunicationBridge Agent Instructions

## Project Intent
- Build a reliable PC-to-Raspberry Pi controller bridge for Nintendo Switch Pro Controller input over the network.
- Optimize for correctness under sustained play, deterministic sequencing, and fail-safe neutralization over convenience or proof-of-concept shortcuts.
- Treat the Raspberry Pi daemon as the authoritative owner of currently applied controller state.

## Current Repository State
- The solution is a multi-project `.NET 10` workspace centered around:
- `src/SwitchCommunicationBridge` for the PC-side client library.
- `src/SwitchCommunicationBridge.Protocol` for shared controller and protocol models.
- `src/SwitchCommunicationBridge.PiHost` for the Raspberry Pi daemon/service.
- `src/SwitchCommunicationBridge.ConsoleHarness` for manual client-side testing.
- `tests/SwitchCommunicationBridge.Tests` for lightweight unit coverage.
- `tests/SwitchCommunicationBridge.IntegrationTests` for transport/client integration coverage.
- `deployment/` for service and probe assets.
- `pi-backend/` for the current local Raspberry Pi backend helper.
- The repo is no longer purely greenfield. Preserve the original design intent, but do not ignore implemented structure already present in the repository.
- The current backend helper is written in Go. Treat that as provisional current state, not as a finalized architectural endorsement over C#.

## Core Design Rules
- The Pi daemon is the source of truth for the active controller state.
- The PC side sends ordered controller state updates. Do not regress to fire-and-forget textual button commands.
- Support the full Nintendo Switch Pro Controller surface:
- Face buttons: `A`, `B`, `X`, `Y`.
- Center/system buttons: `Plus`, `Minus`, `Home`, `Capture`.
- Shoulder buttons: `L`, `R`, `ZL`, `ZR`.
- Stick buttons: `LeftStick`, `RightStick`.
- Directional pad: `Neutral`, `Up`, `UpRight`, `Right`, `DownRight`, `Down`, `DownLeft`, `Left`, `UpLeft`.
- Both analog sticks with independent `X/Y` values.
- Multi-inputs must be representable atomically, such as holding a stick while pressing or releasing buttons in the same logical update.
- Never make the main input path depend on synthetic timers, pulse-only commands, or auto-release behavior.

## Shared Domain Model
- The shared protocol/domain project currently defines:
- `ControllerButton`
- `DPadDirection`
- `StickId`
- `StickPosition`
- `ControllerState`
- `ControllerStateChange`
- `BackendStatus`
- `PiControllerStatus`
- `ConnectionState`
- `ControllerState` is the central snapshot model. Preserve explicit state semantics.
- `ControllerStateChange` is an atomic update helper around button press/release plus optional D-pad and stick changes.
- `StickPosition` values are clamped to `[-1, 1]`.

## Current Protocol Reality
- Transport is currently a persistent TCP connection using newline-delimited JSON messages serialized by `ProtocolJson`.
- The current envelope/message set is:
- `ClientHello`
- `ServerHello`
- `StateUpdate`
- `Ack`
- `Heartbeat`
- `Error`
- `StatusUpdate`
- `StateUpdateMessage` currently carries a full `ControllerState` snapshot plus a monotonic sequence number.
- The client increments sequence numbers locally before each state update or heartbeat.
- The Pi host currently accepts one active client at a time and rejects concurrent sessions.
- The Pi host currently rejects any unexpected `StateUpdate` sequence instead of buffering or reordering.
- The current protocol is structured and ordered, but it is not yet a framed binary protocol.

## Reliability Requirements
- Input ordering is critical. Prefer deterministic behavior over throughput tricks.
- Held inputs must remain active until explicitly released or until a fail-safe neutralization path triggers.
- On disconnect, heartbeat timeout, protocol error, daemon shutdown, or backend failure, the Pi must emit a neutral controller state immediately.
- Neutralization means:
- release all buttons
- reset D-pad to neutral
- reset both sticks to neutral
- Do not rely on the PC to clean up after a broken session.
- Avoid hidden background timers that synthesize normal button releases.
- If batching, smoothing, debouncing, or coalescing is introduced later, it must preserve ordering and semantic intent.

## PC Client Expectations
- `SwitchControllerClient` is the current public client entry point.
- Current operations include:
- connect / disconnect
- apply full controller state
- apply atomic state change
- press / release helpers
- set stick position
- set D-pad direction
- reset to neutral
- send heartbeat
- subscribe to `Ack`, status, error, and transport fault events
- `TapAsync` exists today as a helper and the console harness exposes `tap`, but this should remain a convenience layer only. Do not let timing-based helpers define the core protocol or controller model.

## Pi Host / Backend Boundary
- The Pi host owns:
- TCP session handling
- hello / ack / heartbeat / status / error responses
- sequence validation
- active-session enforcement
- authoritative neutralization on disconnect or timeout
- The backend adapter boundary exists to keep controller emulation separate from transport/session logic.
- `BackendProcessAdapter` currently launches a local helper process and communicates with it over stdin/stdout using JSON lines.
- The current backend command contract is:
- `initialize`
- `applyState`
- `resetToNeutral`
- `shutdown`
- The backend helper must remain local-only. Do not move network sequencing, hold logic, reconnect handling, or session health into the helper process.

## Raspberry Pi Integration Notes
- Current deployment targets the Raspberry Pi user/host `switchcontroller@10.0.0.45`.
- The checked-in systemd unit expects deployment under `/home/switchcontroller/apps/switchcommunicationbridge/`.
- The service currently depends on `switch-gadget.service`.
- The checked-in Pi host service starts:
- `/home/switchcontroller/.dotnet/dotnet /home/switchcontroller/apps/switchcommunicationbridge/pihost/SwitchCommunicationBridge.PiHost.dll`
- The service currently uses:
- `--listen-host 0.0.0.0`
- `--listen-port 5000`
- `--backend-mode process`
- `--backend-process-path /home/switchcontroller/apps/switchcommunicationbridge/pi-backend/pi-backend`
- `PiHostOptions` defaults are currently:
- host `0.0.0.0`
- port `5000`
- backend mode `noop`
- heartbeat timeout `10` seconds
- `deployment/probe_switchbridge.py` is a lightweight manual probe for the current JSON-line hello path.

## Backend Status
- `pi-backend/` is currently a dry-run/process-boundary helper.
- Its current stated role is to keep a stable local command contract while the real gadget implementation is developed.
- The next backend step is to replace the dry-run apply path with real gadget initialization and controller writes while keeping session/ordering logic in the Pi host.
- Investigate `omakoto/raspberry-switch-control` for gadget behavior and controller data shape, but do not adopt its pulse-oriented network protocol design.
- Treat upstream reuse conservatively until licensing and reuse decisions are explicit.

## Testing And Verification Status
- Current lightweight unit tests live in `tests/SwitchCommunicationBridge.Tests`.
- Current integration coverage lives in `tests/SwitchCommunicationBridge.IntegrationTests`.
- Verified in this environment:
- `dotnet run --project tests/SwitchCommunicationBridge.Tests/SwitchCommunicationBridge.Tests.csproj` passes.
- `dotnet build src/SwitchCommunicationBridge/SwitchCommunicationBridge.csproj` succeeds.
- `dotnet build src/SwitchCommunicationBridge.PiHost/SwitchCommunicationBridge.PiHost.csproj` succeeds.
- Current known issue:
- `dotnet build` / `dotnet run` for `tests/SwitchCommunicationBridge.IntegrationTests` does not complete cleanly in this environment even though restore succeeds.
- `dotnet build SwitchCommunicationBridge.slnx` currently fails as part of that broader baseline issue.
- Do not assume the repository is fully green before making changes. Verify the specific projects relevant to your work.
- Required future coverage still includes:
- every button mapping
- stick axis and neutral handling
- composite multi-input updates
- stale, duplicate, and out-of-order sequence handling
- fail-safe neutralization on disconnect and timeout
- Pi daemon startup and reconnect behavior
- backend transition from neutral to active and back to neutral
- long-held inputs
- rapid mixed button and analog changes

## Working Agreements For Agents
- Preserve the Pi host as the authoritative state machine.
- Keep transport/session code separated from backend controller-emulation code.
- Prefer explicit state snapshots or atomic state changes over ad hoc input verbs.
- If a design choice conflicts with reliability, choose the more deterministic option.
- Do not assume unfinished helpers or deployment scripts are production-complete.
- When updating protocol or state behavior, update both shared models and verification coverage together.
- When touching deployment assumptions, keep the checked-in service/probe assets aligned with the implementation.
- Call out known baseline failures explicitly in your final response instead of silently assuming they predated your changes.

## Operational Notes
- This workspace currently builds with `.NET SDK 10.0.106` in the local development environment.
- Noninteractive SSH access had previously been a concern during planning; verify actual connectivity before depending on remote inspection, deployment, or Pi-side validation.
- Prefer service-style deployment, structured status reporting, and operationally obvious fail-safe behavior.
