# USW Flex 2.5G 8 and USW Flex 2.5G 8 PoE

## Evidence

This note uses device inform payloads, switch configuration messages, and
controller diagnostic output. Device identifiers in the referenced fixtures
are pseudonyms.

## Observed identity

The captured device reports:

| Field | Observed value |
|---|---|
| `model` and `model_display` | `USM25G8P` |
| `hostname` | `USW-Flex-2.5G-8-PoE` |
| `version` | `2.1.8.971` |
| `bootrom_version` | `2.1.0` |
| `board_rev` | `18` |
| `fw_caps` | `1090521088` |
| `hw_caps` | `0` |

The public device-support documentation also uses the product names USW Flex
2.5G 8 and USW Flex 2.5G 8 PoE. The model string from the inform payload is
the value used for protocol and fixture matching.

## Protocol observations

- Inform captures are available for both AES-CBC and AES-GCM encryption.
- The captured management configuration includes `use_aes_gcm=true`.
- The inform payload includes interface, port, LLDP, and PoE state.
- The baseline configuration contains ten numbered port entries.
- Ports 1 through 8 have `switch.port.<n>.poe=auto`; ports 9 and 10 do not
  have that setting in the baseline capture.
- The configuration evidence covers VLAN assignment, RSTP, jumbo-frame
  settings, per-port operating mode, and port names.

These observations describe the referenced captures. They do not establish
behavior for other firmware versions or hardware revisions.

## Scope

The protocol evidence does not establish the bootloader layout, partition
selection, firmware image format, recovery process, or internal software
services. Those topics are outside this document.

## Public evidence

- [Inform payload](../../tests/fixtures/inform-usw-flex-2-5g-8.json)
- [Baseline configuration](../../tests/fixtures/setparam-usw-flex-2-5g-8-baseline.json)
- [AES-CBC inform packet](../../tests/fixtures/inform-esp32-usw-flex-2-5g-8.bin)
- [AES-GCM inform packet](../../tests/fixtures/inform-esp32-usw-flex-2-5g-8-gcm.bin)
- [Fixture handling and privacy rules](../../tests/fixtures/README.md)

The `tests/fixtures/examples/` directory also contains generated synthetic
examples for deterministic pipeline testing. Those examples are not evidence
of an additional device observation.

Ubiquiti and UniFi are trademarks of Ubiquiti Inc. OpenInform is an
independent project and is not affiliated with, endorsed by, or sponsored by
Ubiquiti.
