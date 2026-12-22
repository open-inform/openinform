# 11 - system_cfg and mgmt_cfg Field Schema (Live Captures)

Source: live network traffic and controller diagnostic outputs recorded in
September and December 2026, with AI-assisted analysis.

Devices captured (site "default"):

| Model | Role in captures |
|-------|------------------|
| USW-Aggregation | VLAN 100 + port profile + port_idx 3 override exercised |
| USW-Pro-Max-16 | two current baselines and per-device etherlight intent; hardware apply unverified |
| USW-Pro-Max-24 | current board-code baseline and per-port VLAN lines; fresh inform and hardware apply unverified |
| USW-Pro-Max-48 | captured legacy baseline and physical-port intent; hardware apply unverified |
| USW-Pro-Aggregation | captured legacy baseline and physical-port intent; hardware apply unverified |
| USW-Enterprise-24-PoE | captured legacy baseline and physical-port intent; hardware apply unverified |
| USWED36 | current board-code baseline; hardware apply unverified |
| ECS Aggregation (USWF066) | current expected configuration; fresh inform and hardware apply unverified |
| USXG24 | current expected configuration including port mirroring; fresh inform and hardware apply unverified |
| U7-Pro-XG-B (AP) | new WPA2 SSID "FixtureSSID" on VLAN 100 exercised |
| U6-series device | baseline only |

## Capture method

Follow [../device-support.md](../device-support.md) for sanitization and
model-onboarding requirements before adding any capture to the repository.
Two mechanisms on the controller host, both left enabled/available:

1. **Inform request logger.** `inform.request_logger.enabled=true` in
   `system.properties` logs every inform REQUEST payload as
   `device[<MAC>] inform: <json>` to `${logDir}/inform_request.log`.
   Inform RESPONSES are not logged in full; server.log only records
   `<<< [setparam] dev[mac]: [keys...]`.
2. **Device-manager diagnostics endpoint.**
   `GET /diag/s/default/device/<mac>` (admin session cookie required;
   the REST path `/api/s/default/stat/device-diagnostics` does NOT
   exist and returns `api.err.NotFound`). Returns one JSON
   document with these top-level keys:

   | Key | Contents |
   |-----|----------|
   | `mgmt` | list of `key=value` strings: the mgmt_cfg sent to the device |
   | `expected_system_cfg` | list of `key=value` strings: the system.cfg the controller would push now |
   | `last_system_cfg` | same, as last acknowledged by the device; secret values replaced by the endpoint itself with `**dynamic-hidden**` |
   | `last_inform` | full JSON of the last inform request payload |
   | `cached-device` | in-memory device cache entry |
   | `db-device` | MongoDB `device` document |
   | `apifill-device` | the merged device object the UI/API serves |

   `expected_system_cfg` is the exact line list that becomes the
   `system_cfg` string in a setparam response, so this endpoint yields
   the full push content without tcpdump.

Fixtures produced from these captures live in
`tests/fixtures/` (identifiers replaced, secrets scrubbed):

| File | Content |
|------|---------|
| `inform-usw-aggregation.json` | inform request payload, USW-Aggregation |
| `inform-usw-pro-max-16.json` | inform request payload, USW-Pro-Max-16 |
| `inform-usw-pro-max-24.json` | inform request payload, USW-Pro-Max-24 |
| `inform-usw-pro-max-48.json` | inform request payload, USW-Pro-Max-48 |
| `inform-usw-pro-aggregation.json` | inform request payload, USW-Pro-Aggregation |
| `inform-usw-enterprise-24-poe.json` | inform request payload, USW-Enterprise-24-PoE |
| `inform-u7-pro-xg-b.json` | inform request payload, U7-Pro-XG-B |
| `setparam-usw-aggregation-baseline.json` | system_cfg + mgmt_cfg, native VLAN only |
| `setparam-usw-aggregation-vlan100-port3-override.json` | same, after VLAN 100 / profile / port override |
| `setparam-usw-pro-max-16-baseline.json` | system_cfg + mgmt_cfg, 18-port model |
| `setparam-usw-pro-max-24-baseline.json` | system_cfg + mgmt_cfg, 26-port model |
| `setparam-usw-pro-max-48-baseline.json` | system_cfg + mgmt_cfg, 50-port legacy model |
| `setparam-usw-pro-aggregation-baseline.json` | system_cfg + mgmt_cfg, legacy aggregation model |
| `setparam-usw-enterprise-24-poe.json` | system_cfg + mgmt_cfg, 26-port legacy model |
| `setparam-u7-pro-xg-b-with-fixture-ssid.json` | system_cfg + mgmt_cfg with the added SSID |
| `diagnostics-usw-aggregation.json` | full diagnostics document (override stage) |
| `diagnostics-u7-pro-xg-b.json` | full diagnostics document (SSID stage) |

