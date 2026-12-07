# 04 - Encryption and Keys

The inform payload is AES-128 encrypted. Keys are called **authkeys** and
are written as 32-hex-character strings.

## Key material

- The AES-128 key is the **16 raw bytes obtained by hex-decoding** the
  authkey, not the ASCII string.
- The IV is the 16-byte `iv` field of the inform header. Responses use a
  freshly generated IV.

## Default authkey (factory key)

```
ba86f2bbe107c7c57eb5f2690775c712
```

Every factory-default device encrypts with this key. Treat "decrypted with
the default key" as the signal that the device is not adopted: accept it
only for devices pending adoption or being adopted, and cap the inflated
payload size (see [03-inform-envelope.md](03-inform-envelope.md)).

## AES-CBC vs AES-GCM

Selected by flag 0x0008 of the inform header:

| Mode | Transform | Tag | Additional authenticated data |
|------|-----------|-----|-------------------------------|
| CBC (0x0008 clear) | AES-CBC with PKCS#7 padding | none | none |
| GCM (0x0008 set) | AES-GCM with the full 16-byte IV as nonce | 128-bit, appended | the 40 header bytes, exactly as received |

Implementation notes:

- The GCM nonce is 16 bytes, not the usual 12. Some crypto libraries only
  accept 12-byte nonces (the .NET built-in AES-GCM is one); this project
  uses BouncyCastle for GCM.
- Because the header is the AAD, its `datalen` field already counts the
  ciphertext plus the 16-byte tag, and its version byte must be the one the
  device sent.
- For CBC, this project falls back to no-padding decryption when PKCS#7
  unpadding fails, as a tolerance for firmware that pads differently.
- A device asked to use GCM (`use_aes_gcm=true` in `mgmt_cfg`) may still
  send some informs in CBC: ESP32-based switches alternate. Do not reject
  CBC informs from such a device.

## Key selection per inform

1. Look up the device record by the header MAC.
2. Record with a per-device key: decrypt with that key.
3. No record, or a record still pending adoption: use the default key.
4. Decryption fails: answer HTTP 400.

## Key rotation at adoption

The per-device key is created by the controller during adoption: 16 random
bytes, written as 32 hex characters. It reaches the device as the
`authkey` line of the `mgmt_cfg` in the adoption `setparam` (see
[05-adoption.md](05-adoption.md)). The device encrypts its next inform with
the new key, which completes adoption.

Rotation is pull-based like everything else: the controller never pushes a
key on its own; it answers an inform with a `mgmt_cfg` containing the new
`authkey`. The same mechanism hands a device back: a `mgmt_cfg` whose
`authkey` is the default key returns it to factory inform behavior.

## Moving a device between controllers without a reset

A device keeps informing with its current key, whoever holds it. A new
controller that is given the device's current authkey (and current
`cfgversion`) can accept its informs immediately; pointing the device at
the new inform URL then moves it with no factory reset and no new key. This
project's "move" feature works this way.
