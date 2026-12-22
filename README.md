# OpenInform

OpenInform is a self-hosted switch and wireless controller implementing the
UniFi device-facing protocol. It includes device discovery and adoption,
configuration provisioning for a growing catalog of switch and access-point
models, expanded port intent (VLANs, PoE, mirror, speed/duplex, LLDP-MED, STP,
and etherlight colors), firmware upgrades, a browser administration UI,
optional NetBox synchronization, key-preserving migration to and from a
co-located UniFi controller, and simulated U5G mobile-broadband uplink
provisioning with per-box authenticated lease and rollback events.

Protocol research and implementation use observed network traffic,
controller-generated diagnostic outputs, interoperability testing, and
AI-assisted analysis. No Ubiquiti software or firmware is included.

## Supported models

Configuration is generated only for a model with a captured profile in
`src/OpenInform.Core/Config/DeviceModelProfile.cs`. Unknown models may be
adopted, but OpenInform skips configuration pushes when no profile exists
rather than sending a guessed `system_cfg`. `GET /api/supported-models` returns
the live catalog and the exact inform strings each profile accepts.

| Model | Accepted inform identifiers (`model` / `model_display`) | Evidence level and limits |
| --- | --- | --- |
| USW-Aggregation | `USW-Aggregation` | Original captured profile with golden and multi-VLAN tests |
| USW Pro Max 24 | `USW-Pro-Max-24`, `USPM24` | Original profile plus board-code alias and current per-port/etherlight capture goldens; current board profile not yet apply-tested on hardware |
| USW Pro Max 16 | `USW-Pro-Max-16`, `USPM16` | Forward adoption, configuration acknowledgement, and key-preserving return to UniFi verified on hardware |
| USW Pro Max 48 | `USW-Pro-Max-48`, `USPM48` | Captured profile, port layout, and golden tests; live apply pending hardware availability |
| USW Pro Aggregation | `USW-Pro-Aggregation`, `USAGGPRO` | Captured profile (28 SFP+ + 4 SFP28 ports) and golden tests; live apply and rollback on this model still pending |
| USW Enterprise 24 PoE | `USW-Enterprise-24-PoE`, `US624P` | Captured profile (24 PoE ports + 2 SFP+ ports) and golden tests; live apply and rollback on this model still pending |
| Switch flex board profile | `USWED36` | Captured profile and per-port VLAN system_cfg golden; live configuration apply pending |
| ECS aggregation / USWF066 | `ECSAGG`, `USWF066` | Captured profile (48 SFP28 + 6 QSFP28 ports) and golden tests; live apply pending hardware availability |
| Enterprise XG 24-port board profile | `USXG24` | Captured profile and mirror/port golden tests; live apply pending hardware availability |
| U7 Pro XG / U7 Pro XG-B | `U7-Pro-XG`, `U7-Pro-XG-B` | Original captured AP profiles with golden tests |
| U7 Pro | `U7PRO`, `U7-Pro` | Typed per-device AP migration profile (three radios, WPA2/WPA3 SSIDs, mesh). Forward adoption, configuration acknowledgement, and key preservation verified on hardware; independent rollback recovery verified, full automated runner rerun pending |
| USW Flex 2.5G 8 / 8 PoE | `USM25G8P` (PoE) and `USM25G8` (non-PoE) | Separate profiles so PoE lines are never pushed to the non-PoE model; golden tests |
| U5G Max Outdoor | `U5G-Max-Outdoor`, `U5GMAXO` | Simulation-only uplink provisioning plus per-box v2 lease/rollback events; live passthrough is not yet validated |

Where two devices of the same model use different etherlight colors, colors
are stored as per-device intent rather than a model default. Always test an
exact model and firmware on spare hardware with a documented recovery path
before relying on it in production.

## Requirements

- Git.
- .NET SDK 10.0.115 or a later patch in the 10.0.1xx band. `global.json`
  selects this band and prevents builds with an older or newer feature band.
- Network access to nuget.org for the first restore on a new machine.

The controller targets `net10.0`. Development and testing work on macOS and
Linux. The publishing script produces self-contained Linux x64 and Linux
ARM64 packages.

## Clone, build, and test