Authkeys, passphrases, hashes and public IPs in the fixtures are
replaced by `<scrubbed-...>` placeholders; structure is untouched.

## system_cfg wire format

`system_cfg` is a single string: newline-separated `key=value` lines,
grouped into sections introduced by `# <name>` comment lines. Order is
stable per model: `# unifi` first, then `# system`, `# users`, network
sections, feature sections, `# syslog`, `# sshd`, `# ntpclient`,
`# lcm`, `# misc`. A trailing `# misc` section may be empty.

Indexed sections (`users.N`, `switch.vlan.N`, `switch.port.N`,
`wireless.N`, `aaa.N`, `radio.N`, `netconf.N`, `bridge.N`,
`ntpclient.N`, `rps.port.N`) are 1-based.

### unifi section (always present)

| Key | Example value | Meaning |
|-----|---------------|---------|
| `unifi.version` | `10.6.106` | controller version |
| `unifi.anonymous_controller_id` | uuid | anonymized controller id (telemetry) |
| `unifi.anonymous_site_id` | uuid | anonymized site id |
| `unifi.reporterid` | uuid | same value as anonymous_controller_id on this capture |
| `unifi.siteid` | 24 hex | site ObjectId (hex) |
| `unifi.idp` | `enabled` | intrusion detection/prevention feed |
| `unifi.mcip` | `239.254.127.63` | multicast inform group |
| `unifi.key` | 32 hex | device authkey (the inform AES key) |
| `unifi.feature.always_send_crash_logs` | `enabled` | crash reporting |
| `unifi.cfgcap_info` | `0x7` | config capability bitmask (APs) |

### users section

| Key | Example | Meaning |
|-----|---------|---------|
| `users.status` | `enabled` | section master switch |
| `users.N.name` | `admin` | login name (site admin pushed to devices) |
| `users.N.password` | `$6$...` | SHA-512 crypt hash; literal `x` for locked accounts |
| `users.N.shell` | `/bin/false` | present on non-login accounts |
| `users.N.status` | `enabled` | account state |

Captures show two entries: the site admin (users.1) and
`nobody` (users.2, password `x`, shell `/bin/false`).

### switch section (switches)

Global keys:

| Key | Example | Meaning |
|-----|---------|---------|
| `switch.managementvlan` | `1` | management VLAN id |
| `switch.jumboframes` | `disabled` | jumbo frame master switch |
| `switch.mtu` | `9216` | MTU when jumbo frames enabled |
| `switch.stp.version` | `rstp` | STP variant |
| `switch.stp.priority` | `32768` | bridge priority |
| `switch.stp.status` | `enabled` | STP master switch |
| `switch.dot1x.status` | `disabled` | 802.1X master switch |
| `switch.dhcp_snoop.status` | `enabled` | DHCP snooping |
| `switch.routing_enabled` | `false` | L3 routing (USW-Pro-Max) |
| `switch.power_source.status` | `disabled` | redundant power monitoring |
| `switch.wevent.idp` | `enabled` | event feed flags |
| `switch.wevent.mcip` | `239.254.127.63` | event multicast group |
| `switch.wevent.key` | 32 hex | event channel key (same value as unifi.key) |

