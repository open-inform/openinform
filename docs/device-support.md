# Adding support for a device model

OpenInform provisions a model only when a captured profile exists. An unknown
model is logged and skipped rather than receiving a guessed `system_cfg`.
This guide covers the path from sanitized samples to a reviewed model profile,
golden tests, simulator checks, and firmware metadata.

For the hardware-validated sequence that starts with an existing controller,
captures evidence before adoption, and verifies migration and firmware, see the
[device onboarding cookbook](device-onboarding-cookbook.md). Use both guides
when adding configuration support: the cookbook establishes the hardware
baseline, and this guide turns reviewed evidence into a safe model profile.
For the simulation-only U5G mobile handoff profile and its remaining hardware
acceptance work, see [U5G Primary Internet passthrough](u5g-passthrough.md).
The downstream lease-delivery contract is in [Uplink lease events](uplink-events.md).

## Supported catalog

`DeviceModelProfile` is the source of truth for the live catalog. Every entry
below has a captured or explicitly marked simulated profile, golden tests, and
no guessed configuration for unknown models. The evidence column distinguishes
physical-hardware lifecycle verification from capture-only or simulation
evidence.

| Model family | Lookup keys in `DeviceModelProfile` | Emitter | Verification status |
| --- | --- | --- | --- |
| USW-Aggregation | `USW-Aggregation` | `SwitchFastapply` | Captured profile, golden and multi-VLAN tests |
| USW Pro Max 24 | `USW-Pro-Max-24`, `USPM24` | `SwitchFastapply` | Original profile plus current board-code profile and goldens; current board profile not yet apply-tested on hardware |
| USW Pro Max 16 | `USW-Pro-Max-16`, `USPM16` | `SwitchFastapply` | Forward adoption, configuration acknowledgement, and key-preserving return to UniFi verified on hardware |
| USW Pro Max 48 | `USW-Pro-Max-48`, `USPM48` | `SwitchLegacy` | Captured profile and goldens; live apply pending |
| USW Pro Aggregation | `USW-Pro-Aggregation`, `USAGGPRO` | `SwitchLegacy` | Captured profile and goldens; live apply and rollback on this model still pending |
| USW Enterprise 24 PoE | `USW-Enterprise-24-PoE`, `US624P` | `SwitchLegacy` | Captured profile and goldens; live apply and rollback on this model still pending |
| Switch flex board profile | `USWED36` | `SwitchFastapply` with per-port VLAN in system_cfg | Captured profile and goldens; live apply pending |
| ECS aggregation | `ECSAGG`, `USWF066` | `SwitchLegacy` | Captured profile and goldens; live apply pending |
| Enterprise XG board profile | `USXG24` | `SwitchLegacy` | Captured profile and mirror/port goldens; live apply pending |
| U7 Pro XG / U7 Pro XG-B | `U7-Pro-XG`, `U7-Pro-XG-B` | `AccessPoint` | Captured AP profiles and goldens |
| U7 Pro | `U7PRO`, `U7-Pro` | `AccessPoint` | Typed per-device profile (requires encrypted `apMigrationProfile` on migration import); forward apply, config ack, key preservation, and independent rollback recovery verified on hardware; full automated runner rerun pending |
| USW Flex 2.5G 8 PoE | `USM25G8P` | `SwitchFastapply` | Separate PoE profile with golden tests |
| USW Flex 2.5G 8 | `USM25G8` | `SwitchFastapply` | Separate non-PoE profile; never receives `switch.port.N.poe` lines |
| U5G Max Outdoor | `U5G-Max-Outdoor`, `U5GMAXO` | `MobileBroadband` | Simulation-only uplink profile; per-box v2 lease and rollback event handling tested in integration tests; live passthrough not yet validated |

Port intent beyond basic VLAN membership is preserved and rendered where the
model profile supports it: tagged and excluded VLAN lists, PoE mode, port
enable and speed/duplex/autonegotiation, port isolation, keepalive, STP port
mode, LLDP-MED, port security, operating mode, mirror destination port, and
per-device etherlight network colors. See
[UniFi neighbor migration](neighbor-migration.md) for key-preserving forward
and return migration behavior.

## What to collect

Collect the smallest samples that answer these questions:

- An inform request from the device, including `model`, `model_display`,
  `version`, `fw_caps`, `hw_caps`, port or radio inventory, and `cfgversion`.
- The controller's expected baseline `system_cfg` and `mgmt_cfg` for that
  exact model and firmware.
- Diagnostics containing `last_inform`, `expected_system_cfg`, and `mgmt` when
  the controller version exposes them.
