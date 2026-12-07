# 01 - Architecture and Device Lifecycle

Source: network traffic observed between UniFi devices and controllers,
and interoperability testing of this project against real switches and
access points.

## System model

Two roles:

- **Device**: UniFi AP, switch, or gateway. Runs firmware that periodically
  contacts the controller and applies whatever configuration the controller
  pushes. Has no persistent user-facing configuration UI of its own; the
  controller is the source of truth.
- **Controller**: owns the device database, serves the device-facing HTTP
  endpoints, and answers discovery.

The fundamental design property: **devices pull, the controller never pushes
over a long-lived connection.** There is no persistent control connection.
All management flows through the device's periodic "inform" HTTP POST; the
controller's entire management will is expressed in the inform *response*.

Managing switches and access points does not require Ubiquiti console
hardware: this project adopts, configures and upgrades real switches and
access points while running on ordinary Linux servers.

## The four channels

| # | Channel | Transport | Port | Direction | Purpose |
|---|---------|-----------|------|-----------|---------|
| 1 | UBNT discovery | UDP broadcast 255.255.255.255 | 10001 | both | L2 discovery of devices and controllers on the local segment |
| 2 | DHCP option 43 | DHCP | 67/68 | DHCP server -> device | Tells a device the controller IP at address-assignment time |
| 3 | Inform | HTTP (TCP) | 8080 | device -> controller | The management channel: status up, config/commands down |
| 4 | STUN | UDP | 3478 | both | NAT discovery for the device; wake-up pokes from the controller |

Notes:

- Discovery: see [02-discovery.md](02-discovery.md).
- Inform: see [03-inform-envelope.md](03-inform-envelope.md).
- STUN: the port comes from the `stun_url` the controller hands the device
  in `mgmt_cfg` during adoption. See [07-stun.md](07-stun.md).
- DHCP option 43 is consumed device-side; the controller does not need to
  implement DHCP itself, only something on the management network has to
  hand out the option.
- DNS: a factory-default device informs to `http://unifi:8080/inform`, so a
  DNS record for the bare hostname `unifi` on the device's network is a
  further way to reach a controller.

## The inform loop (the heart of the system)

Once a device knows a controller address it loops forever:

1. Device POSTs an inform: binary envelope, AES-encrypted JSON payload with
   device state (MAC, model, firmware, IP, uptime, reported `cfgversion`,
   ...). Exact envelope: [03-inform-envelope.md](03-inform-envelope.md).
2. Controller decrypts (with the device's stored authkey, else the default
   key), parses JSON, updates the device record, and decides what the device
   should do next.
3. Controller replies in the same HTTP response, encrypted with the same key
   and mode as the request:
   - `"_type":"noop"` with an `interval` - nothing to do, inform again in N
     seconds.
   - `"_type":"setparam"` with `mgmt_cfg` and/or `system_cfg` and a fresh
     `cfgversion` - adopt / reconfigure.
   - `"_type":"upgrade"` with a firmware `version` and download `url` (see
     [../firmware-upgrades.md](../firmware-upgrades.md)).
4. Device applies, then informs again after `interval` seconds.

Because the response is the only downlink, **every** controller action -
adoption, config push, firmware upgrade, reboot, factory reset - is encoded
as an inform response. Reboot and factory-reset responses are not yet
documented here.

## Device lifecycle: factory to managed

1. **Factory state.** Device has no controller configuration and knows only
   the default authkey `ba86f2bbe107c7c57eb5f2690775c712`. It discovers a
   controller via DHCP option 43, L2 discovery, the `unifi` hostname, or a
   manually issued `set-inform` URL, and starts informing with the default
   key.
2. **Pending.** The controller has no adopted record for the device MAC. It
   answers default-key informs with HTTP 404 until an admin approves
   adoption; the device keeps informing. See [05-adoption.md](05-adoption.md).
3. **Adopting.** Once adoption is approved, the controller answers the
   device's next default-key inform with `setparam` carrying a generated
   `mgmt_cfg`: a new random per-device authkey, `inform_url`, `stun_url`,
   `mgmt_url`, and a fresh random `cfgversion`.
4. **Managed.** The device re-informs encrypted with the new authkey, which
   completes adoption. From here on it authenticates with its per-device key
   and is managed through cfgversion-driven config pushes. See
   [06-config-push.md](06-config-push.md).
5. **Released.** Handing a device back is a `setparam` that restores the
   default authkey and the factory inform URL; the device then behaves as in
   step 1.

## What a compatible implementation must provide

Minimum viable controller, in dependency order:

1. A way for devices to learn the controller address: DHCP option 43 on the
   management network (simplest), and/or the L2 discovery responder on UDP
   10001.
2. `POST /inform` on TCP 8080 implementing the binary envelope, AES-CBC and
   AES-GCM decryption, the default authkey, and per-device authkeys.
3. The adoption state machine: honor default-key informs only for devices
   approved for adoption, answer with `setparam` + `mgmt_cfg` (new authkey,
   `inform_url`, `stun_url`, `cfgversion`), mark adopted on the next inform.
4. Routine management: cfgversion comparison, `noop` with `interval`, and
   `setparam` config pushes.
5. Optional: STUN on UDP 3478 for NATed devices and immediate-inform pokes.
6. Optional device-facing helpers: `/status`, `/ident` (used by adoption
   UIs). See [08-http-api.md](08-http-api.md).
