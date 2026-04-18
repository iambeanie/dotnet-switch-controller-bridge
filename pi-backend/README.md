# Pi Backend Helper

This Go helper is the local backend boundary for the Raspberry Pi host. The C# Pi host launches it locally, pushes full controller snapshots over stdin, and receives command-result and readiness/error events over stdout.

The stdin command contract remains:

- `initialize`
- `applyState`
- `resetToNeutral`
- `shutdown`

Stdout now carries:

- `commandResult` for explicit success/failure of each command
- `status` for current backend readiness, enumeration, and last error

The helper must remain local-only and must not take over any network sequencing, hold-timer, or session logic from the C# Pi host.
