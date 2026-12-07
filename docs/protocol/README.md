# UniFi Device-Controller Protocol

Documentation for engineers implementing a controller that UniFi switches
and access points can be managed by (the server side the devices talk to).

The protocol research uses network traffic observed between devices and
controllers, controller-generated diagnostic outputs, interoperability
testing against real hardware, and AI-assisted analysis. Anything not
established by those observations is marked **not established** rather than
guessed. Captured examples are in `tests/fixtures/`, with real identifiers
replaced and secrets scrubbed.

## Summary

Devices find a controller through DHCP option 43, L2 discovery on UDP
10001, the DNS name `unifi`, or an inform URL set by hand. They then POST a
periodic "inform" to TCP 8080 at `/inform`: a 40-byte binary header (magic
"TNBU", device MAC, flags, 16-byte IV, payload length) followed by
zlib-compressed JSON encrypted with AES-128 in CBC or GCM mode. Factory
devices use the well-known default key and receive a per-device key during
adoption, inside a `setparam` response whose `mgmt_cfg` also sets the
inform URL and a fresh `cfgversion`. Routine management is pull-based: the
controller compares the device's reported `cfgversion` with the expected
one and answers either `noop` or a full `setparam` configuration push.

## Chapters

| File | Topic |
|------|-------|
| [01-overview.md](01-overview.md) | Architecture, channels, device lifecycle from factory to managed |
| [02-discovery.md](02-discovery.md) | DHCP option 43, UDP 10001 discovery, set-inform, DNS |
| [03-inform-envelope.md](03-inform-envelope.md) | The binary inform envelope: header, flags, payload, responses, HTTP status |
| [04-encryption.md](04-encryption.md) | Authkeys, the default key, AES-CBC vs AES-GCM, key rotation, moving devices |
| [05-adoption.md](05-adoption.md) | Adoption sequence, `mgmt_cfg`, late acknowledgement, release, auto-adopt |
| [06-config-push.md](06-config-push.md) | `noop` vs `setparam`, the `cfgversion` mechanism, rules learned on hardware |
| [07-stun.md](07-stun.md) | STUN (not implemented) |
| [08-http-api.md](08-http-api.md) | Device-facing HTTP endpoints this project serves |
| [11-system-cfg.md](11-system-cfg.md) | `system_cfg` and `mgmt_cfg` field schema from live captures |

Chapter numbers 09 and 10 are intentionally unused. Firmware upgrades are
covered in [../firmware-upgrades.md](../firmware-upgrades.md). For the complete
capture, profile, golden-test, simulator, and hardware-validation workflow,
see [../device-support.md](../device-support.md).
