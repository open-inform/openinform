# 05 - Adoption

Adoption turns a factory-default device (which knows only the default
authkey) into a managed device with a per-device authkey and a
controller-assigned inform URL. It is driven entirely by inform exchanges.

## Sequence

```
factory device informs with the default key
        |
        v
controller: unknown device -> record as pending, answer HTTP 404
        |  (device keeps informing)
        v
admin approves adoption (or auto-adopt is on)
        |
        v
next default-key inform -> answer setparam + mgmt_cfg
  (new authkey, inform_url, stun_url, mgmt_url, fresh cfgversion)
        |
        v
device informs encrypted with the NEW key -> adopted
        |
        v
routine inform loop (see 06-config-push.md)
```

Approving adoption sends nothing to the device; it completes on the
device's next inform. This project keeps an approval window and returns the
device to pending if no inform arrives within it.

## mgmt_cfg

`mgmt_cfg` is a **newline-separated `key=value` string**, not a JSON
object. Keys seen in captures from real controllers:

| Key | Example | Meaning |
|-----|---------|---------|
| `capability` | `notif,notif-assoc-stat,fastapply-bg` | features the controller may use with this device |
| `selfrun_guest_mode` | `pass` | guest policy when the controller is unreachable |
| `cfgversion` | 16 hex chars | the configuration cookie (see 06-config-push.md) |
| `led_enabled` | `true` | LED state |
| `stun_url` | `stun://192.0.2.1:3478/` | STUN endpoint (see 07-stun.md) |
| `mgmt_url` | `https://192.0.2.1:8443/manage/site/default` | web management URL |
| `authkey` | 32 hex chars | the new per-device key; sent when it changes |
| `inform_url` | `http://192.0.2.1:8080/inform` | where the device must inform from now on |
| `use_aes_gcm` | `true` | asks the device to encrypt informs with AES-GCM |
| `report_crash` | `true` | crash upload consent |

Choose `inform_url` with care: it must be an address the device can reach.
On a device network without a gateway or DNS, that means the controller's
own address on that network.

## Completion and late acknowledgement

The first inform encrypted with the new key completes adoption. From then
on the device reports the applied `cfgversion` in each inform. Real devices
often report the new value one or two informs late; the controller must
not treat that lag as a mismatch and mint yet another `cfgversion`, or it
will answer every inform with a new `setparam` and the device never
settles.

## Error codes and their operational meaning

| HTTP status | Meaning | Action |
|-------------|---------|--------|
| 404 | Device unknown or adoption not approved yet | Approve adoption; the device keeps retrying |
| 400 | Decryption failed: the device uses a key the controller does not have | Restore the key on the controller, or factory-reset the device |

## Releasing a device

To hand a device back, answer an inform with a `setparam` whose `mgmt_cfg`
sets `authkey` to the default key and `inform_url` to
`http://unifi:8080/inform`. The device then informs as a factory device
again, and its record can be deleted once it does.

## Auto-adopt

Nothing in the protocol requires a human click: an approval is controller
state. A controller can approve every pending device automatically. This
project offers that as an opt-in setting, off by default.
