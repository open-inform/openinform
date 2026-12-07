# 07 - STUN (UDP 3478)

Devices learn a STUN endpoint from `stun_url` in `mgmt_cfg`, for example
`stun://192.0.2.1:3478/`. Its purposes are NAT traversal for devices that
reach the controller across the internet: the device learns its external
address and keeps a NAT mapping open, so the controller can ask it to
inform sooner than its interval.

Status in this project: **not implemented**. The STUN exchange has not been
captured or documented here yet.

When it matters:

- Devices on the same network as the controller (for example a dedicated
  management network) do not need STUN; the inform interval alone sets how
  quickly they pick up changes.
- Devices behind NAT at another site still work without it, but only
  react on their next scheduled inform.