- A second configuration when the feature being added is not in the baseline,
  such as a VLAN port override, a static management address, PoE, or an SSID
  on each radio band.
- Firmware family and image metadata from the vendor's catalog or a verified
  image source. Do not infer this from the marketing model alone.

The field schema and capture method are in
[protocol/11-system-cfg.md](protocol/11-system-cfg.md). The diagnostics
endpoint is controller-version-specific and requires an authorized admin
session. OpenInform's public tests do not need access to that controller.

## Identity fields are not interchangeable

| Field | Where it comes from | How OpenInform uses it |
|-------|---------------------|------------------------|
| `model` | Inform payload | Board or firmware model code; fallback provisioning lookup |
| `model_display` | Inform payload | Preferred key in `DeviceModelProfile` |
| `rawModel` | Firmware platform metadata, not normally the inform | Firmware store path and catalog platform |
| `fw_caps` | Inform payload | Firmware capability evidence for the captured version |
| `hw_caps` | Inform payload | Hardware capability evidence, not a model identifier |

Record all five values in the fixture review. `fw_caps` can change between
firmware versions on the same model, and equal capability masks do not prove
that two models accept the same configuration. Do not key the profile catalog
on either mask.

`SystemCfgBuilder` looks up `ModelDisplay` first and `Model` second. Add an
alias only when captures establish that both strings represent the same
hardware and line set. In particular, do not alias PoE and non-PoE variants:
extra `switch.port.N.poe` lines are not harmless on an uncaptured variant.

## 1. Sanitize before anything enters git

Keep raw captures, admin credentials, controller cookies, authkeys, wireless
passphrases, private names, and private mapping files under the ignored
`tests/fixtures/fixcaps/` directory. Never copy raw material into the tracked
example directories.

The public examples show the complete manifest and mapping format. Read
[../tests/fixtures/README.md](../tests/fixtures/README.md) before creating a
new bundle. The generator scrubs known secrets, replaces configured literals,
maps identifiers deterministically, and fails on unmapped MACs or ordinary
IPv4 addresses. Review every output manually as well; no key list can
recognize every secret in an unfamiliar controller version.

Use documentation addresses from `192.0.2.0/24`, `198.51.100.0/24`, and
`203.0.113.0/24` and locally administered unicast MACs. Keep mappings stable
so related fixtures remain comparable. Preserve device field structure and
configuration line order; do not replace an unfamiliar payload with an
invented minimal one when its purpose is a golden test.

To add a fully synthetic pipeline example, extend the appropriate tracked
bundle under `tests/fixtures/examples/`, add explicit mappings, and regenerate
its expected output. Synthetic examples test tooling. A model support change
still needs sanitized samples derived from the actual model.

## 2. Add the golden fixtures

For a local raw bundle, generate into an ignored review directory first:

```sh
python3 tests/fixtures/build_fixtures.py \
  --captures tests/fixtures/fixcaps/<bundle> \
  --output tests/fixtures/fixcaps/review
```

The other two builders accept the same options and select their own default
example bundle. After reviewing the output, place only the sanitized JSON in
`tests/fixtures/` using the established names:

- `inform-<model-or-variant>.json`
- `setparam-<model-or-variant>-baseline.json`
- `setparam-<model-or-variant>-<scenario>.json` when more than baseline is
  needed
- `diagnostics-<model-or-variant>.json` when the complete document explains a
  parser or provisioning decision

Include `_capture` provenance that describes the controller version and
scenario without naming a customer or exposing an address. Mark synthetic
DeviceSim output as synthetic; do not present it as a hardware capture.

## 3. Add or update the model profile

Edit `src/OpenInform.Core/Config/DeviceModelProfile.cs`:

1. Key the entry by the captured `model_display`, with a `model` alias only
   when justified by the samples.
2. Choose `SwitchFastapply`, `SwitchLegacy`, `AccessPoint`, or
   `MobileBroadband` from observed behavior. `SwitchLegacy` emits per-port VLAN
   membership in system_cfg and requires an exact captured baseline; the
   `fastapply-bg` capability alone does not select an emitter. `MobileBroadband`
   remains simulation-only until its official provisioning exchange is captured
   and the hardware checklist passes.
3. Transcribe the complete ordered port layout and per-port PoE flags.
4. For an AP, capture each radio's index, PHY and device names, antenna gain,
   IEEE mode, band, and radio-specific lines.
