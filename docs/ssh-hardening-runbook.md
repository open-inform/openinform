# SSH hardening and recovery runbook

## Status and stop conditions

This is the deployment and hardware-validation procedure for the architecture
in [SSH management security architecture](ssh-management.md). It is not a
record of completed hardening. U5GMAXO/Dropbear support is **pending hardware
validation**. Do not run the device-change stages until the final integrated
service exposes the expected controls and its automated security tests pass.

Stop immediately if any of these conditions holds:

- The exact model, firmware, SSH daemon, or configuration mechanism is not in
  the tested support matrix.
- The host key cannot be verified over an independent trusted path.
- There is no current backup or tested offline recovery key.
- The new per-device key has not passed a fresh-connection test.
- A command, configuration value, service name, or recovery procedure has not
  been verified for this exact device.
- The controller database, external encryption key, or restore procedure is
  not backed up and tested.
- Password authentication would be disabled before both replacement access
  methods are verified.
- A change would also alter inform, routing, tunnel, NAT, or WAN behavior.
  SSH validation must isolate one concern at a time.

Do not retry blindly after a failure. Record the job state and current step,
retain the existing session, and use the rollback decision below.

## 1. Preparation and acceptance criteria

Assign one operator and one independent reviewer. Use an isolated management
network and a canary device with console or other physical recovery available.
Keep the known-good controller available. Do not test against production.
For each new model, rehearse its factory-reset and recovery procedure before
changing SSH policy. Identify trusted and untrusted test sources and every
management interface; a successful test on another modem or switch does not
validate this profile.

Prepare a change record containing:

- Exact model, display model, raw model, firmware, and SSH daemon version.
- Management interface and controller source address, without publishing
  environment-specific values in public artifacts.
- Existing SSH account and access method, with credentials held only in the
  approved secret store.
- Current host-key algorithm and full SHA-256 fingerprint.
- Backup locations, creation time, and restore verification.
- Offline recovery public key and the identity of its private-key custodian.
- Authorized change window and explicit approval for any device reboot.
- Expected grant route and API schema from the integrated implementation.

The canary is accepted only when all of these are true:

1. A named `SecurityAdmin` with recent TOTP can obtain a single-use grant.
2. Anonymous, legacy-API-key, underprivileged, replayed, cross-origin, and
   arbitrary-target requests are denied.
3. The per-device key and offline recovery key each open a fresh shell.
4. Password access no longer works after the final stage, while both keys
   still work.
5. Port 22 accepts connections only from the intended controller source on
   the intended management interface. Cellular, WAN, and untrusted networks
   cannot connect.
6. No private key, imported password, TOTP seed, grant secret, or terminal
   content appears in the API, browser storage, job record, audit, or logs.
7. Device and controller restarts preserve the intended configuration and
   recovery access.
8. A rollback drill restores the documented access method without losing
   device management.
9. Inform/adoption and unrelated device functions remain unchanged.
10. The device rejects local and remote TCP forwarding, and agent or X11
    forwarding where supported, while normal command and terminal access
    remain available.

## 2. Controller backup and restore rehearsal

Back up before applying the SSH schema or enabling the feature:

- The controller database, using the database engine's consistent backup
  procedure. Do not copy an active SQLite database without its transaction
  state or use SQLite-only instructions for MySQL/MariaDB.
- The external SSH key-encryption key and its version identifier.
- Relevant non-secret controller configuration, with secrets kept in the
  approved secret store.
- The previous controller package and schema version for recovery planning.

Store backups outside the web root with operator-only permissions. A database
backup contains protected private keys, password hashes, device material, and
audit metadata even though it does not contain the external encryption key.

Perform a restore rehearsal on a disposable instance before changing a real
controller:

1. Restore the database and the matching external key version.
2. Start the exact intended controller build with SSH management enabled.
3. Verify schema migration history and expected SSH tables/indexes.
4. Verify a known public-key connection and protected TOTP validation without
   printing either secret.
5. Stop the controller, confirm no broker/socket listener remains, and check
   logs for secret leakage or migration errors.
6. Repeat the health check after at least 10 seconds and confirm the process
   ID has not changed.

Losing the database requires credential re-enrollment or restore from a
consistent backup. Losing the external encryption key makes protected private
keys and TOTP seeds unusable even if the database survives. The offline device
recovery key must remain usable in either case; it does not decrypt the
controller database.

## 3. SQLite and MySQL migration verification

Run the normal solution tests first from the repository root:

```sh
dotnet restore OpenInform.sln --locked-mode
dotnet test OpenInform.sln --no-restore
```

For each supported database engine, use a disposable database and the normal
startup migration path. Do not point a test at production. Verify the previous
schema can be upgraded, then check:

- `ControllerUsers`, `DeviceSshCredentials`, `SshHardeningJobs`, and
  `SshSessionAudits` exist with the expected columns and constraints.
- `ControllerUsers.Username` and `DeviceSshCredentials.DeviceId` have unique
  indexes.
- `SshHardeningJobs.State` and `SshSessionAudits.StartedAt` have indexes.
- Device credentials are removed with their device. Hardening-job users are
  restricted from deletion. Audit user/device foreign keys become null while
  the metadata remains.
