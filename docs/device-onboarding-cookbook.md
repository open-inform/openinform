# Device onboarding cookbook

Use this workflow to evaluate a new device that is already adopted by a
UniFi controller, collect evidence before changing its controller, and test
OpenInform without inventing a configuration profile.

The workflow has two different goals:

1. Verify basic lifecycle support: inform decoding, adoption with the existing
   key, stable management, and firmware upgrade.
2. Add configuration provisioning only when captured model-specific evidence
   and golden tests justify it.

A successful adoption or firmware upgrade does not prove that a model's
configuration is supported. For the profile and fixture process, see
[Adding support for a device model](device-support.md).

## 1. Prepare the test environment

Use a device and management network whose interruption is acceptable. Keep
physical or console recovery access and a known-good controller available.
Do not start with a production uplink.

- Record the exact device model, board revision, firmware version, and current
  controller version.
- Keep the existing controller running until OpenInform is healthy and the
  recovery procedure is understood.
- Use separate inform ports when both controllers run on one host. The
  examples below use UniFi on `8080` and OpenInform on `8081`.
- Disable competing discovery responders during a side-by-side evaluation.
- Restrict both controllers to trusted management networks. Do not expose the
  device-facing or plain-HTTP admin listeners to the internet.
- Back up the OpenInform application, configuration, and database before a
  candidate installation or upgrade.

The examples use documentation addresses only:

| Purpose | Example |
|---------|---------|
| Controller management address | `192.0.2.10` |
| Device management address | `192.0.2.16` |
| UniFi inform URL | `http://192.0.2.10:8080/inform` |
| OpenInform inform URL | `http://192.0.2.10:8081/inform` |

Replace them with addresses from the isolated test network. Never publish the
real addresses, host names, credentials, or device identifiers.

## 2. Collect evidence before adoption

### Inventory and configuration

Start with read-only controller inventory. Record at least:

| Field | Purpose |
|-------|---------|
| `model` | Board or firmware model code reported by the device |
| `model_display` | Human-readable model and preferred profile key |
| `version` | Firmware baseline before any upgrade |
| `fw_caps` and `hw_caps` | Capability evidence for the captured version |
| `cfgversion` | Current configuration marker used for a clean move |
| `inform_ip` and inform port | Current controller path and address family |
| Firmware platform and file metadata | Image compatibility and integrity |

Also collect the expected `system_cfg` and `mgmt_cfg` when the controller
exposes them. Diagnostics may provide `last_inform`,
`expected_system_cfg`, and `mgmt`, but their availability varies by controller
and device family. If diagnostics are incomplete, decode a normal controller
configuration response. When a non-baseline feature is needed, make one known,
reversible configuration change and capture the resulting delta.

Do not infer a configuration profile from a neighboring model or from a
successful inform exchange.

### Packet capture

Capture on the controller's device-management interface. Include both IPv4
and IPv6 until the live traffic establishes which address family the device
uses:

```sh
sudo tcpdump -i <management-interface> -s 0 -U \
  -w tests/fixtures/fixcaps/<bundle>/baseline.pcap \
  'host <device-ipv4> or host <device-ipv6>'
```

Collect a normal inform request and response. For a firmware investigation,
also capture the controller's upgrade response, device progress reports, HTTP
image request, disconnect, reboot, and first inform after reboot.

Keep captures and decoded payloads under the ignored
`tests/fixtures/fixcaps/` directory. Decrypt locally with the device's existing
key and OpenInform's `InformPayloadCodec`. Preserve the original protocol
version, flags, and authenticated header. In particular, do not assume that
all devices use the newest protocol version or the same encryption mode.

Protect the existing device key as a credential. Do not print it in logs,
place it in a command line, or include it in a fixture.

### Establish the baseline

Before moving the device, establish:

- The inform payload decodes with the existing key.
- The model identity fields are known and are not interchangeable with
  firmware `rawModel`.
- The expected configuration is either captured or explicitly marked unknown.
- The current firmware and its failure state are recorded.
- Any cached image matches the expected platform and a recorded hash.
- The original inform URL and recovery procedure are documented.