5. Set `Etherlight`, `Rps`, `Lcm`, `SwitchAclComment`, `Esp32Classic`,
   `SwitchQos`, `SwitchDot1x`, `FastapplyPortVlanInSystemCfg`, `Hostname`,
   `LcmOrientation`, `SshdComment`, `SshIfname`, and `UplinkIfname` only from
   captured evidence. When two devices of one model have different etherlight
   colors, retain the common model profile and save the colors as per-device
   intent instead of choosing one device's values as the model default.
6. Update `SystemCfgBuilder` only when the new line set requires it. Preserve
   ordering and mark captured-not-derived behavior instead of guessing.

The fixture references above each catalog entry tell the next maintainer
which evidence supports that profile. Keep those paths relative to the
repository root.

## 4. Add golden and negative tests

Extend `tests/OpenInform.Core.Tests/SystemCfgBuilderGoldenTests.cs` following
the existing tests. Compare the complete `system_cfg` line list in order and
assert whether a separate `SwitchportCfg` is expected. Supply sentinel values
for secrets; the comparison checks scrubbed values by key and rejects empty
values.

Also cover:

- Both `model` and `model_display` lookup when both are used.
- Every hardware variant separately, especially PoE versus non-PoE.
- Radio-specific AP lines and VAP indexing for each band.
- Unsupported security modes and unknown models returning or throwing the
  intended result rather than emitting a partial configuration.
- Any new inform fields in the appropriate codec or server tests.

Run the fixture checks and full solution tests:

```sh
python3 -m unittest discover -s tests/fixtures -p 'test_*.py'
python3 tests/fixtures/build_fixtures.py --check
python3 tests/fixtures/build_unifi24_fixtures.py --check
python3 tests/fixtures/build_unifi200_fixtures.py --check
python3 tests/fixtures/remap_identifiers.py --check
dotnet test OpenInform.sln
```

## 5. Exercise the DeviceSim lifecycle

`tools/OpenInform.DeviceSim` drives adoption, key rotation, initial provision,
acknowledgement, re-provision, and, when a catalog image exists, a firmware
upgrade against a running local server. Its current device definition is a
synthetic USW-Aggregation. For a new model, update the simulator's inform
model fields and expected port or radio behavior in a separate reviewed
change; do not claim coverage without doing that.

Start OpenInform locally, then run:

```sh
dotnet run --project tools/OpenInform.DeviceSim -- \
  http://localhost:8080 tests/fixtures/fixcaps/devicesim
```

The optional capture directory receives decrypted requests and responses,
including newly minted keys. Keep it under `fixcaps/` or outside the
repository, review it like any other raw capture, and never commit it
unscrubbed. A simulator proves controller behavior, not hardware acceptance
of the generated line set.

## 6. Add firmware metadata when upgrades are supported

The store root is selected by `Firmware:Root`. Its layout is:

```text
<firmware-root>/firmware-catalog.json
<firmware-root>/<rawModel>/<version>/<fileName>
```

Catalog JSON uses camel-case property names:

```json
{
  "platforms": [
    {
      "rawModel": "EXAMPLE1",
      "models": ["Example-Model", "EXMPL"],
      "versions": [
        {
          "version": "1.2.3.456",
          "fileName": "example-1.2.3.456.bin",
          "sha256": "<64-lowercase-hex-sha256>",
          "md5": null,
          "notes": "Verified image source and hardware variants"
        }
      ]
    }
  ]
}
```

`models` contains both the inform `model_display` and board `model` strings
that accept this platform's image. The image's `rawModel` comes from the
platform entry and need not be repeated in each version. `sha256` and `md5`
are optional in the parser, but a verified SHA-256 should be recorded for a
new image. The file must exist at the exact catalog path before an upgrade
can be requested.

Do not commit vendor firmware images unless their redistribution terms and
repository policy explicitly allow it. The catalog and image are operator
deployment data, not test fixtures.

## 7. Validate on hardware safely

Use a spare device on an isolated test network with physical access and a
documented factory-reset path. Keep a known-good controller available for
recovery. Do not test a first profile on a production switch or an uplink
you cannot afford to lose.

- Confirm the exact model, hardware revision, and firmware before the first
  provision.
- Start with manual adoption and a baseline configuration. Disable automatic
  firmware upgrades.
- Inspect the generated `system_cfg` against the sanitized golden fixture
  before allowing the push.
- Verify management connectivity, every port or radio changed, PoE behavior,
  VLAN membership, and recovery after reboot.
- Import firmware only for the verified `rawModel` and model list. Confirm
  its hash and test download, write, reboot, and configuration survival on
  the same spare device.
- Record unsupported fields and uncertain behavior in the model document or
  protocol notes. Do not infer a missing line's safety from a similar model.

A successful DeviceSim run and passing golden tests are prerequisites, not a
substitute for this hardware check.
