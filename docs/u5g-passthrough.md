# U5G Max Outdoor Primary Internet passthrough

## Status

This document records a firmware-derived design for the U5G Max Outdoor
(`U5GMAXO`) running `8.0.4.19980`. It is based on read-only controller and
firmware analysis performed on 2026-12-10.

**OpenInform now has a simulation-only U5G configuration profile and
provisioning API. Passthrough mode has not been activated or validated by
OpenInform on hardware.** Existing hardware results cover inform decoding,
existing-key adoption, and cached firmware delivery only. The official
provisioning request and acknowledgement sequence have not been captured. Do
not represent this implementation as hardware-validated configuration support.

## Mode selection

The original controller's mobile model supports `failover` and
`primary_internet`. Its configuration builder writes `mbb.mode` and emits GRE
settings only for failover. Firmware activation logic selects:

- `br0` as the downstream handoff interface for `primary_internet`;
- `gre1` as the downstream handoff interface for `failover`.

Primary Internet is therefore the direct passthrough design. GRE is a separate
fallback mode, not a prerequisite for passthrough. The firmware also contains a
USB NAT path; that path is outside this design.

Use the normal controller provisioning and `cfgversion` acknowledgement flow to
change modes. Do not edit the device's runtime configuration files directly.
The exact official provisioning request and device acknowledgement for this
transition still need to be captured.

## Simulation-only controller API

The profile applies only to inform model identifiers `U5GMAXO` and
`U5G-Max-Outdoor`. Other mobile models remain unsupported. An unconfigured U5G
fails closed and receives no generated mobile `system_cfg`.

Configure the uplink before requesting a mode change. The configuration body
contains the enrolled `boxId`, downstream `interfaceName`, mobile `apn`, `iccid`, `authType`,
`pdpType`, optional `username` and `password`, `roaming`,
`failoverTunnelAddress`, `failoverTunnelNetmask`, and `recoveryInformUrl`.
Failover addressing must be IPv4 with a contiguous netmask. The recovery URL
must be an absolute HTTP URL ending in `/inform`. Mobile credentials are write
inputs only; the uplink status response does not return them.

| Method and path | Role | Purpose |
|-----------------|------|---------|
| `PUT /api/devices/{mac}/uplink` | Operator | Create or update the mobile profile and failover recovery data |
| `GET /api/devices/{mac}/uplink` | Viewer | Read non-secret desired, acknowledged, lease, and recovery state |
| `POST /api/devices/{mac}/uplink/mode` | Operator | Request `failover` or `primary_internet` with body `{"mode":"..."}` |
| `POST /api/devices/{mac}/uplink/rollback` | Operator | Latch failover recovery and restore the recovery inform URL |
| `POST /api/devices/{mac}/uplink/rearm` | Operator | Clear acknowledged rollback before allowing primary Internet again |

Mode changes use the normal `system_cfg`, `mgmt_cfg`, and `cfgversion` flow.
Primary Internet omits `mbb.gre.tunnel.*`; failover includes both validated
tunnel lines. A new mode or uplink configuration is rejected while an earlier
provision acknowledgement is in flight. A late inform receives a noop rather
than a re-minted configuration version.

Lease-driven inform URL changes are described in
[Uplink lease events](uplink-events.md). They use the same acknowledgement
barrier. Rollback clears any deferred lease URL and restores the saved recovery
URL.

The generated line set is based on firmware and controller analysis plus
synthetic tests. It is not an official captured provisioning fixture.

## IPv4 handoff behavior

The observed firmware's primary-internet activation logic:

1. Gives `wwan0` a link-local `/32` address rather than the mobile address.
2. Assigns the mobile gateway to `br0`.
3. Offers the mobile address, netmask, gateway, and DNS servers to a downstream
   DHCP client on `br0`.
4. Configures a 600-second DHCP lease.
5. Accepts outbound traffic from the assigned mobile address without applying
   modem NAT.
6. Translates other routed source addresses to the mobile address.

The downstream router should run exactly one DHCP client on the handoff
segment. Its next hop is the gateway learned from the lease, not a fixed
pre-mode management address. Because the firmware offers the mobile address to
any downstream DHCP client, connecting multiple clients risks duplicate address
assignment.

A downstream router does not need its own outbound NAT rule. The modem handles
translation for routed LAN sources. If the carrier supplies a private mobile
address, upstream carrier-grade NAT remains; passthrough does not provide
public inbound reachability by itself.

## IPv6 handoff behavior

The firmware configures the delegated IPv6 prefix on `br0` and provides DHCPv6
through `odhcpd`. IPv6 needs independent acceptance tests for downstream prefix
assignment, routes, renewal, and return traffic. Do not infer IPv6 functionality
from a successful IPv4 test.

## Management and recovery constraints

The mode transition restarts the modem Ethernet interface. The previous modem
management address is deprecated, and the downstream router's static handoff
address must be replaced by DHCP. The new modem management gateway is learned
from the DHCP lease and can change after a mobile reconnection.

Before activation, the implementation must define:

- an independently reachable recovery path;
- restoration of `mbb.mode=failover` and the previous router configuration;
- how the controller remains reachable when the downstream address changes;
- how the router updates its inform endpoint without interrupting an
  outstanding device acknowledgement;
- how DHCP renewal, address changes, and failed renewals are handled;
- how the configuration persists across router and modem reboots.

Keep the existing default route until a dedicated test route through the
learned gateway passes. Move approved traffic only after modem SSH, controller
access, and return connectivity are verified.

## Ownership boundary

OpenInform owns generic modem desired state, provisioning, acknowledgement, and
recovery behavior. It must not depend on a particular downstream router's
paths, services, or addresses.

The downstream router integration owns:

- DHCP and DHCPv6 clients on the handoff interface;
- lease hooks and dynamic gateway discovery;
- test routes, policy routes, and optional default-route selection;
- health checks and route rollback;
- controller endpoint updates for its local deployment;
- interface and service persistence across reboots.

No additional outbound NAT is required on the router's handoff interface.

## Evidence required before hardware enablement

1. Capture the official controller's transition to and from
   `primary_internet`, including the complete ordered `system_cfg` and the
   `cfgversion` acknowledgement sequence.
2. Produce reviewed, sanitized before/after fixtures for the exact model and
   firmware. Exclude credentials, subscriber identifiers, device identifiers,
   and operational addresses.
3. Compare the simulation-only profile against those fixtures and add complete
   ordered golden tests. Preserve the unknown-model skip behavior and do not
   infer support for another mobile model.
4. Record the activation and rollback procedure with firmware version, test
   network conditions, and explicit IPv4 and IPv6 results.

## Hardware acceptance checklist

- The official provisioning request is accepted and acknowledged.
- The downstream client receives the mobile IPv4 address and correct gateway.
- A single test route passes return traffic before any default-route change.
- Approved routed LAN traffic passes without router-side outbound NAT.
- Modem SSH and controller/inform access remain available at the new address.
- DHCP renewal and a mobile address change update routes and controller access.
- IPv6 delegation, routes, renewal, and return traffic pass independently.
- Router and modem reboot persistence is verified.
- Rollback to failover restores management and the previous routes.
- The observed carrier address is recorded as public or carrier-grade NAT
  without exposing the address or subscriber information.

Only after these checks should the device support matrix describe U5G
passthrough as configuration-supported.
