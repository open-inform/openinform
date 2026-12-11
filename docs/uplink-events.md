# Uplink lease events

OpenInform accepts downstream DHCP lease events so a U5G primary-internet
handoff can move the controller inform endpoint when the router's address
changes. The router integration owns DHCP, routes, lease files, and hook
execution. OpenInform owns event validation, inform endpoint reconciliation,
and modem provisioning.

The hook directory alone is not a portable delivery mechanism. The hook and
controller can run in different services or filesystem namespaces. The router
integration must forward each event with authenticated HTTP and provide a
persistent retry queue.

## HTTP delivery

Send the exact lease JSON as the body of:

```text
POST /api/uplink-events
Content-Type: application/json
X-OpenInform-Timestamp: <Unix seconds>
X-OpenInform-Delivery-Id: <unique delivery identifier>
X-OpenInform-Signature: sha256=<64 lowercase hex characters>
```

The body is limited to 16 KiB and contains only:

```json
{
  "interface": "eth9",
  "address": "198.51.100.20",
  "prefix_length": 24,
  "gateway": "198.51.100.1",
  "event": "acquired",
  "generation": 42
}
```

`event` is `acquired`, `renewed`, or `expired`. Address and gateway must be in
the same family. `generation` is a positive integer that never decreases for
the binding. A delivery identifier contains ASCII letters, digits, `.`, `_`,
`:`, or `-` and is at most 128 characters.

Configure a dedicated secret with the `Uplink__HmacSecret` environment
variable. Its value must be Base64 for at least 32 random bytes. One way to
create such a value is `openssl rand -base64 32`. Do not use an administrator
password, API token, device authkey, or mobile credential.

The signature is lowercase hexadecimal HMAC-SHA256 with a `sha256=` prefix.
Its input is this exact byte sequence, with no trailing newline after the body:

```text
UTF8(decimal_timestamp + "\n" + delivery_id + "\n") || raw_request_body
```

The default accepted clock difference is 300 seconds. `Uplink__ReplayWindowSeconds`
can select 30 through 3600 seconds. Use HTTPS for every non-loopback deployment.
The event endpoint does not accept a browser session or administrator API key
as a substitute for this signature.

## Retry and replay behavior

Persist the body and delivery identifier before the first send. Retries must
reuse both without modification. OpenInform stores a SHA-256 hash of the body
with the delivery identifier. An exact retry returns success with
`duplicate=true`; reuse of the identifier with a different body is a conflict.

| Status | Meaning and sender action |
|--------|---------------------------|
| 200 | Event accepted or is an exact duplicate; remove it from the retry queue |
| 400 | Invalid JSON, field, address, generation, or delivery ID; retain for diagnosis, do not retry unchanged |
| 401 | Missing, invalid, or expired authentication; fix configuration or clock |
| 404 | No device is bound to the interface; retry after binding if expected |
| 409 | Stale generation, conflicting lease for a generation, or delivery-ID reuse with a different body |
| 413 | Body exceeds the size limit |
| 415 | Content type is not JSON |
| 503 | Controller authentication or inform URL is not configured; retry with backoff |

Network failures and other 5xx responses are retryable. Use bounded exponential
backoff with jitter and a persistent queue. Do not keep a router hook process
open through a long outage or past its execution deadline. After downtime,
reconcile from persisted current leases and event history rather than inventing
a new generation or changing an event body.

## Controller reconciliation

A device uplink binding associates one interface with one U5G device. For
`acquired` and `renewed`, OpenInform preserves the configured inform URL's
scheme, port, and path and replaces its host with the leased address. IPv6
hosts are bracketed in the resulting URL.

If a provision acknowledgement is in flight, OpenInform stores the new URL as
pending and leaves the active URL unchanged. A newer event replaces the pending
value. Only after the matching `cfgversion` acknowledgement does OpenInform
apply the pending URL and queue the next provision. Stale generations and
conflicting reuse of a generation are rejected.

An `expired` event updates lease state and cancels a pending URL for that lease.
It does not guess a replacement endpoint or automatically change modem mode.
Recovery to failover is an explicit operator rollback that restores the saved
recovery inform URL.

The controller stores delivery IDs and lease state in its database. Apply both
SQLite and MySQL migrations before enabling this endpoint. Test authentication,
duplicate handling, address-family behavior, and recovery in a disposable
environment before connecting a production hook.