```bash
git clone https://github.com/open-inform/openinform.git
cd openinform
dotnet restore OpenInform.sln --locked-mode
dotnet build OpenInform.sln --no-restore
dotnet test OpenInform.sln --no-build
```

Build the standalone device simulator separately because it is not part of
the solution:

```bash
dotnet restore tools/OpenInform.DeviceSim/OpenInform.DeviceSim.csproj --locked-mode
dotnet build tools/OpenInform.DeviceSim/OpenInform.DeviceSim.csproj --no-restore
```

CI runs these same locked restores, Release builds, and tests on a clean
Ubuntu runner. Normal tests use temporary SQLite databases and do not need a
running controller, MongoDB, or NetBox. The NetBox live test runs only when
both `NETBOX_LIVE_URL` and `NETBOX_LIVE_TOKEN` are set; use a disposable
NetBox instance because that test creates and deletes tagged objects.

## Run locally

Every admin API request requires a bearer key. There is no default key and no
insecure bypass. If `Admin:ApiKey` is empty, device protocol endpoints stay
available but admin requests fail closed with HTTP 503.

Generate a key for a local shell and pass it through environment configuration:

```bash
export OPENINFORM_ADMIN_KEY="$(openssl rand -base64 36)"
export Admin__ApiKey="$OPENINFORM_ADMIN_KEY"
dotnet run --project src/OpenInform.Server
```

The default development launch profile listens on
`http://localhost:5090`. Open that URL in a browser and enter the generated
key. The GUI stores it only in the current tab's session storage. Closing the
tab clears the browser's copy.

Test the API with the same shell variable:

```bash
curl -H "Authorization: Bearer $OPENINFORM_ADMIN_KEY" \
  http://localhost:5090/api/devices
```

Missing or incorrect keys receive HTTP 401. Use HTTPS for any non-loopback
admin connection; bearer keys are reusable credentials and plain HTTP does
not protect them. Production deployments should inject the key through a
secret manager rather than storing it in `appsettings.json`, shell history,
or the repository.

The server applies pending Entity Framework migrations during startup.
Relative SQLite paths and the firmware root are resolved from the server's
working directory.

## Configuration

ASP.NET Core configuration can be supplied in
`src/OpenInform.Server/appsettings.json`, an environment-specific JSON file,
or environment variables. Environment variables override JSON settings.
Replace each configuration colon with a double underscore: for example,
`OpenInform:InformUrl` becomes `OpenInform__InformUrl`.

### Server and database

| JSON setting | Environment variable | Default or value |
| --- | --- | --- |
| `Admin:ApiKey` | `Admin__ApiKey` | Empty; required for admin API access |
| `Admin:AllowInsecureCookies` | `Admin__AllowInsecureCookies` | `false`; set `true` only on explicit plain-HTTP test deployments so session cookies are not marked `Secure` |
| `Database:Provider` | `Database__Provider` | `Sqlite`; also supports `MySql` |
| `Database:ConnectionString` | `Database__ConnectionString` | `Data Source=openinform.db` |
| `Kestrel:Endpoints:Http:Url` | `Kestrel__Endpoints__Http__Url` | Set to bind an HTTP listener, such as `http://0.0.0.0:8080` |

A MySQL deployment uses a normal MySQL connection string and
`Database__Provider=MySql`. Pomelo selects the server version by connecting
to the configured database at startup.

### Controller identity and device endpoints

| JSON setting | Default | Purpose |
| --- | --- | --- |
| `OpenInform:ControllerUuid` | Example UUID in `appsettings.json` | Stable controller identity; set a unique value per installation |
| `OpenInform:AdvertisedVersion` | `10.6.106` | Device compatibility version, not the OpenInform release version |
| `OpenInform:IdentityKey` | Generated and persisted on first use | Optional fixed controller identity key |
| `OpenInform:InformUrl` | `http://localhost:8080/inform` | URL devices use to reach `/inform`; use a device-reachable address |
| `OpenInform:StunUrl` | `stun://localhost:3478` | STUN URL sent in management configuration |
| `OpenInform:MgmtUrl` | Unset | Management URL sent in management configuration |
| `OpenInform:Discovery:Enabled` | `true` | UDP discovery responder |
| `OpenInform:Discovery:Port` | `10001` | UDP discovery listener port |
| `OpenInform:Discovery:Mac` | First suitable interface MAC | Optional advertised controller MAC |
| `OpenInform:Discovery:Model` | `OpenInform Controller` | Advertised model |
| `OpenInform:Discovery:Name` | Machine name | Advertised controller name |
| `OpenInform:Discovery:FirmwareVersion` | Server version | Advertised firmware version |