No public fixture is required for a basic lifecycle evaluation. Configuration
work requires the sanitized fixtures and tests in
[Adding support for a device model](device-support.md).

## 3. Run OpenInform beside the existing controller

Install and health-check OpenInform before moving a device.

For co-located migration, configure `UnifiNeighbor` with the existing
controller's loopback MongoDB and session API. Supply its administrator
credentials through protected deployment configuration, not a tracked file.
Keep OpenInform discovery disabled while another responder uses the same
discovery port.

Set `OpenInform:InformUrl` to the explicit address and port that the device
can reach. Verify:

- `GET /healthz/db` succeeds.
- The service remains up with a stable process ID.
- Startup logs contain no listener or migration errors.
- `GET /api/unifi-neighbor/devices` lists the device without exposing its
  authentication key.
- No active OpenInform upgrade is already running for the device.

Every `/api` request requires the OpenInform admin bearer key. The examples
below assume it is available in the shell as `OPENINFORM_ADMIN_KEY`.

## 4. Move with an explicit inform URL

Use the move endpoint rather than editing either controller's database:

```sh
DEVICE_MAC="02:00:00:00:00:01"

curl -X POST \
  -H "Authorization: Bearer $OPENINFORM_ADMIN_KEY" \
  -H "Content-Type: application/json" \
  -d '{"informUrl":"http://192.0.2.10:8081/inform"}' \
  "http://192.0.2.10:8081/api/unifi-neighbor/devices/$DEVICE_MAC/move"
```

Replace the example MAC with the test device's normalized address. An explicit
URL is recommended on a multi-homed controller and is required when the
automatic address selection would choose the wrong interface or address
family. IPv6 URL hosts must be bracketed.

The move seeds the current device key and `cfgversion`, then asks UniFi to
send a management `migrate` command. The existing key is preserved. On the
first valid inform, adoption can complete without another Adopt action or key
rotation.

Verify all of the following before scheduling other work:

- The move response reports that repointing succeeded.
- The device appears in `GET /api/devices` as `Adopted`.
- The device remains adopted across several inform intervals.
- Its model, display name, address, and firmware version match the baseline.
- No configuration profile was selected accidentally. An unknown model must
  be logged and skipped rather than receiving a guessed `system_cfg`.

Do not retry the move automatically after an error. Read the response,
controller logs, and captured management exchange first.

## 5. Stage a verified firmware image

Use only an image intended for the captured hardware platform. A locally
cached image from the existing controller is suitable when its platform and
integrity have been verified. Do not commit vendor firmware to OpenInform.

The operator-managed store layout is:

```text
<firmware-root>/firmware-catalog.json
<firmware-root>/<rawModel>/<version>/<fileName>
```

For example, the modem evaluated below uses this catalog shape:

```json
{
  "platforms": [
    {
      "rawModel": "UMBBE631",
      "models": ["U5GMAXO", "U5G-Max-Outdoor"],
      "versions": [
        {
          "version": "8.0.4.19980",
          "fileName": "firmware.bin",
          "sha256": "<verified-sha256>",
          "md5": "<expected-md5-when-available>",
          "notes": "Verified cached image for the isolated hardware test"
        }
      ]
    }
  ]
}
```

Record a verified SHA-256. When the existing controller supplies an MD5 for
the image, compare it as an additional compatibility check. The image must
exist at the exact catalog path before requesting an upgrade.

Check the download URL from the controller host, but do not mistake that for
device reachability:

```sh
curl -r 0-0 -D - -o /dev/null \
  http://192.0.2.10:8081/dl/firmware-cached/UMBBE631/8.0.4.19980/firmware.bin
```

The device must be able to reach the same address and port. A public internet
connection is not required when the image is already staged on a reachable
local controller.

## 6. Request and observe one upgrade

Confirm that the device is adopted and has no active upgrade, then request the
catalog version once:

```sh
curl -X POST \
  -H "Authorization: Bearer $OPENINFORM_ADMIN_KEY" \
  -H "Content-Type: application/json" \
  -d '{"version":"8.0.4.19980"}' \
  "http://192.0.2.10:8081/api/devices/$DEVICE_MAC/upgrade"
```

