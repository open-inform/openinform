# 03 - The Inform Envelope (Binary Wire Format)

Every management exchange between device and controller is an HTTP POST to
`/inform` whose body is a fixed 40-byte binary header followed by a payload
that is AES-encrypted and compressed with zlib or Snappy. Responses use the
same envelope.

## Header layout (all integers big-endian)

| Offset | Size | Field | Notes |
|--------|------|-------|-------|
| 0 | 4 | magic | bytes `54 4E 42 55` = ASCII "TNBU" |
| 4 | 4 | version | `1` on most devices; ESP32-based switches send `0` |
| 8 | 6 | hwaddr | device MAC; selects the device record and its authkey |
| 14 | 2 | flags | bit field, see below |
| 16 | 16 | iv | AES IV / GCM nonce, random per message |
| 32 | 4 | dataversion | `1` |
| 36 | 4 | datalen | payload length; must fit in the body |
| 40 | N | payload | encrypted, compressed JSON |

Accept both header versions and keep the received value: in GCM mode the
header is the cipher's additional authenticated data, so the exact bytes
matter (see [04-encryption.md](04-encryption.md)).

## Flags (16-bit, offset 14)

| Mask | Meaning |
|------|---------|
| 0x0001 | payload is AES-encrypted |
| 0x0002 | payload is zlib-compressed |
| 0x0004 | payload is Snappy block-compressed (`org.xerial.snappy.Snappy` format) |
| 0x0008 | AES-GCM (only with 0x0001; otherwise AES-CBC) |

Flag values captured from real devices include `0x0003` (CBC + zlib) and
`0x000B` (GCM + zlib), and switch firmware `7.6.x` also compresses inform
payloads with Snappy (setting `0x0004` alongside the encryption flags). ESP32-based switches
alternate encryption modes from one inform to the next. Zlib and Snappy
flags are mutually exclusive; setting both is rejected with HTTP 400.

## Payload processing

1. Decrypt with the selected authkey and the header IV.
2. Decompress: zlib inflate for `0x0002` or Snappy block decompression for
   `0x0004` (via Snappier, wire-compatible with xerial `Snappy.uncompress`).
3. Parse the result as JSON.

This project caps the decompressed size at 10 MB for informs that used the
default key, so an unadopted device cannot exhaust memory.

The inform payload is an extensible JSON object. The fields the state
machine needs (`mac`, `model`, `version`, `ip`, `cfgversion`, `uptime`)
are covered in [05-adoption.md](05-adoption.md) and
[06-config-push.md](06-config-push.md). Full captured payloads are in
`tests/fixtures/inform-*.json`.

## Response encoding

- The response is JSON, encrypted with the **same key and mode** as the
  request, with a fresh random IV, in a full 40-byte header with
  `Content-Type: application/x-binary`.
- The response header must **echo the request's version** field. Devices
  that send version 0 silently ignore responses carrying version 1 (the
  device keeps informing but never applies the `setparam`).
- Real devices always encrypt; this project rejects plaintext informs.

## HTTP status outcomes

| Condition | Status | Observed meaning |
|-----------|--------|------------------|
| Unknown device, adoption not approved | 404 | normal while a device waits for adoption; it keeps informing |
| Decryption failed | 400 | the device uses a key the controller does not have (for example after the controller lost its database); the device must be reset or its key restored |
| Malformed envelope or JSON | 400 | |