VLAN database (`switch.vlan.N`):

| Key | Example | Meaning |
|-----|---------|---------|
| `switch.vlan.N.id` | `100` | VLAN id |
| `switch.vlan.N.mode` | `tagged` / `untagged` | only `untagged` for VLAN 1 in captures |
| `switch.vlan.N.status` | `enabled` | entry state |

Per-port block (`switch.port.N`, one per physical port):

| Key | Example | Meaning |
|-----|---------|---------|
| `switch.port.N.name` | `SFP+ 3` | port label |
| `switch.port.N.lldpmed.opmode` | `enabled` | LLDP-MED transmit |
| `switch.port.N.lldpmed.topology_notify` | `disabled` | LLDP topology change notification |
| `switch.port.N.stp.port_mode` | `enabled` | STP on this port |
| `switch.port.N.keepalive` | `disabled` | port keepalive |
| `switch.port.N.opmode` | `switch` | operating mode (`switch`/`mirror`/`aggregate`) |
| `switch.port.N.port-security` | `disabled` | port security |

**Per-port VLAN membership is NOT in system_cfg on these switch
generations.** Creating a networkconf VLAN added only the
`switch.vlan.2.*` database lines; assigning a native-VLAN port profile to
port_idx 3 changed nothing in `switch.port.3.*`. The provisioning log
renders a separate `switchport` section for these devices (log line
"[provision] dev[..] rendering 'switchport'"), delivered outside
system_cfg (consistent with the `fastapply-bg` capability in mgmt_cfg).
Do not model port VLANs as system_cfg keys on these generations.

### Legacy switch port membership

The December 2026 USW-Pro-Max-48, USW-Pro-Aggregation, and
USW-Enterprise-24-PoE captures carry port membership directly in system_cfg:

| Key | Meaning |
|-----|---------|
| `switch.port.N.pvid` | native VLAN |
| `switch.vlan.V.port.N.mode` | `untagged`, `tagged`, or `exclude` membership |
| `switch.port.N.autoneg` | autonegotiation state |
| `switch.port.N.speed` / `.duplex` | fixed physical-port settings |
| `switch.port.N.isolation` | port isolation |
| `switch.port.N.poe` | PoE mode on captured PoE ports |

`DeviceModelKind.SwitchLegacy` selects this emitter and returns no separate
`SwitchportCfg`. A `fastapply-bg` capability alone is not sufficient to choose
between legacy and fastapply output: captured models with that flag use both
formats. Each model requires its own exact golden baseline and board-code
alias test. The current tests compare captured lines and intent handling only;
they do not establish hardware acceptance of a changed configuration.

The current USPM24 and USWED36 board-code captures retain fastapply delivery
and also carry `switch.port.N.vlan.*` membership lines in system_cfg.
`FastapplyPortVlanInSystemCfg` enables that captured board-specific behavior;
it is not inferred from the display name or capability mask.

The USXG24 capture uses `switch.port.N.opmode=mirror` and
`switch.port.N.mirror_port=D` for source port N and destination D. Mirror
sources must remain enabled, must have a distinct enabled switch destination,
and cannot carry nondefault VLAN membership. Fastapply provisioning rejects
mirror intent because no fastapply mirror apply has been captured or verified.

OpenInform's standalone `/port-intent.html` page edits named profiles and
per-device overrides for both emitters. Reads require an authenticated Viewer
or higher role; writes require a named SecurityAdmin cookie identity. Saving
intent does not queue provisioning or change a live device.

Etherlight: `switch.etherlight.behavior`, `.brightness`, `.mode`, and per-mode
color tables (`switch.etherlight.mode.M.color.C.id/.code/.type`). Per-device
network colors are stored separately from the model profile. The
`/api/devices/{id}/etherlight-colors` GET and PUT contract uses a `colors`
property: null inherits model defaults, an empty list emits no network-color
entries, and a populated list contains unique slots 1 through 5, network IDs 0
through 4, and six-digit RGB values. The standalone page exposes all three
states and does not queue provisioning.

