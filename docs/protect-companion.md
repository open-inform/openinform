# UniFi Protect companion and inventory

Status: Protect `7.4.119` read-only integration implemented with synthetic
contract tests and validated against a live Protect `7.4.119` local integration
API (metadata, bridges, and sensors GETs). This is read-only inventory only;
it is not Protect management, SuperLink emulation, or USL-Gateway adoption.

## Ownership and safety boundary

The official UniFi OS Console running Protect remains the system of record for
gateway adoption, sensor pairing, alarms, configuration, firmware, and
recovery. OpenInform does not answer SuperLink discovery, issue Network
migration commands, or send configuration to a gateway.

The adapter in `src/OpenInform.Unifi/Protect/` contains:

- `IProtectInventorySource`, a read-only snapshot operation.
- Gateway and sensor inventory records with an explicit simulation marker.
- `ProtectIntegrationInventorySource`, which uses the documented Protect
  7.4.119 local integration base URL and only `GET /v1/meta/info`,
  `GET /v1/bridges`, and `GET /v1/sensors`.
- `ProtectCertificatePinning`, which applies an optional exact SHA-256
  leaf-certificate fingerprint.
- `ProtectCompanionOptions`, with polling and timeout bounds, an API-key
  setting, an exact supported-version requirement, and validation of the
  HTTPS integration URL.
- `SimulatedProtectInventorySource`, used only by tests.

The server polls sequentially without overlapping refreshes. A failed refresh
preserves the last successful snapshot and marks it stale.
`GET /api/protect-companion/inventory` requires Viewer authorization and
returns the cached snapshot and refresh status. Disabled or never-successful
inventory returns HTTP 503.

There is no adoption, configuration push, alarm control, sensor pairing,
firmware operation, or Protect emulation. Bridge model labels returned by the
Protect API are displayed as reported (for example, `bridge`); the integration
does not infer a specific USL-Gateway model from a bridge entry.

## Simulated fixture contract

`tests/OpenInform.Unifi.Tests/Fixtures/simulated-protect-inventory.json` uses
`openinform.simulated-protect-inventory.v1`. Every fixture contains this
statement verbatim:

```text
SIMULATED ONLY - not a UniFi Protect API schema or compatibility claim.
```

Passing simulation tests demonstrates configuration validation and mapping of
the simulated contract only, not Protect hardware compatibility.

## Adapter and TLS contract

The adapter is pinned to Protect application version `7.4.119`. It reads
metadata first and stops before bridge and sensor requests if
`applicationVersion` differs. It sends the API key in the `X-API-Key` header and
requests only paths below `/proxy/protect/integration`. Response bodies and
credentials are never included in HTTP error messages.

Credential types follow Protect's documented connection types:

- **Local**: create a key in the local site under **Integrations -> Create New
  API Key**. Use this for a local `/proxy/protect/integration` URL.
- **Remote**: a Site Manager key for remote connection; not accepted by the
  local integration API.

Official source:
[Protect 7.4.119 integration documentation](https://developer.ui.com/protect/v7.4.119/gettingstarted);
select **Local**.

Without `PinnedCertificateSha256`, the HTTP client uses standard platform CA
and hostname verification. When `PinnedCertificateSha256` is set (64 hex
characters, with optional colons), the HTTP client accepts only a certificate
within its validity period whose SHA-256 hash matches that exact pin, replacing
CA and hostname checks for self-signed consoles. Wrong, missing, expired, and
not-yet-valid certificates are rejected. Update the pin and restart the service
after an intentional certificate rotation.

## Configuration

The disabled default section in `appsettings.json` is:

```json
"ProtectCompanion": {
  "Enabled": false,
  "ConsoleBaseUrl": "",
  "PinnedCertificateSha256": "",
  "ExpectedProtectVersion": "7.4.119",
  "PollIntervalSeconds": 60,
  "RequestTimeoutSeconds": 15
}
```

Environment variables use the `ProtectCompanion__` prefix. Poll intervals are
limited to 15-3600 seconds and request timeouts to 1-300 seconds.
`ConsoleBaseUrl` must be absolute HTTPS with path `/proxy/protect/integration`,
without user info, query, or fragment. Supply the key through a protected
service environment or secret store:

```sh
export ProtectCompanion__Enabled=true
export ProtectCompanion__ConsoleBaseUrl="https://<console-host-or-ip>/proxy/protect/integration"
export ProtectCompanion__PinnedCertificateSha256="<optional-exact-sha256>"
export ProtectCompanion__ApiKey="<local-integration-key>"
```

Keep `ProtectCompanion__ApiKey` out of `appsettings.json`, package archives,
shell command lines, logs, and version control.

## Session cookies on plain HTTP

Session cookies are marked `Secure` by default (`CookieSecurePolicy.Always`).
On an explicit plain-HTTP test deployment, a browser discards those cookies and
password login will not persist. For isolated HTTP-only test setups, set
`Admin__AllowInsecureCookies=true` (or `Admin:AllowInsecureCookies: true`).
Leave it `false` in production and use HTTPS for non-loopback administration.
