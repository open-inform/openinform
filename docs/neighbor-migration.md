# UniFi neighbor and one-click device moves

OpenInform can run beside another UniFi controller, called the neighbor in
this document, and move devices between the two controllers.
The feature is disabled by default and requires network access to the
neighbor's MongoDB and session API.

## Configuration

Configure the `UnifiNeighbor` section. The options are `Enabled`, `MongoHost`,
`MongoPort`, `Database`, `InformUrl`, `ApiBaseUrl`, `Site`, `AdminUser`, and
`AdminPassword`. Environment variables use the ASP.NET Core form, for example
`UnifiNeighbor__Enabled=true` and `UnifiNeighbor__MongoHost=127.0.0.1`.

The defaults select MongoDB `ace` on `127.0.0.1:27117`, the `default` site,
and the session API at `https://127.0.0.1:8443`. Set `InformUrl` to the
neighbor's device-reachable inform URL. If it is omitted, OpenInform derives
it from its own inform URL by substituting port 8080; explicit configuration
is recommended when that heuristic does not match the deployment.

Supply neighbor credentials through the deployment's secret configuration,
not a tracked appsettings file. `AdminUser` and `AdminPassword` are optional:
without them, moves into OpenInform return manual repointing instructions.
The neighbor API commonly uses a self-signed certificate on loopback. Restrict
MongoDB and the session API to trusted interfaces; do not expose an
unauthenticated MongoDB service to an untrusted network.

## Read-only device shadow

`IUnifiNeighborDb` and `MongoUnifiNeighborDb` read the neighbor's MongoDB over
its wire protocol without a MongoDB driver dependency.
`GET /api/unifi-neighbor/devices` lists the devices visible to the official
controller. The per-device inform key `x_authkey` is used during a move but
is not serialized by this API.

## Move to OpenInform

`POST /api/unifi-neighbor/devices/{mac}/move` performs these steps:

1. OpenInform creates a pending row carrying the device's current `x_authkey`
   and `cfgversion` from the neighbor document. The key is not rotated. When
   the device arrives, the existing key lets adoption complete without an
   Adopt click or adoption setparam. The seeded `cfgversion` prevents a
   spurious resynchronization on arrival.
2. When neighbor admin credentials are configured,
   `IUnifiControllerApi.RepointDeviceAsync` logs in through `POST /api/login`
   and sends `POST /api/s/<site>/cmd/devmgr` with the `migrate` command and
   the target `inform_url`. The neighbor queues the management update that
   repoints the device. Updating only the device document's `inform_url` is
   not equivalent to this command.
3. The target URL must be reachable from the device. On a multi-homed
   controller, use the address on the same management network as the device,
   not an address that only the controller host can reach.
4. Without credentials, or if the repoint request fails, the pending row is
   still created and the response includes manual instructions. In the UniFi
   UI, set the device's Override Inform Host to the OpenInform inform URL.

A neighbor device with a stuck `pending_firmware_url` may not process the
migration update while it retries the firmware download. Resolve or cancel
that upgrade through the neighbor controller before retrying the move. Do not
edit another controller's database as a routine migration procedure.

## Import through a co-located operator

`POST /api/unifi-neighbor/devices/{mac}/import` accepts a device inventory
record from a trusted co-located migration operator. The request includes the
existing inform key and configuration version; neither is returned by the
inventory API. OpenInform creates the same pending, key-preserving record as a
neighbor move without requiring its own process to connect to MongoDB.

The caller must be authorized as an Operator. Keep this endpoint on the same
authenticated admin boundary as other configuration writes. A caller that can
supply device keys has the same authority as one that can read the neighbor
database, so do not expose it as a separate unauthenticated service.

For `U7PRO`, the import must also include `apMigrationProfile`: an ordered,
validated per-device profile built from the neighbor's current
`expected_system_cfg`. It preserves radios, WPA2/WPA3 SSIDs, mesh settings,
and platform intent that the site-wide Wi-Fi model cannot represent.
OpenInform encrypts this profile with its installation key, excludes it from
device API responses, and rejects a `U7PRO` import that omits it. Controller
identity, inform endpoint, configuration-version, and checksum fields are not
imported as device intent. The original controller remains the recovery point
until the new configuration is acknowledged and independently verified.

## Move back to UniFi

`POST /api/devices/{mac}/migrate` accepts a JSON body containing `informUrl`:

```json
{"informUrl":"http://192.0.2.10:8080/inform"}
```

On the device's next inform, OpenInform returns a setparam containing the new
inform URL and omits `authkey`. The device keeps its existing key and can be
adopted again by the original controller. OpenInform retains its device record
and pending migration state so that the migration can be reversed. Verify a
fresh inform and completed adoption on the destination before treating the
move as successful.

When UniFi initiated the forward move with its `migrate` command, a fresh
inform is not sufficient to complete the return. UniFi can retain
`migrate_inform_url` and leave the device in `PROVISIONING`. After verifying
the fresh inform, issue `cancel-migrate` for that MAC through
`/api/s/{site}/cmd/devmgr`, then verify that the migration target is empty,
the inform URL is the UniFi URL, and the device reaches `CONNECTED`.

`POST /api/devices/{mac}/release` accepts the same JSON shape but has different
key semantics:

```json
{"informUrl":"http://192.0.2.10:8080/inform"}
```

On the device's next inform, OpenInform returns a setparam that restores the
factory authkey and sets the supplied inform URL. When the device re-informs
with the factory key, OpenInform deletes its record. On the official
controller, the device appears pending and requires Adopt or an independently
configured auto-adoption mechanism because its previous rotated key no longer
matches.

Only release a device to a URL that the device can reach. Keep either console
or physical recovery access until the move and subsequent provision have been
verified.
