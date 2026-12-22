# Uplink lease and rollback events

OpenInform accepts downstream DHCP lease and rollback events so a U5G
primary-internet handoff can move the controller inform endpoint when the
router's address changes and recover to failover when passthrough cannot be
confirmed. The router integration owns DHCP, routes, lease files, hook
execution, health checks, and its persistent retry queue. OpenInform owns event
validation, inform endpoint reconciliation, modem provisioning, and durable
rollback state.

The hook directory alone is not a portable delivery mechanism. The hook and
controller can run in different services or filesystem namespaces. The router
integration must forward each event with authenticated HTTPS and provide a
persistent retry queue.

## Box enrollment

Each downstream router is an independent box. A U5G binding names its box and
downstream interface, and only that binding receives the box's events. Two
boxes may use the same interface name independently.

| Method and path | Role | Purpose |
|-----------------|------|---------|
| `GET /api/uplink-boxes` | Viewer | Read non-secret box and key metadata |
| `POST /api/uplink-boxes` | SecurityAdmin with fresh step-up | Create a box and its first key |
| `POST /api/uplink-boxes/{boxId}/keys/rotate` | SecurityAdmin with fresh step-up | Create a replacement key and retire the previous active key |
| `POST /api/uplink-boxes/{boxId}/keys/{keyId}/revoke` | SecurityAdmin with fresh step-up | Revoke a specific key |
| `POST /api/uplink-boxes/{boxId}/disable` | SecurityAdmin with fresh step-up | Disable the box and revoke all its keys |

Creation and rotation return `box_id`, `key_id`, `secret`, and the configured
`event_url` exactly once with `Cache-Control: no-store`. The secret is Base64
for 32 random bytes. OpenInform stores only ciphertext protected by the
installation secret. Later metadata responses never return the plaintext or
ciphertext. There is no controller-wide uplink HMAC secret.

`active` and `retiring` keys can authenticate. `revoked` keys and disabled boxes
cannot. Rotation and revocation are separate operations: after observing valid
traffic under the replacement key, revoke the old `key_id`. A disabled box
cannot authenticate new events and requires explicit re-enrollment.

The enrollment `eventUrl` must be an absolute HTTPS URL whose path is exactly
`/api/uplink-events`. Each box uses its own event URL and secret; one box's
credentials are not valid for another box.

## HTTP delivery

Send the exact lease JSON as the body of:

```text
POST /api/uplink-events
Content-Type: application/json
X-OpenInform-Timestamp: <Unix seconds>
X-OpenInform-Delivery-Id: <unique delivery identifier>
X-OpenInform-Key-Id: <enrolled key identifier>
X-OpenInform-Signature: sha256=<64 lowercase hex characters>
```

The body is limited to 16 KiB and contains only these fields:

```json
{
  "box_id": "11111111-1111-1111-1111-111111111111",
  "interface": "eth9",
  "address": "198.51.100.20",
  "prefix_length": 24,
  "gateway": "198.51.100.1",
  "event": "acquired",
  "generation": 42
}
```

`event` is `acquired`, `renewed`, `expired`, or `rollback`. A rollback body adds
one `rollback_reason`: `confirmation_timeout`, `health_check_failed`,
`stage_failed`, or `operator`. Other events omit that field. Address and
gateway must be in the same family. `generation` is a positive integer that
never decreases for the binding. A delivery identifier contains ASCII letters,
digits, `.`, `_`, `:`, or `-` and is at most 128 characters.

The signature is lowercase hexadecimal HMAC-SHA256 with a `sha256=` prefix.
Its input is this exact byte sequence, with no trailing newline after the body:

```text
UTF8("v2\n" + timestamp + "\n" + box_id + "\n" + key_id + "\n" + delivery_id + "\n") || raw_request_body
```

The default accepted clock difference is 300 seconds.
`Uplink__ReplayWindowSeconds` can select 30 through 3600 seconds. Use HTTPS for
every non-loopback deployment. The event endpoint does not accept a browser
session or administrator API key as a substitute for this signature.

## Retry and replay behavior

Persist the body and delivery identifier before the first send. Retries must
reuse both without modification. OpenInform stores a SHA-256 hash of the body
with the delivery identifier, scoped to the authenticated box. An exact retry
returns success with `duplicate=true`; reuse of the identifier with a different
body is a conflict. The same delivery identifier may be used independently by
another box.

| Status | Meaning and sender action |
|--------|---------------------------|
| 200 | Event accepted or is an exact duplicate; remove it from the retry queue |
| 400 | Invalid JSON, field, address, generation, rollback reason, or delivery ID; retain for diagnosis, do not retry unchanged |
| 401 | Missing, invalid, revoked, disabled, or expired authentication; fix enrollment or clock |
| 404 | No device is bound to the box and interface; retry after binding if expected |
| 409 | Stale generation, different content for a generation, or delivery-ID reuse with a different body |
| 413 | Body exceeds the size limit |
| 415 | Content type is not JSON |
| 503 | Protected key storage or inform URL is unavailable; retry with backoff |

Network failures and other 5xx responses are retryable. Use bounded exponential
backoff with jitter and a persistent queue. Do not keep a router hook process
open through a long outage or past its execution deadline. After downtime,
reconcile from persisted current leases and event history rather than inventing
a new generation or changing an event body.

## Controller reconciliation

For `acquired` and `renewed`, OpenInform preserves the configured inform URL's
scheme, port, and path and replaces its host with the leased address. IPv6
hosts are bracketed in the resulting URL.

If a provision acknowledgement is in flight, OpenInform stores the new URL as
pending and leaves the active URL unchanged. A newer event replaces the pending
value. Only after the matching `cfgversion` acknowledgement does OpenInform
apply the pending URL and queue the next provision. Stale generations and
different content for the same generation are rejected.

An `expired` event updates lease state and cancels a pending URL for that lease.
It does not guess a replacement endpoint or automatically change modem mode.

A signed `rollback` event records the event, reason, and generation, then
persists failover intent before provisioning work is attempted. It clears any
pending endpoint, restores the recovery inform URL, and takes precedence over
an in-flight primary-internet provision without minting a second configuration
version during its acknowledgement window. If a prior acknowledgement is
outstanding, rollback waits for it and then queues failover. Later lease events
update lease records only; they do not clear rollback or reactivate passthrough.

Failover acknowledgement leaves rollback latched. `primary_internet` remains
blocked until an operator calls `POST /api/devices/{mac}/uplink/rearm` after
verifying recovery. `POST /api/devices/{mac}/uplink/rollback` performs the same
latched recovery with reason `operator`. `Uplink__RollbackTimeoutSeconds`
selects the acknowledgement deadline, defaulting to 600 seconds. Timeout keeps
rollback latched, records `attention_required`, and emits a critical log.

The controller stores boxes, encrypted keys, delivery IDs, lease state, and
rollback state in its database. Apply both SQLite and MySQL migrations before
enabling this endpoint. The migration preserves any v1 simulated records under
a disabled legacy box; those records require explicit re-enrollment and cannot
authenticate with the removed global secret.