For real devices, change `OpenInform:InformUrl` from localhost to an address
on the controller that those devices can reach. The listener and inform URL
ports must agree.

### Firmware store

`Firmware:Root` defaults to `firmware`. The operator-managed catalog is
`<root>/firmware-catalog.json`; images live at
`<root>/<rawModel>/<version>/<fileName>`. Only cataloged images are offered
or served. See [Firmware upgrades](docs/firmware-upgrades.md) for the catalog
format and upgrade lifecycle.

Devices must download images without admin credentials, so
`/dl/firmware-cached/...` is intentionally public. Do not place confidential
files in the firmware store.

### NetBox synchronization

| JSON setting | Default | Purpose |
| --- | --- | --- |
| `NetBox:Enabled` | `false` | Enable background synchronization |
| `NetBox:BaseUrl` | Empty | NetBox base URL |
| `NetBox:Token` | Empty | NetBox API token; inject as `NetBox__Token` |
| `NetBox:TlsSkipVerify` | `false` | Accept invalid NetBox TLS certificates; test use only |
| `NetBox:ReconcileIntervalMinutes` | `15` | Full reconciliation interval |

See [NetBox integration](docs/netbox-integration.md) for synchronization and
ownership behavior.

### Co-located UniFi controller migration

The optional `UnifiNeighbor` section is disabled by default. Its settings are
`Enabled`, `MongoHost` (default `127.0.0.1`), `MongoPort` (default `27117`),
`Database` (default `ace`), `InformUrl`, `ApiBaseUrl` (default
`https://127.0.0.1:8443`), `Site` (default `default`), `AdminUser`, and
`AdminPassword`. Environment names use the `UnifiNeighbor__` prefix.

Keep the MongoDB and API addresses on loopback unless the deployment has an
explicit secure network design. Inject the neighbor password as
`UnifiNeighbor__AdminPassword`; never commit it. See
[Controller migration](docs/neighbor-migration.md) for the move-in, key-preserving
return (`POST /api/devices/{mac}/migrate`), and factory-key release workflow.

### Port profiles and device intent

Named port profiles are managed through `/api/port-profiles`. Per-device port
overrides and etherlight network colors are stored on each device and rendered
through `PortIntentMapper`. Supported per-port intent includes native and
tagged VLANs, excluded VLANs, PoE mode, enable/disable, speed and duplex
autonegotiation, port isolation, keepalive, STP port mode, LLDP-MED, port
security, operating mode, and mirror destination (`MirrorPort`). Profiles are
validated against the model's captured emitter (`SwitchFastapply`,
`SwitchLegacy`, or `AccessPoint`) before they are pushed.

### U5G uplink provisioning and lease events

U5G Max Outdoor (`U5G-Max-Outdoor`, `U5GMAXO`) has a simulation-only mobile
broadband profile configured through `PUT /api/devices/{mac}/uplink` and mode
endpoints under `/api/devices/{mac}/uplink`. Live passthrough has not been
validated on hardware. See [U5G Primary Internet passthrough](docs/u5g-passthrough.md).

Lease and rollback events from a downstream AMMUX box are delivered to
`POST /api/uplink-events` and authenticated with per-box HMAC-SHA256 keys.
Boxes are enrolled and managed through `/api/uplink-boxes`. Enrollment,
rotation, revocation, and disable require a signed-in SecurityAdmin session
with a fresh TOTP step-up (five-minute lifetime, established through
`POST /api/auth/login`, `POST /api/auth/totp/enrollment` and
`POST /api/auth/totp/confirmation` when TOTP is not yet enabled, then
`POST /api/auth/step-up`); cookie-authenticated writes also require same-origin
headers. The legacy `Admin:ApiKey` does not carry a step-up claim and receives
HTTP 403 on these endpoints. See
[Uplink lease events](docs/uplink-events.md).

### UniFi Protect companion

