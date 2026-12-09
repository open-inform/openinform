# SSH management security architecture

## Status and scope

This document defines the public security and deployment contract for direct,
brokered SSH management. The persistence model and pinned SSH transport exist;
identity, credential protection, hardening orchestration, the broker, and the
web terminal are integrated separately. The endpoints marked **expected** in
this document are the integration contract, not a claim that an older release
already exposes them.

**No live-device password disabling or network hardening is claimed.** On
2026-12-09, U5GMAXO firmware 8.0.4.19980 passed the runbook's key-only stage
with an independent recovery key. Authorized-key rollback and daemon-reload
persistence also passed. Firewall restriction, flash/reboot persistence,
password disabling, and reboot recovery remain unvalidated. A library unit
test or inform/adoption test does not establish hardware support.

The first design uses controller-initiated SSH to a device-owned management
address. The browser never connects directly to the device. Device SSH must be
restricted to the controller's address and management interface after staged
verification. There is no general-purpose TCP or SSH forwarding service.

## Security boundaries

```text
Browser
  | HTTPS and secure WebSocket
  v
OpenInform web application
  | named identity, SecurityAdmin role, recent TOTP step-up
  | short-lived, single-use terminal grant
  v
Unix-domain socket, accessible only to the web application and broker
  v
Isolated SSH broker
  | per-device private key and pinned host key
  v
Device SSH on a controller-restricted management interface
```

The browser receives neither device private keys nor imported device
passwords. A terminal request selects an OpenInform device ID and a grant, not
an arbitrary host, port, username, or forwarding destination. The broker must
resolve the endpoint from server-side device and credential records.

The broker is a separate local process. Its Unix-domain socket must not be
served by Kestrel, a reverse proxy, a container published port, or a network
filesystem. The socket directory must be owned by the service account, have
mode `0700`, and be inaccessible to other users. Use peer-credentials or an
equivalent local authorization check as well as filesystem permissions.

Disabling SSH management must remove the web terminal and broker listeners,
not merely hide their links. The rest of the controller must continue to
start with SSH management disabled.

## Identity, roles, and the legacy key

`ControllerUser` is the named web identity. It has a unique username, a
password hash, a role, a protected TOTP secret, TOTP enablement and replay
state, and creation, last-login, and disable timestamps.

| Role | Intended capability |
| --- | --- |
| `Viewer` | Read permitted controller and device state. No SSH grants. |
| `Operator` | Perform ordinary device operations, but no root terminal or SSH hardening. |
| `SecurityAdmin` | Request SSH hardening and open a terminal after recent TOTP step-up. |

A named identity must be enabled and still have the required role when a grant
is issued and when the terminal WebSocket is accepted. Disabling a user or
removing its role must prevent new grants and revoke outstanding grants and
sessions.

The legacy `Admin:ApiKey` authenticates existing administrative API calls. It
is not a named user, does not prove possession of a TOTP secret, and must not
satisfy step-up authentication. It must not issue terminal grants, open a
terminal, or approve hardening. This restriction applies even if a caller
supplies a TOTP code alongside the legacy key. Existing device inform, status,
identity, and firmware-download boundaries are separate from the admin API.

Password and TOTP verification must use rate limits and generic failures that
do not reveal whether a username exists. A TOTP time step can be accepted only
once per user; store the last accepted step and reject replay. The expected
step-up operation is `POST /api/auth/step-up` with JSON `{ "code": "123456" }`.
It requires a named cookie-authenticated `SecurityAdmin` with TOTP enabled,
then reissues the nonpersistent session with a five-minute step-up claim.
Invalid, expired, or replayed codes return 401, throttling returns 429, missing
enrollment returns 409, and a caller with only the legacy key receives 403
without code evaluation. Step-up is recent server-side state, not a TOTP code
placed in a WebSocket URL.

Use explicit DTOs for every public response. Do not serialize persistence
entities directly. Password hashes, protected secrets, plaintext private keys,
TOTP seeds, session cookies, grant secrets, and recovery private keys must
never appear in API responses, logs, or audit records.

## Credential and host-key lifecycle

### Protected storage

