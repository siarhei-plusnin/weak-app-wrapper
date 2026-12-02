# Notification service

Thin relay that consumes processed reading events from Kafka and broadcasts them to connected WebSocket clients.

## Endpoints

- `GET /health` returns `{"status":"ok"}` while the service is running. It is a liveness endpoint; Kafka connectivity is handled by the consumer's retry loop.
- `GET /ws` upgrades to a WebSocket connection. Through the local Caddy proxy, connect to `wss://localhost/ws` (Caddy uses an internal development certificate).

The WebSocket is server-push only. Each text frame is one public processed-reading event. Schema-version-1 events include the stable `readingId`, type, location `name`/`locationName`, `capturedAt`, optional `processedAt`, and nested `payload`. Archived `rawRecord` data and unknown fields are not forwarded. Schema-version-0 events are invalidations (`{"schemaVersion":0}`); clients should refetch the current state through GraphQL.

Kafka consumption is at-least-once, but WebSocket delivery is best-effort: messages are queued to bounded per-client buffers and slow clients are disconnected. The service does not deduplicate; clients should deduplicate by `readingId`, reconnect with backoff, and refetch through GraphQL after connecting or reconnecting to recover missed events.

A new consumer group replays retained history from the beginning by default. Set `KAFKA_START_OFFSET=latest` for live-only delivery. Existing consumer groups always resume from their committed offsets.

Malformed events are logged with their Kafka coordinates and committed so one poison message cannot block the partition. Unsupported schema versions are broadcast as `{"schemaVersion":0}` invalidations and committed, so a newer producer does not stop realtime delivery; clients resynchronize through GraphQL.

## Configuration

| Environment variable | Default | Purpose |
| --- | --- | --- |
| `HTTP_ADDR` | `:8080` | HTTP listen address |
| `KAFKA_BOOTSTRAP_SERVERS` | `localhost:9092` | Comma-separated Kafka brokers |
| `KAFKA_TOPIC` | `readings.processed` | Processed event topic |
| `KAFKA_GROUP_ID` | `notification-service` | Kafka consumer group |
| `KAFKA_START_OFFSET` | `earliest` | Initial offset for a new group: `earliest` or `latest` |

The Docker healthcheck runs the same binary with the `healthcheck` argument. It uses `HEALTHCHECK_URL` (default `http://127.0.0.1:8080/health`); set it if `HTTP_ADDR` is changed.

The WebSocket endpoint uses the WebSocket library's same-origin check. Authentication is not configured in this MVP; production deployments should enforce authentication at the reverse proxy or add an explicit authentication mechanism before exposing the endpoint publicly.

The in-memory client hub is single-instance. Scaling this service behind one Kafka consumer group would split event consumption between replicas, leaving clients on other replicas without those events. Add shared fanout or partition-aware routing before running multiple replicas.
