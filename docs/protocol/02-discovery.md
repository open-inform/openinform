# 02 - Discovery: UDP 10001, DHCP Option 43, set-inform, DNS

Discovery answers one question for a device: "what is the address of my
controller?" A compatible controller should support at least DHCP option 43
or the L2 discovery responder; `set-inform` is how an operator overrides
everything manually.

## 1. DHCP option 43 (recommended)

- Option 43 (vendor-specific information) carries the controller address as
  **sub-option 1**: one byte type `1`, one byte length `4`, then the
  controller's IPv4 address.
- The device turns this into the inform URL
  `http://<option-43-ip>:8080/inform` and starts informing there.
- The controller does not need to implement DHCP; any DHCP server on the
  device's network can carry the option. It works across broadcast domains,
  so it is the most robust mechanism for routed management networks.

Verified with factory-default switches and access points: a DHCP server
that answers only Ubiquiti devices and hands out option 43 is enough for
them to start informing a controller with no other discovery in place.

## 2. UBNT discovery (UDP 10001)

Packets observed on the wire:

- **v1 query**: the 4 bytes `01 00 00 00`, broadcast to
  `255.255.255.255:10001`. Tools and devices send it to find peers.
- **v2 self-announcement**: devices broadcast packets starting `02 06`.

Reply / announcement layout:

```
offset 0  size 1   version
offset 1  size 1   command
offset 2  size 2   length of the TLV block, big-endian
then repeating TLVs:
  +0  size 1   field type
  +1  size 2   value length, big-endian
  +3  size N   value
```

TLV values carry things like the MAC address, IP information, firmware
version and model strings. The full type-number-to-field mapping is **not
established** here; this project's responder uses a small set of types
chosen locally and should be treated as provisional.

## 3. set-inform

Every device stores an inform URL that survives reboots. An operator can
set it on the device CLI:

```
set-inform http://<controller-ip>:8080/inform
```

This is the fallback when neither option 43 nor L2 discovery reaches the
controller (devices behind NAT or on another site). At adoption the
controller replaces this URL with its own choice via `inform_url` in
`mgmt_cfg` (see [05-adoption.md](05-adoption.md)); after that the device
informs wherever the controller told it to.

## 4. DNS

A factory-default device informs to `http://unifi:8080/inform`. A DNS
record for the bare hostname `unifi` on the device's network therefore
reaches a controller without any other configuration. Devices on networks
without working DNS (for example a gateway-less, DNS-less management
segment) cannot use this path.
