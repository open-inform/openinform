# 08 - Device-Facing HTTP Endpoints

Device-facing endpoints are served on the inform port (TCP 8080). They are
**unauthenticated at the HTTP layer**: the authenticity of `/inform` comes
from the authkey inside the envelope, not from HTTP.

## Endpoints this project serves

| Path | Method | Purpose |
|------|--------|---------|
| `/inform` | POST | the management channel; see [03-inform-envelope.md](03-inform-envelope.md) |
| `/status` | GET | controller health JSON |
| `/ident` | GET | controller identity for adoption tools |
| `/dl/firmware-cached/<rawModel>/<version>/<file>` | GET | firmware images for upgrades; see [../firmware-upgrades.md](../firmware-upgrades.md) |

## /status

JSON health document, usable by load balancers and monitoring. Includes
the server version.

## /ident

Returns the controller UUID as JSONP:

```
callback({"controller_uuid":"<uuid>"});
```

The `callback` query parameter overrides the function name.

## /dl/firmware-cached/...

Devices fetch firmware from the same HTTP server they inform to. The URL
in an `upgrade` response must use an address the device can reach - on a
management network without a gateway, the controller's address on that
network.

## Security note

Everything on this port is reachable by anything on the device network.
Keep it there: expose the admin API and web UI only on networks you trust.
All `/api` routes require the configured admin bearer key; the device-facing
endpoints above and `GET /healthz/db` intentionally remain outside that
authentication boundary. Restrict their network exposure accordingly.
