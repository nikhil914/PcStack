# DeskPanel protocol 1.0.0

Strict JSON contracts shared by the agent, editor, and Android client.

## Schemas

| File | Purpose |
|---|---|
| `schemas/common.schema.json` | Shared identifiers, hashes, and grid constants |
| `schemas/layout.schema.json` | Multi-page 12×6 layouts and widget instances |
| `schemas/subscription.schema.json` | Visible-page metric subscriptions |
| `schemas/telemetry.schema.json` | Metric frames, process lists, batteries, media |
| `schemas/action.schema.json` | ID-only control actions |
| `schemas/pairing.schema.json` | QR payload and pairing handshake |
| `schemas/websocket.schema.json` | Client and server WebSocket envelopes |
| `schemas/webhook.schema.json` | Authenticated webhook ingestion |
| `schemas/hook.schema.json` | Fail-open AI agent approval prompts |
| `schemas/ota.schema.json` | APK update advertisement |
| `openapi/agent.openapi.json` | HTTPS API on loopback `:8765` and LAN `:8766` |

Unknown properties are rejected (`additionalProperties: false`). Protocol version is the integer `1`.

## Ports

- `127.0.0.1:8765` — local settings, pairing QR, layout editor
- `0.0.0.0:8766` — LAN TLS 1.3 for phones

## WebSocket

Phones connect to `wss://<host>:8766/api/v1/ws` after pinning the agent certificate SHA-256. The first client message is `hello`. Heartbeats must arrive at least every 5 seconds for AI hooks to route to that phone.
