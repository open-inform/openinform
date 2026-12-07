# 06 - Routine Management: noop, setparam, cfgversion

After adoption, all management happens inside the inform loop: the device
POSTs its status, the controller answers with one JSON object whose
`"_type"` field names the response.

## noop

```json
{"_type":"noop","interval":N}
```

Nothing to do; inform again in N seconds. `interval` is the controller's
load knob: raising it reduces inform traffic, lowering it makes devices
more responsive.

## setparam (config push)

A `setparam` response carries a new `cfgversion` plus the configuration the
device must apply:

| Field | Contents |
|-------|----------|
| `cfgversion` | fresh random 16-hex string identifying this configuration |
| `system_cfg` | the full device configuration (see [11-system-cfg.md](11-system-cfg.md)) |
| `mgmt_cfg` | management settings (see [05-adoption.md](05-adoption.md)) |

## cfgversion: the whole synchronization mechanism

Device and controller stay in sync through one string:

- The controller generates a new random 16-hex `cfgversion` whenever it
  changes anything the device must apply.
- The device reports its currently applied `cfgversion` in every inform.
- On each inform the controller compares reported against expected:
  - **Mismatch**: answer `setparam` with the full configuration.
  - **Match**: answer `noop`.

There is no diffing and no ordering: `cfgversion` is an opaque cookie. A
compatible controller can keep `(expected_cfgversion, config)` per device,
generate a new random value on every change, and let the inform loop
converge.

Two rules learned on real hardware:

- **Do not mint while a push is in flight.** Devices report the new
  `cfgversion` one or two informs after receiving it. Re-minting on every
  mismatch during that window turns into a `setparam` on every inform.
- **Validate before pushing.** A `system_cfg` the device cannot apply can
  leave it unreachable until a factory reset. Build pushes from per-model
  profiles derived from captured real configurations.

## Port VLAN membership

On current switch generations, per-port VLAN membership is not part of
`system_cfg`: the controller delivers it in a separate `switchport`
section, applied without a reboot (the `fastapply-bg` capability in
`mgmt_cfg`). See [11-system-cfg.md](11-system-cfg.md).

## Firmware upgrades

An `upgrade` response carries a firmware `version` and a download `url`;
progress comes back inside later informs. See
[../firmware-upgrades.md](../firmware-upgrades.md).