The `ProtectCompanion` section is disabled by default. When enabled against a
Protect `7.4.119` console's local integration API, it provides a read-only
gateway and sensor inventory on `GET /api/protect-companion/inventory` and in
the web UI. It can pin an exact SHA-256 certificate fingerprint for self-signed
consoles and otherwise uses standard platform TLS validation. It does not
perform adoption, sensor pairing, alarms, configuration, or firmware
operations. See [Protect companion](docs/protect-companion.md) for the
configuration and safety boundary.

## Admin and device HTTP surfaces

Admin `/api` routes accept either a controller session cookie (with named
users and `Viewer`, `Operator`, or `SecurityAdmin` roles) or
`Authorization: Bearer <Admin:ApiKey>` for legacy automation, which maps to
`SecurityAdmin` without TOTP step-up. `POST /api/uplink-events` is the
exception: it authenticates with a per-box HMAC signature instead of admin
credentials. Sensitive operations such as port-profile writes, neighbor
imports, and uplink re-arm or rollback enforce their specific role policy.

The device-facing `POST /inform`, `GET /status`, and `GET /ident` endpoints do
not require the admin key. Firmware downloads and `GET /healthz/db` are also
outside admin authentication. Device inform encryption does not make these
HTTP endpoints private: status, identity, health, and firmware responses can be
read by clients that can reach the listener, and the factory device key is
public interoperability information. Restrict these listeners to trusted device
and management networks, and do not expose them directly to the internet.
Protect admin traffic with HTTPS and network policy without blocking device
access to inform and firmware downloads.

## Device simulator

With the server running and its admin key in `OPENINFORM_ADMIN_KEY`, run:

```bash
dotnet run --project tools/OpenInform.DeviceSim -- http://localhost:5090
```

An optional second argument names a directory for decrypted inform and
setparam captures. The simulator exercises adoption, provisioning,
acknowledgement, and, when a compatible image is present, firmware upgrades.
It returns a nonzero exit code when a check fails.

## Publish Linux packages

`publish.sh` supports `linux-x64` and `linux-arm64`, with both built by
default:

```bash
./publish.sh linux-x64
```

Artifacts are written under `dist/` as
`openinform-<git-description>-<rid>.tgz`. Downstream packaging must use the
`openinform` prefix. Publish from a clean tagged checkout for a reproducible
version label. The packages are
self-contained, so the target Linux host does not need the .NET runtime.

Set the production admin key, database, reachable inform URL, and persistent
firmware path when installing the package. Keep the SQLite database or MySQL
data and the firmware store on persistent storage.

## Hardware validation

The [device onboarding cookbook](docs/device-onboarding-cookbook.md#8-worked-result-u5g-max-outdoor)
records a real U5G Max Outdoor evaluation: pre-adoption capture, existing-key
migration, and a cached-firmware upgrade from `7.3.34.18233` to `8.0.4.19980`.
The [supported models](#supported-models) table above lists which switch and
access-point models have additional hardware migration or apply evidence and
which profiles are capture-only or simulation-only. Simulator results are not
a substitute for hardware checks on your exact model and firmware.

## Documentation and contributing

- [Protocol documentation](docs/protocol/README.md)
- [Device onboarding cookbook](docs/device-onboarding-cookbook.md)
- [Adding device support](docs/device-support.md)
- [UniFi neighbor migration](docs/neighbor-migration.md)
- [U5G Primary Internet passthrough](docs/u5g-passthrough.md)
- [Uplink lease events](docs/uplink-events.md)
- [Firmware upgrades](docs/firmware-upgrades.md)
- [SSH management security architecture](docs/ssh-management.md)
- [SSH hardening and recovery runbook](docs/ssh-hardening-runbook.md)
- [NetBox integration](docs/netbox-integration.md)
- [Contributing](CONTRIBUTING.md)
- [Governance](GOVERNANCE.md)
- [Code of Conduct](CODE_OF_CONDUCT.md)
- [Security policy](SECURITY.md)

## License

Copyright (C) 2026 SipMX LLC.

OpenInform is licensed under the GNU Affero General Public License, version 3
only (`AGPL-3.0-only`). See [LICENSE](LICENSE) and [NOTICE](NOTICE).

This project is independent and is not affiliated with, endorsed by, or
sponsored by Ubiquiti Inc. UniFi and Ubiquiti are trademarks of Ubiquiti
Inc.; they are used here only to describe device compatibility.
