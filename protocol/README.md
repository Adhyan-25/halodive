# Halodive protocol

[The v1 schema](halodive-protocol.v1.json) describes the Windows companion's
WebSocket connection to the local planner. The default CLI endpoint is
`ws://127.0.0.1:8765/v1/session`. The desktop selects an ephemeral port for each
native task. Keep the listener on loopback.

Each text frame carries a JSON envelope with `type`, `id`, `session`, `ts` and
`data`. See `$defs/Envelope` for event types and payload definitions. Binary frames
carry media with the 13-byte header defined by `x-media`.

Windows sends `windows` as the platform at session creation. The shared schema
also documents other clients. Halodive's planner accepts Windows sessions only.
Dry run is the default. Guide mode shows suggestions and refuses input.

## Checking changes

Update the schema examples together with the Rust and Python implementations.
The Windows workspace includes [core protocol tests](../clients/core/tests/spec.rs),
[Rust payload tests](../clients/protocol/tests/spec.rs) and
[Python protocol tests](../tests/test_protocol_spec.py). Preserve existing
event names and required fields when extending v1.
