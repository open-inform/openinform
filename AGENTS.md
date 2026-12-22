# Working in OpenInform

OpenInform is the C#/.NET controller, device protocol implementation, admin
API, web interface, persistence layer, and device simulator. Keep controller
behavior in this repository. The NetBox plugin has its own owner; do not
duplicate its implementation here.

## Start with the existing documentation

- `docs/device-onboarding-cookbook.md` is the hardware-validated procedure for
  capturing a device before adoption, moving it with its existing key, and
  testing a cached firmware upgrade.
- `docs/device-support.md` covers sanitized fixtures, model profiles, golden
  tests, DeviceSim, and firmware metadata.
- `docs/neighbor-migration.md` defines co-located UniFi moves and the
  factory-key release behavior.
- `docs/protect-companion.md` defines the read-only Protect companion boundary,
  supported Protect version, and TLS trust configuration.
- `docs/firmware-upgrades.md` defines the operator-managed image store and
  upgrade lifecycle.
- `docs/ssh-management.md` defines SSH identity, credential, broker, grant,
  and audit security boundaries.
- `docs/ssh-hardening-runbook.md` defines migration checks, staged canary
  validation, offline recovery, and rollback.
- `tests/fixtures/README.md` defines the public deterministic fixture pipeline.

Search these documents and the existing tests before designing a new workflow.
Do not present a successful simulator run as hardware validation or a
successful adoption as configuration support.

## Build and test

Use the .NET 10 SDK selected by `global.json`. From the repository root:

```sh
dotnet restore OpenInform.sln --locked-mode
dotnet build OpenInform.sln --no-restore
dotnet test OpenInform.sln --no-build
```

Build DeviceSim separately because it is not in the solution:

```sh
dotnet restore tools/OpenInform.DeviceSim/OpenInform.DeviceSim.csproj --locked-mode
dotnet build tools/OpenInform.DeviceSim/OpenInform.DeviceSim.csproj --no-restore
```

Build self-contained Linux packages with:

```sh
./publish.sh linux-x64
./publish.sh linux-arm64
```

When fixture tooling or examples change, also run:

```sh
python3 -m unittest discover -s tests/fixtures -p 'test_*.py'
python3 tests/fixtures/build_fixtures.py --check
python3 tests/fixtures/build_unifi24_fixtures.py --check
python3 tests/fixtures/build_unifi200_fixtures.py --check
python3 tests/fixtures/remap_identifiers.py --check
python3 tests/fixtures/scan_fixture_privacy.py
```

Do not claim a component works from tests run in another repository. Record
hardware validation separately, including exact model identifiers, firmware
versions, test conditions, and unsupported behavior.

## Code ownership and invariants

- `src/OpenInform.Core/` owns protocol codecs, device identity, and
  configuration generation.
- `src/OpenInform.Data/` owns persistence and EF Core migrations.
- `src/OpenInform.Server/` owns HTTP endpoints, services, and the admin UI.
- `src/OpenInform.Unifi/` owns read-only neighbor inventory and move commands.
- `src/OpenInform.NetBox/` is the optional automatic NetBox writer.
- `tools/OpenInform.DeviceSim/` owns synthetic lifecycle testing.

Preserve inform wire compatibility. The wire magic is `TNBU`; devices may use
protocol version 0 and alternate CBC/GCM modes. Responses must echo the exact
request version, and authenticated data must preserve the original header.
Do not re-mint `cfgversion` while a device acknowledgment is in flight.

Provision only models with captured profiles. An unknown model must be logged
and skipped rather than receiving a guessed `system_cfg`. Keep `model`,
`model_display`, and firmware `rawModel` distinct. Import firmware only for a
verified platform and record its hash.

All `/api` operations require the configured admin bearer key and fail closed
when it is absent. Never expose admin credentials, neighbor credentials, or
device authentication keys in API responses, change logs, or logs. Device
inform, status, identity, health, and firmware endpoints have different
authentication requirements; review `README.md` before changing that boundary.

The legacy admin API key must not satisfy SSH step-up or issue terminal/hardening
grants. Require a named `SecurityAdmin` and recent TOTP verification. Never
serialize password hashes, protected TOTP secrets, private keys, grant secrets,
or bootstrap passwords. Pin host keys explicitly, use per-device credentials,
and audit metadata only. Unknown models fail closed; keep password access until
both the per-device key and offline recovery key pass fresh-connection tests.
Run the staged runbook on isolated hardware before claiming device support.

## Device and firmware work

Start with a real device on an isolated management network, a known-good
controller, and a documented recovery path. Capture evidence before adoption.
Use an explicit device-reachable inform URL when moving a device. Request a
firmware upgrade once, then observe download, write, reboot, and the final
reported version without automatic retries.

Do not add a modem, switch, or access-point configuration profile from model
similarity alone. Modem-specific configuration and router management are not
established by the U5G Max Outdoor lifecycle and firmware result in the
cookbook.

## Private material and public artifacts

Raw captures, device keys, credentials, private mapping files, customer data,
and environment-specific helper scripts belong under the ignored
`tests/fixtures/fixcaps/` directory or outside the repository. Never use
`git add -f` for that directory. Before every commit, check that ignored
private files have not become tracked.

Use documentation IP addresses and locally administered unicast MACs in public
examples. Automated scrubbing does not replace manual review. A fresh clone
must build and test without private material.

Do not commit third-party controller software or vendor firmware. Public
claims must match implemented and tested behavior. OpenInform is independent;
Ubiquiti and UniFi are Ubiquiti Inc. trademarks. The controller is licensed
`AGPL-3.0-only`.

Follow the configured git policy. Do not push or publish changes without an
explicit request.