- All date/time values retain UTC semantics.
- Protected values remain opaque ciphertext and are not exposed by startup
  diagnostics or API responses.

Use the EF design-time factories and migration classes as the source of truth
for provider-specific SQL. Confirm the migration is registered in the engine's
migration-history table after service startup. Do not infer MySQL/MariaDB
compatibility from SQLite tests or a successful compilation.

Record engine version, controller commit, migration ID, migration-history row,
schema/index check, service health check, and log review. A failed migration
must be inspected for partial application and fixed forward; do not blindly
rerun it.

## 4. HTTPS, WSS, and broker deployment

Before enabling terminal access:

1. Configure a valid HTTPS certificate for the admin origin.
2. Configure explicit trusted reverse proxies and forwarded-header handling.
   Do not trust forwarding headers from arbitrary clients.
3. Verify HTTP login, step-up, grant, and terminal attempts cannot bypass the
   HTTPS requirement.
4. Enable Secure, HttpOnly, SameSite cookies and exact WebSocket Origin
   validation.
5. Configure the reverse proxy for WebSocket upgrade on the terminal route.
   Disable response buffering and set proxy idle timeouts above application
   heartbeats, without disabling application session limits.
6. Verify HSTS only after HTTPS works for the intended hostname.
7. Create a local Unix-socket directory with mode `0700`, owned by the broker
   service account. Grant socket access only to the web application and
   broker identities.
8. Start the broker with no TCP listener and confirm its socket is not in the
   web root or on a network filesystem.
9. Verify feature-disabled startup exposes neither grant/terminal endpoints
   nor a broker listener.

Keep the device-facing inform listener and the admin web origin distinct.
Changing HTTPS or reverse-proxy configuration must not silently change the
device-reachable inform URL.

## 5. Identity and credential acceptance

Create named users with least privilege. Keep legacy `Admin:ApiKey` automation
on the existing administrative API only. Verify it cannot authenticate a web
session, satisfy step-up, request a grant, open a terminal, or start
hardening.

For each `SecurityAdmin`:

- Enroll TOTP through the protected flow and verify the secret is stored only
  as protected ciphertext.
- Verify a correct recent code, an incorrect code, a replayed time step,
  throttling, logout, disablement, and role removal.
- Confirm step-up expiry invalidates outstanding grants and active sessions
  according to the implementation contract.

For each canary device:

- Observe the host key and compare its full fingerprint independently.
- Confirm the pin explicitly. Observation alone must not create trust.
- Supply the existing password only to the one-time bootstrap operation.
- Generate a unique device key pair and store only the protected private key
  and public key.
- Confirm imported passwords are not persisted and private/protected fields
  are absent from serialized responses.
- Confirm a changed host key fails closed and cannot be replaced by retrying.

## 6. Canary hardening stages

The controller's hardening job must make these steps observable. Use the job
ID in the change record; do not put passwords or private keys in the reason
or operator notes.

### Stage A: evidence and backup

1. Verify the exact model/firmware is in the tested support matrix. Unknown
   models fail closed.
2. Capture only non-secret capability evidence: daemon version, supported
   user-key algorithms, account shell, configuration mechanism, relevant
   firewall state, and persistence behavior.
3. Back up SSH account, authorized keys, firewall, and management
   configuration. Protect any secret-bearing backup.
4. Verify the old access method read-only and retain that session for
   recovery.

### Stage B: install and verify keys

1. Install the new per-device public key without disabling the old access
   method.
2. Install the offline recovery public key. OpenInform must never receive its
   private key.
3. From separate fresh connections, test each public key with a
   noninteractive read-only command.
4. Confirm successful authentication, expected account privileges, host-key
   pin, and clean disconnect.
5. Abort without changing password or firewall settings if either key fails.

Hardware validation record for `U5GMAXO` firmware `8.0.4.19980`, tested
2026-12-09:

- Dropbear 2025.89 accepted user keys from `/etc/dropbear/authorized_keys`.
  The account home-directory key file was not accepted by the running daemon.
- Fresh connections with the OpenInform key and an independently held offline
  recovery key both succeeded with Ed25519 host-key pinning.
- Password authentication remained enabled and operational. System
  configuration, routes, SSH settings, key-file ownership/mode, and every
  firewall rule were unchanged.
- Firewall comparison excludes only `iptables-save` timestamp comments and
  chain traffic counters; it compares all rules.

This validates Stage B only for the exact tested model and firmware. Stages C
and D remain unvalidated and the executable profile must continue to block
them.

Additional daemon-reload and rollback validation on the same model, firmware,
and date:

- Removing only the OpenInform key preserved fresh recovery-key and password
  sessions, and that removed key was rejected. Restoring the exact backup
  recovered both key-only sessions.
- Terminating the verified listener caused `inittab` to respawn Dropbear
  without a fallback. The replacement listener retained the pinned host keys
  and remained stable on a later check; both keys and password authentication
  succeeded again.
- System configuration, routes, SSH settings, key-file metadata, and every
  firewall rule remained unchanged. No `cfgmtd` write or reboot was performed.