RPS (USW-Pro-Max): `rps.status`, `rps.power_management_mode`,
`rps.port.N.name`, `rps.port.N.mode`.

### wireless / aaa / radio sections (APs)

One `wireless.N` + `aaa.N` pair per VAP, `radio.N` per physical radio.
Adding a WPA2 SSID on VLAN 100 to the U7-Pro-XG-B created sections
`wireless.6`/`aaa.6` (2.4 GHz VAP, `parent=wifi0`) and
`wireless.7`/`aaa.7` (5 GHz VAP, `parent=wifi1`) with these keys:

wireless.N:

| Key | Example | Meaning |
|-----|---------|---------|
| `wireless.N.ssid` | `FixtureSSID` | SSID string |
| `wireless.N.mode` | `master` | VAP mode |
| `wireless.N.devname` | `ath5` | device interface |
| `wireless.N.parent` | `wifi0` | backing radio |
| `wireless.N.id` | `2` | VAP index within radio |
| `wireless.N.status` | `enabled` | VAP state |
| `wireless.N.hide_ssid` | `false` | broadcast SSID |
| `wireless.N.is_guest` | `false` | guest network flag |
| `wireless.N.usage` | `user` | `user` or `downlink` (mesh) |
| `wireless.N.security` | `none` | legacy field; real security lives in aaa.N |
| `wireless.N.authmode` | `1` | auth mode flag |
| `wireless.N.l2_isolation` | `disabled` | client isolation |
| `wireless.N.mac_acl.status` / `.policy` | `enabled` / `deny` | MAC ACL |
| `wireless.N.wmm` | `enabled` | WMM |
| `wireless.N.uapsd` | `disabled` | U-APSD |
| `wireless.N.wds` | `disabled` | WDS (`enabled` on mesh downlink VAPs) |
| `wireless.N.dtim_period` | `1` | DTIM |
| `wireless.N.minrate_data` / `.beacon_rate` / `.mgmt_rate` | `1000` | rates in kbps |
| `wireless.N.minrate_cck_rates.status` | `true` | CCK rate floor |
| `wireless.N.mcastrate` | `auto` | multicast rate |
| `wireless.N.mcast.enhance` | `0` | multicast enhancement |
| `wireless.N.multicast.inspect` | `false` | multicast snooping |
| `wireless.N.schedule_enabled` | `disabled` | SSID schedule |
| `wireless.N.puren` / `.pureg` | `0` / `1` | pure-N / pure-G |
| `wireless.N.bga_filter` | `enabled` | legacy client filtering |
| `wireless.N.no2ghz_oui` | `disabled` | OUI-based band policy |
| `wireless.N.element_adopt` | `disabled` | mesh adoption VAP flag |
| `wireless.N.autowds` / `.vport` / `.vwire` | `disabled` | wireless uplink flags |
| `wireless.N.addmtikie` | `disabled` | management-frame IE |

aaa.N (security for the same VAP):