Observe progress read-only:

```sh
curl -H "Authorization: Bearer $OPENINFORM_ADMIN_KEY" \
  "http://192.0.2.10:8081/api/devices/$DEVICE_MAC/upgrade"
```

The normal lifecycle is `Requested`, `Downloading`, `Verifying`, `Writing`,
`Rebooting`, and `Done`. Not every device reports every intermediate state.
A timeout or an unexpected inform can produce `Failed` or `TimedOut`. Read
`failureReason` and the captured traffic before taking another action.

Completion requires all of these:

- The upgrade state is `Done` with no failure reason.
- The device has rebooted and informed again.
- The reported firmware equals the requested version.
- The device remains adopted across several more inform intervals.
- Required management and device functions still work.

Do not send repeated upgrade requests while the device is downloading,
writing, or rebooting.

## 7. Keep recovery separate from the success criteria

`POST /api/devices/{mac}/release` returns a device to a supplied inform URL by
restoring the factory inform key. The original controller then sees a pending
device that must be adopted again. This is not a preserve-key move-back.

A release can be delivered only when the device still informs OpenInform. Keep
physical or console recovery available for a device that cannot inform. See
[Controller migration](neighbor-migration.md) for the release contract.

Do not describe recovery as tested unless it was actually exercised.

## 8. Worked result: U5G Max Outdoor

On 2026-12-08, this workflow was applied to one U5G Max Outdoor on an isolated
management network. The device baseline was:

| Item | Observed value |
|------|----------------|
| Inform `model` | `U5GMAXO` |
| Inform `model_display` | `U5G-Max-Outdoor` |
| Firmware `rawModel` | `UMBBE631` |
| Device architecture | `armv7l` |
| Existing controller | UniFi Network 10.6.106 |
| Starting firmware | `7.3.34.18233` |
| Target firmware | `8.0.4.19980` |

The results were:

| Capability | Result | Evidence |
|------------|--------|----------|
| Pre-adoption inform decoding | Passed | Existing-key decode of the device's protocol-version 0 inform |
| Move with the existing key | Passed | Explicit management-IPv4 repoint followed by completed adoption |
| Configuration provisioning | Not attempted on hardware | A simulation-only profile was added later; no official transition capture or hardware validation exists |
| Cached firmware delivery | Passed | Device accepted the locally staged image over management IPv4 |
| Firmware write and reboot | Passed | Device reached `Writing`, rebooted, and informed again |
| Final firmware | Passed | Device reported `8.0.4.19980`; upgrade state became `Done` |
| Modem configuration and router management | Simulation only | Controller-side mode and lease-event tests pass; no real mode transition or router event was exercised |

Before this test, UniFi Network 10.6.106 repeatedly failed to upgrade this
modem and reported `FirmwareDownloadFailed` with `curl_rc=7` and
`http_rc=000`. OpenInform staged the same verified cached image, used an
explicit device-reachable IPv4 URL, and completed the download, write,
reboot, and final inform successfully.

This is a single hardware result. It demonstrates that a local cached image
can succeed without public internet access on this management network. It
does not establish the cause of every UniFi upgrade failure or guarantee
compatibility with another modem, firmware, or network.

The raw capture and decoded modem configuration contain sensitive operational
fields. They are not public fixtures. Publish only reviewed, sanitized samples
that are needed for a specific parser or configuration test.

## 9. Report the result for the next agent

A useful handoff or contribution includes:

- Exact `model`, `model_display`, `rawModel`, board revision, and architecture.
- Starting and final firmware versions and the existing controller version.
- Which protocol version and encryption mode were observed.
- Whether existing-key adoption completed and remained stable.
- Whether configuration was captured, generated, tested, or deliberately
  left unsupported.
- Firmware image source and verified hashes, without proprietary image data
  in the report.
- Upgrade states observed and the final device-reported version.
- Recovery method and whether it was actually tested.
- Unsupported behavior and remaining unknowns.
- Links to reviewed public tests and documentation, never private captures,
  credentials, real keys, customer names, or private network identifiers.