This validates authorized-key rollback and persistence across a daemon reload.
It does not validate flash/reboot persistence, network restriction, password
disabling, or reboot recovery. Stages C and D remain blocked.

### Stage C: restrict network access

1. Apply the verified source-address and interface restriction while keeping
   the original session open.
2. Verify a fresh controller connection and a fresh offline-recovery
   connection.
3. Verify port 22 is denied from an untrusted test source and is not listening
   on WAN/cellular interfaces.
4. Verify inform and unrelated networking state are unchanged.
5. Roll back the firewall rule immediately if controller or recovery access
   is lost.

### Forwarding-policy validation

Do not infer device forwarding policy from the controller broker's lack of a
forwarding API. Use only a device-profile configuration whose forwarding
options have been verified for this exact model and firmware.

1. Request local and remote TCP forwarding in separate host-pinned sessions
   and verify the device rejects both. Test agent and X11 forwarding where
   the device supports them.
2. Verify normal noninteractive commands, both recovery paths, and the
   controller terminal still work.
3. Restore the previous daemon policy and confirm its behavior if the test
   fails. Record the exact policy options and connection results before
   proceeding to password disabling.

### Stage D: disable passwords and prove persistence

1. Disable password authentication only after Stages B and C pass.
2. Verify password authentication is rejected and both public keys still
   work in fresh connections.
3. Review the generated device configuration for ordinary provisioning. The
   current shared builder emits `sshd.auth.passwd=enabled`; final integration
   must prevent an ordinary provision from silently reversing hardening.
4. Record the persistent paths and configuration-write mechanism for the
   exact device. Safely reload the daemon and recheck both keys, password
   rejection, source restriction, forwarding rejection, and inform. A daemon
   reload does not establish flash or reboot persistence.
5. Obtain separate approval and reboot the device once.
6. Repeat key-only access, source restriction, forwarding rejection, port
   exposure, and inform checks.
7. Restart the controller once. Verify database health, external key access,
   stable service PID, broker permissions, host-key enforcement, grant
   issuance, and terminal recovery.
8. Mark the job complete only after all checks pass and logs/audits contain
   no secrets or terminal content.

Do not issue concurrent hardening jobs for one device. Do not retry after an
ambiguous disconnect until device and job state have been reconciled.

## 7. Terminal and audit validation

Using the integrated route contract in the architecture document:

- `POST /api/devices/{mac}/ssh/grants` must require a named `SecurityAdmin`
  and recent TOTP step-up, accept a reason, and return a ticket and expiry.
- `GET /api/ssh/terminal?ticket=...` must consume the ticket atomically and
  bind it to the same user and device. The terminal URL has no device target.

Test anonymous access, the legacy API key, `Viewer`, `Operator`, expired
step-up, disabled users, revoked roles, expired grants, replayed grants,
user/device substitution, arbitrary host/port parameters, and cross-origin
WebSockets. Verify rate limits, concurrent-session limits, backpressure,
resize, idle timeout, absolute timeout, logout revocation, and clean shutdown.

Audits must contain only user/device metadata, timestamps, outcome, sanitized
failure, source address, host fingerprint, and operator reason. They must not
contain terminal input/output, shell commands, recordings, credentials, grant
secrets, or raw command output.

## 8. Rollback and recovery decision

| Observation | Required response |
| --- | --- |
| New key fails before firewall/password changes | Stop. Preserve old access and remove only an unverified new key if safe. |
| Recovery key fails before firewall/password changes | Stop. Do not harden further. Restore the known-good authorized-key set if changed. |
| Controller loses access after firewall change | Restore the previous verified firewall state using the retained session or console. |
| Untrusted source retains SSH access | Stop rollout. Restore the previous verified access policy and investigate the rule set. |
| Forwarding succeeds after applying its restriction | Stop. Restore the previous daemon policy and investigate before disabling passwords. |
| Password login still works after disabling | Do not mark complete. Determine whether another account or configuration path re-enabled it. |
| Public-key login fails after password disabling | Use the offline recovery key or console. Restore the last verified SSH policy; do not factory-reset first. |
| Controller cannot decrypt credentials | Restore the matching external key version from secure backup. Device recovery remains independent. |
| Controller migration or service health fails | Inspect exact logs and migration history. Fix forward on a verified backup; do not blindly rerun. |
| Device reboot loses configuration | Use offline recovery/console, restore the known-good configuration, and mark that model/firmware unsupported pending investigation. |

A rollback that cannot be verified is not complete. Escalate with the exact
job state, step, observed errors, and available recovery access, without
sharing secrets or terminal content.

## 9. Rollout record and expansion

For each canary, record the date, controller commit, exact model/firmware,
SSH daemon, database engine/version, migration ID, test conditions, operator,
reviewer, result, and rollback result. Keep private addresses, credentials,
and customer-specific evidence out of public reports.

Expand from one canary to one additional device of the same validated profile,
then to a small maintenance cohort. Each new model or SSH daemon family starts
at capability discovery and receives its own validation record. No adoption,
firmware-upgrade, or simulator result substitutes for this process.