| Key | Example | Meaning |
|-----|---------|---------|
| `aaa.N.ssid` | `FixtureSSID` | mirrors wireless.N.ssid |
| `aaa.N.devname` / `.br.devname` | `ath5` / `br0` | interface and bridge |
| `aaa.N.driver` | `madwifi` | hostap driver |
| `aaa.N.status` | `enabled` | section state |
| `aaa.N.wpa` | `2` | WPA version |
| `aaa.N.wpa.key.1.mgmt` | `WPA-PSK` / `SAE` | key management |
| `aaa.N.wpa.psk` | passphrase or 32-hex | PSK (plaintext for WPA2-PSK in this capture) |
| `aaa.N.wpa.1.pairwise` | `CCMP` | cipher |
| `aaa.N.wpa.group_rekey` | `3600` | GTK rekey seconds (0 = never) |
| `aaa.N.sae.psk.M.psk` / `.mac` | 32 hex / mac | SAE password entries (WPA3 VAPs) |
| `aaa.N.eapol_version` | `2` | EAPoL version |
| `aaa.N.pmf.status` / `.mode` / `.cipher` | `disabled` / `0` / `AES-128-CMAC` | protected management frames |
| `aaa.N.ft.status` | `disabled` | fast transition |
| `aaa.N.11k.status` | `disabled` | radio resource measurement |
| `aaa.N.bss_transition` | `enabled` | 802.11v |
| `aaa.N.country_beacon` | `disabled` | country IE |
| `aaa.N.radius.macacl.status` | `disabled` | RADIUS MAC auth |
| `aaa.N.iapp_key` | 32 hex | IAPP key |
| `aaa.N.p2p` / `.p2p_cross_connect` / `.proxy_arp` / `.tdls_prohibit` | `disabled` | P2P/ARP policies |
| `aaa.N.verbose` | `2` | log verbosity |
| `aaa.N.hide_ssid` | `false` | mirrors wireless.N.hide_ssid |
| `aaa.N.id` | `2` | VAP index |

radio.N (per physical radio; 3 radios on the U7-Pro-XG-B):

| Key | Example | Meaning |
|-----|---------|---------|
| `radio.N.phyname` / `.devname` | `wifi0` / `ath0` | radio and primary interface |
| `radio.N.ieee_mode` | `11nght20` / `11naht40` / `11naht160` | PHY mode and channel width |
| `radio.N.channel` | `auto` | channel (`freq=0` when auto on 6 GHz) |
| `radio.N.txpower` / `.txpower_mode` | `auto` / `auto` | TX power |
| `radio.N.antenna.gain` / `.antenna` | `4` / `-1` | antenna gain / id |
| `radio.N.countrycode` | `840` | regulatory country code (ISO 3166 numeric) |
| `radio.N.cwm.enable` / `.mode` | `0` / `0` | channel width management |
| `radio.N.ampdu.status` | `enabled` | A-MPDU |
| `radio.N.ack.auto` / `.acktimeout` | `disabled` / `64` | ACK timing |
| `radio.N.rate.auto` / `.rate.mcs` | `enabled` / `auto` | rate control |
| `radio.N.bgscan.status` / `.rfscan` | `disabled` | scanning |
| `radio.N.bcmc_l2_filter.status` | `enabled` | broadcast/multicast filter |
| `radio.N.green_ap` | `0` | Green AP power saving |
| `radio.N.hard_noisefloor.status` | `disabled` | noise floor calibration |
| `radio.N.clksel` / `.forbiasauto` | `1` / `0` | hardware parameters |
| `radio.N.mode` / `.status` | `master` / `enabled` | radio role/state |
| `radio.N.virtual.M.devname` / `.status` / `.mode` | `ath5` / `enabled` / `master` | VAP mapping |
| `radio.N.blklst` | `12,2,13,3,...` | DFS blacklist (2.4 GHz radio) |
| `radio.N.acsdfs` | `disabled` | auto-channel DFS (5 GHz radio) |

Global wireless keys: `wireless.status`, `radio.status`,
`radio.countrycode`, `radio.outdoor`, `aaa.status`,
`bandsteering.status`, `macacl.status`, `stamgr.status`,
`mesh.status`, `mesh.essid`, `mesh.psk`, `mesh.version`.

### Network interface sections

