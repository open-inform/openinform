# Firmware upgrades for managed switches (plan)

Status: sections 1-5 implemented (d9ac361) and PROVEN on real hardware
2026-09-21: the island Flex (02:00:00:00:25:08, USM25G8) was key-import
adopted onto an OpenInform development instance (203.0.113.153:8081) and
reflashed to the same 2.1.8.971 image it already ran - full cycle
Requested -> Downloading -> Writing -> Done in 100 s, config and adoption
survived (manual trigger only, policy (a)). Two live-fire fixes landed that
day: same-version completion requires the Writing state (fb033ef) and
cfgversion re-minting stops while a provision ack is in flight (b919ff5).
Remaining: firmware
import tooling, adoption-time auto-upgrade (policy (b), opt-in),
scheduling (c).

Scope: how OpenInform (our controller) will deliver firmware upgrades to adopted
UniFi switches. Everything in the "mechanism" section is grounded in
observed wire traffic, chiefly a live upgrade captured on 2026-09-21
(USW-Flex-2.5G-8, 02:00:00:00:25:08, 2.1.5.958 -> 2.1.8.971, official
controller on 203.0.113.153; fixtures inform-usm25g8-nonp.json /
setparam-usm25g8-nonp-baseline.json).

## Observed live sequence (2026-09-21)

1. Right after adoption the controller decided the device was below target
   (`will be upgraded to version: unknown, external: [true]` in server.log -
   "unknown" because the controller has no route to the ui.com manifest).
2. First attempt failed: the device reported
   `up_type=UpgradeError, reason=FirmwareDownloadFailed, curl_rc=28674` -
   the URL it was given was not reachable from the gateway-less island.
3. The controller retried with the firmware it already had cached
   (`cached firmware '2.1.8.971' is ready`). The device downloaded
   `GET /dl/firmware-cached/USWED36/2.1.8.971/69d4-USWED36-2.1.8-...-.bin`
   from the island address 198.51.100.1:8080 (the same HTTP server that serves
   /inform) in ~39 s (access.log).
4. Progress notifications arrived embedded in ordinary informs
   (`inform_as_notif`): `FWDownloading`, then `FWCheckOK`.
5. The device wrote the image, rebooted (trace notif, base64 payload:
   `{"namespace":"unifi:network:firmware:event","type":"booted",
   "reboot_reason":"fwupgrade"}`), and resumed informing as version 2.1.8.971
   with adoption and config intact (same cfgversion 924b1180760c0a1c, no
   re-adoption, no re-provision needed).

## Wire mechanism (observed)

Trigger (controller -> device):

- The controller answers an inform with a response of type `upgrade`
  carrying two fields:
  - `version` - target firmware version string (e.g. `2.1.8.971`)
  - `url` - where the device fetches the image

Serving (device -> controller):

- `/dl/firmware-cached/<rawModel>/<version>/<file>.bin` is served by the
  same HTTP server as /inform.
- Consequence: if the URL host is the inform host (the address the device
  already talks to), downloads work on gateway-less management islands.
  The real controller's first (failed) attempt used a URL the island device
  could not reach; the retry used the inform-reachable one.

Progress (device -> controller), embedded in informs
(`inform_as_notif=true`, `notif_reason="event"`):

- `up_type=UpgradeReady, up_stage=FWDownloading` - download started
- `up_type=UpgradeReady, up_stage=FWCheckOK` - image verified by the device,
  write begins
- `up_type=UpgradeError, reason=...` - failure; `FirmwareDownloadFailed`
  was captured, with `curl_rc`/`http_rc`. Any other reason string is
  recorded verbatim and treated as a failure.
- Completion has no explicit "done" notif: the device reboots and the next
  inform reports the new `version`. A trace notif
  (`reboot_reason":"fwupgrade"`) precedes the reboot.

Notes that matter for us:

- The upgrade response obeys the same protocol rules as setparam responses:
  the response header must echo the request's protocol version, and ESP32
  devices keep alternating CBC/GCM framing during the whole process.