`DeviceSshCredential` is unique per device and stores the SSH username, the
protected private key, the public key, the host-key algorithm and SHA-256
fingerprint, and lifecycle timestamps. It does not store a reusable imported
password.

Private keys and TOTP secrets are protected with AES-GCM using a dedicated
controller key-encryption key. Each encryption uses a fresh, unique nonce and
an authentication tag; associated data binds the ciphertext to its purpose and
record identity so it cannot be copied into another record and silently
decrypted. Store only the nonce, ciphertext, tag, and a key-version identifier.
No encryption key is stored in the same database as its ciphertext.

The key-encryption key belongs in a root-readable file or secret store outside
the database and web root. A source-only secret is not a deployment secret.
The application must fail closed when SSH management is enabled without a
valid key. Key rotation requires decrypting and re-encrypting every protected
record with verification before the old version is retired.

### Explicit trust

`ISshBootstrapClient.ObserveHostKeyAsync` observes a host key for operator
review. Observation alone must not persist trust, install a key, or change the
device. An administrator must compare the displayed algorithm and full
`SHA256:` fingerprint with evidence obtained over an independent trusted path,
then explicitly confirm that exact pin.

`SshHostKeyFingerprint` and `SshNetTransport` enforce a SHA-256 host-key pin.
A changed algorithm or fingerprint fails closed. Replacing a pin requires an
explicit, independently verified administrative action; retrying a failed
connection must never update it automatically.

### One-time password bootstrap

`ISshBootstrapClient` permits password access only to install the first
per-device public key after host-key confirmation. `SshBootstrapRequest`
contains the fixed endpoint, username, password, and confirmed pin. The
password must be used once, held only in memory for that operation, and never
persisted in device records, job records, request logs, audit records, or
browser storage.

Generate a distinct key pair for each device. Prefer an algorithm jointly
supported by the device and transport after hardware validation. Do not infer
Ed25519 user-key support from the presence of an Ed25519 host key.

After bootstrap, `IDeviceSshConnections` resolves only the device-owned
endpoint, stored per-device credential, and pin. `ISshTransport` supports
commands and an interactive shell on that fixed connection. Agent forwarding,
X11 forwarding, TCP forwarding, and arbitrary targets are out of scope.

## Grants and terminal sessions

The expected terminal API is:

| Operation | Expected contract |
| --- | --- |
| `POST /api/devices/{mac}/ssh/grants` | Require an enabled named `SecurityAdmin` with recent TOTP step-up. Accept JSON `{ "reason": "..." }`. Return a short-lived, single-use `ticket` and `expiresAt`, bound to the user and device. |
| `GET /api/ssh/terminal?ticket=...` | Upgrade to WebSocket only after validating the ticket, device binding, user, role, step-up, origin, and idle/absolute session limits. Consume the ticket atomically. Device identity comes only from the grant. |

The exact route names must match the implementation before this contract is
published as supported API documentation. Tests must not infer authorization
from an HTTP 404 response: a missing route is not evidence that a security
control works.

Grants are random, unguessable, stored hashed where persisted, bound to one
user and device, and consumed atomically. They expire quickly and cannot be
replayed after success, failure, logout, user disablement, role removal, or
step-up expiry. Grant values must not be logged. Prefer a one-time ticket
exchange rather than a persistent session cookie in a URL.

Require an authenticated, Secure, HttpOnly, SameSite web session for the
terminal page and WebSocket. Validate the WebSocket `Origin` against the
controller's public origin. Legacy bearer keys and arbitrary host/port
parameters are not alternatives to this flow.

Limit concurrent sessions per user and device, bound input/output queues, use
backpressure, and enforce connection, idle, and absolute timeouts. Close both
sides on logout, revocation, cancellation, or connection loss. Terminal text
must be rendered by the terminal component, never injected into HTML.

## Ordered hardening and rollback

`SshHardeningJob` records the device, requesting user, state, current step,
sanitized failure summary, recovery public key, attempt number, and lifecycle
timestamps. It must not contain command output or secrets.

A hardening job follows this order:

1. Confirm model/firmware capability and a tested recovery path. Unknown
   models fail closed.
2. Back up relevant device SSH account, authorized-key, firewall, and
   management configuration outside the device. Do not overwrite a previous
   known-good backup.