| Section | Keys observed | Notes |
|---------|---------------|-------|
| `vlan` | `vlan.status` | disabled on switches (switch ASIC owns VLANs) |
| `bridge` | `bridge.status`, `bridge.N.*` (APs: 11 keys) | bridge status/interfaces |
| `netconf` | `netconf.status`, `netconf.N.devname/.ip/.autoip.status/.promisc/.up` | interface config; `ip=0.0.0.0` = DHCP |
| `dhcpc` | `dhcpc.status`, `dhcpc.N.devname/.status` | DHCP client |
| `route` | `route.status` | routing table manager |
| `resolv` | `resolv.status`, `resolv.nameserver.1/2.status` | DNS (disabled = from DHCP) |
| `bonding` | `bonding.status` | AP port bonding |
| `connectivity` | `connectivity.status`, `.uplink_bridge`, `.uplink_eth` | uplink selection (APs) |
| `qos` | `qos.status` | QoS master switch |
| `ebtables`/`iptables`/`ip6tables`/`ipset`/`dnsmasq` | `.status` | firewall/filter managers |
| `mark.N` | 4 keys each | packet marking rules |

### Services sections

| Section | Keys | Example |
|---------|------|---------|
| `syslog` | `syslog.status`, `.level`, `.remote.status/.ip/.port/.encrypt/.key` | remote syslog to controller:5514, encrypted, 64-hex key |
| `netconsole` | `netconsole.host/.port/.status` | kernel console to same host:5514 |
| `sshd` | `sshd.status`, `sshd.auth.passwd`, `sshd.N.status/.ifname` | SSH on eth0 |
| `ntpclient` | `ntpclient.status`, `ntpclient.N.status/.server` | 0-3.ubnt.pool.ntp.org |
| `lcm` | `lcm.sync/.status/.brightness/.idle_timeout/.touch_event/.night_mode_begins/.night_mode_ends` | touchscreen console |
| `ledbar` | `ledbar.status/.persistent/.brightness/.active` | LED bar (AP) |
| `system` | `system.analytics.status`, `system.timezone` | timezone in POSIX TZ form |
| `locale` | `locale.timezone` | same value as system.timezone |
| `led` | `led.status` (via mgmt_cfg `led_enabled`) | LED control |

## mgmt_cfg field table

`mgmt_cfg` is a short `key=value` line list (the `mgmt` array in the
diagnostics document). Observed on all captured devices:

| Key | Example | Meaning |
|-----|---------|---------|
| `capability` | `notif,fastapply-bg,notif-assoc-stat` | device feature flags the controller may use |
| `selfrun_guest_mode` | `pass` | guest policy handling without controller |
| `cfgversion` | `18bd300ea17db365` | the sync cookie (see 06-config-push.md) |
| `led_enabled` | `true` | LED state |
| `stun_url` | `stun://192.0.2.1:3478/` | STUN endpoint for NAT discovery |
| `mgmt_url` | `https://192.0.2.1:8443/manage/site/default` | web management URL |
| `use_aes_gcm` | `true` | inform encryption mode (GCM vs CBC, see 04-encryption.md) |
| `report_crash` | `true` | crash upload consent |

## Diagnostics-endpoint redaction

`last_system_cfg` (the device-acknowledged config) has every secret
value replaced by the literal `**dynamic-hidden**` before serving:
`unifi.key`, `unifi.anonymous_*`, `unifi.reporterid`, `users.N.name`,
`users.N.password`, `switch.wevent.key`. `expected_system_cfg` is served
with real values. Comparing the two lists is a reliable convergence
check: in the captures, expected == last modulo the redacted keys once
provisioning finished.

## What was exercised (and the observed delta)

| Change (REST) | system_cfg delta |
|---------------|------------------|
| POST networkconf VLAN 100 | `+ switch.vlan.2.id=100`, `.mode=tagged`, `.status=enabled` |
| POST portconf (native 100) | none |
| PUT device port_overrides port_idx 3 | none in system_cfg (see switchport note above) |
| POST wlanconf "FixtureSSID" (WPA2, VLAN 100) | `+ wireless.6/7`, `+ aaa.6/7` sections on the AP |

All created objects were deleted afterwards; a final diagnostics capture
showed expected == last (modulo redactions) on the USW-Aggregation,
confirming the device converged back to its pre-test configuration.