- Firmware verification (signature/hash) is done by the device (FWCheckOK);
  the controller does not appear to send a separate checksum on this path.

## What our controller must implement

### 1. Firmware store

- Directory layout mirroring the serving contract:
  `<firmware-root>/<rawModel>/<version>/<file>.bin` (rawModel is the
  platform family string the device reports, e.g. `USWED36` - NOT the model
  string `USM25G8`).
- A small catalog (JSON, operator-managed) mapping rawModel -> { version,
  file, size, sha256, notes }. No silent internet dependency: operators
  import images explicitly after obtaining them under terms that permit
  their intended use.
- Serving: extend our inform HTTP server with
  `GET /dl/firmware-cached/{rawModel}/{version}/{file}` reading from the
  store. Plain HTTP is what the device used here.

### 2. Upgrade trigger and state machine

Per-device states: `idle -> requested -> downloading -> verifying ->
rebooting -> confirming -> done | failed(reason)`.

- `requested`: operator action (API/UI) or adoption-time policy (below).
  The next inform gets the `upgrade` response with `version` + `url`.
- `url` is built from the device's own inform URL host. Never from the
  controller's primary address - that is exactly the failure the official
  controller hit on the island (curl_rc=28674).
- `downloading` / `verifying`: entered on the corresponding
  inform_as_notif stages; each stage arms a timeout.
- `rebooting`: after FWCheckOK, wait for informs to stop and resume.
- `confirming`: first inform with `version` == target -> `done`.
  cfgversion is expected to survive the upgrade (observed); if the device
  comes back with a drifted cfgversion, normal provisioning handles it.
- `failed`: any UpgradeError reason; record curl_rc/http_rc for download
  failures. Retry is a new operator decision, not an automatic loop.

### 3. Trigger policy (decision for the human)

- (a) Manual per-device (recommended first): an API endpoint and a GUI
  button; nothing automatic.
- (b) Adoption-time auto-upgrade to the catalog target when the device is
  below it - this is what the neighbor controller does and what upgraded
  our Flex. Convenient but surprising; keep it opt-in per site.
- (c) Scheduled/rolling upgrades across a site: needs concurrency limits
  (one device at a time per site is the safe default) and a maintenance
  window concept we do not have yet. Defer.

### 4. inform_as_notif parsing

The inform handler currently ignores `inform_as_notif` payloads. Teach it to
extract `notif_reason`/`notif_payload` and route `event` payloads with
`up_type` to the upgrade state machine (and log the rest, e.g.
`cmd-provision`, `trace` - the trace payloads are base64 JSON and worth
decoding into the device log).

### 5. Safety rails

- Pre-checks before sending the trigger: device adopted, last provision
  acked (cfgversion in sync), inform cadence healthy.
- One active upgrade per site at a time (configurable).
- Every state transition logged with timestamps; the device page shows the
  current stage and the last error verbatim.
- Upgrades can strand a device the same way the 2026-09-21 config push did
  (dark, needs physical factory reset). That risk is operator-accepted per
  click under policy (a); it is the main reason (b) stays opt-in.

## Tests

- Unit: upgrade response encoding (version echo, GCM/CBC), URL builder
  (island host), notif parsing (fixtures from the 2026-09-21 capture:
  FWDownloading, FWCheckOK, UpgradeError, trace/booted).
- DeviceSim: script the full sequence (inform -> upgrade response -> GET
  against the firmware store -> notif stages -> reboot -> inform with new
  version) so the state machine is covered end-to-end without hardware.
- Hardware: repeat the live test on the island Flex once implemented;
  verify against the 2026-09-21 official-controller timings (download ~39 s
  for ~11 MB, whole cycle a few minutes).

## Open questions

- Firmware provenance: whether an offline manifest can be produced for each
  rawModel/version. Operators remain responsible for obtaining images and
  verifying their integrity and permitted use before importing them.
- Whether any models require HTTPS for the image URL (every device
  observed so far fetched over plain HTTP).
- Dual-image / automatic rollback behavior on ESP32 vs MIPS platforms is
  unknown; assume none until observed.
- Downgrades: untested, no evidence either way.