3. Observe and independently confirm the host-key pin.
4. Verify the existing access method read-only.
5. Install the new per-device public key while preserving the old access
   method.
6. Install the operator-supplied offline recovery public key. The recovery
   private key is never sent to OpenInform.
7. Open fresh connections using both new public keys and verify noninteractive
   commands. Do not count the original password session as verification.
8. Restrict device SSH to the controller's management source address and
   intended interface. Do not expose SSH on cellular, WAN, or untrusted
   interfaces.
9. Verify fresh controller and offline-recovery connections after the network
   restriction.
10. Disable SSH password authentication, then verify public-key access again
    in fresh connections.
11. Reboot only with separate approval, then repeat persistence and recovery
    checks before declaring the job complete.

Every failure before password disabling preserves or restores password access.
A rollback must not remove the last verified key or apply an untested firewall
rule. A failed rollback is an operator incident, not an automatic retry loop.
Do not simultaneously change the modem's routed, tunnel, NAT, or inform
configuration while validating SSH hardening.

`SystemCfgBuilder` currently emits `sshd.auth.passwd=enabled` when a device is
provisioned. The final integration must define how SSH policy and ordinary
provisioning interact so a later provision cannot silently re-enable password
authentication. This interaction requires model-specific tests and hardware
validation.

## Auditing and data retention

`SshSessionAudit` contains only session metadata: user and device identity,
start/end timestamps, outcome, sanitized failure reason, client source
address, host-key fingerprint, and operator-supplied reason. User/device
relationship deletion is nulling, so the identifying text remains after a user
or device is removed. Credential and job deletion follows the database rules
in `OpenInformDbContext`.

Terminal input, terminal output, shell commands, and recordings are excluded
by design. They can contain passwords, private keys, customer information, or
device identifiers. Failure reasons must be curated summaries, never raw
command output. Apply access control and retention limits to audit metadata,
including source addresses and user identifiers.

## Database and deployment requirements

The shared persistence model includes `ControllerUser`,
`DeviceSshCredential`, `SshHardeningJob`, and `SshSessionAudit`, with matching
SQLite and MySQL migrations. `AdminUser` remains separate and continues to
support existing device-account provisioning; it is not the controller web
identity.

Before deployment:

- Apply and verify both migrations on disposable instances of their actual
  database engines. SQLite testing is not evidence for MySQL or MariaDB.
- Confirm migration history, table/index definitions, delete behavior, and
  upgrade from the previous deployed schema.
- Back up the database and external key-encryption key independently. Test
  restore with the matching key version.
- Keep the database, key file, broker socket, and backups outside the public
  web root.
- Restrict backup access because protected ciphertext, user hashes, public
  keys, and audit metadata remain sensitive.

Use HTTPS for the web application and WSS for terminals. A reverse proxy must
preserve the expected public scheme and host, support WebSocket upgrade, and
pass only explicitly trusted forwarding headers. Configure ASP.NET Core
forwarded-header processing for known proxies; do not trust forwarding headers
from arbitrary clients. Disable proxy response buffering on the WebSocket
route, raise its idle timeout above the application heartbeat interval, and
retain application-level idle/absolute limits. Do not compress terminal
traffic across untrusted networks.

The public origin used for cookies and Origin validation must be explicit.
Redirect HTTP to HTTPS before accepting login, step-up, grants, or terminal
traffic. Use HSTS only after HTTPS is verified for the intended hostname.
Keep the existing device-facing inform listener separate from the admin web
origin; enabling an HTTPS admin portal must not silently change a device's
reachable inform URL.

## Validation and release boundary

Run `dotnet test OpenInform.sln` from the repository root. Security review must
include negative tests for missing configuration, anonymous access, legacy-key
step-up, role changes, TOTP replay, grant replay and binding, host-key changes,
arbitrary targets, cross-origin WebSockets, disabled features, and secret
serialization.

No software-only test establishes hardware support. Full U5GMAXO/Dropbear
support remains pending until the [staged hardening runbook](ssh-hardening-runbook.md)
passes beyond its completed key-only and daemon-reload stages, including
network restriction, flash/reboot persistence, device reboot, and controller
reboot. Record the exact model, firmware, SSH daemon, test
conditions, and result before expanding support.
