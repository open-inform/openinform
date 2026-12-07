# NetBox integration

OpenInform mirrors controller state into NetBox DCIM, IPAM, and wireless
objects. `OpenInform.NetBox` is hosted by `OpenInform.Server` and reconciles
sites, switches, access points, VLANs, prefixes, and SSIDs. Clients and
machines are outside the current scope.

The integration uses the NetBox REST API and was verified against NetBox
4.7.1. NetBox installation and authentication are managed separately.

## Ownership model

- Every object created by the sync carries the compatibility tag
  `openinform-managed`.
- Every synced object carries a text custom field `openinform_id` containing
  the stable source key. The sync creates this custom field idempotently on
  its first reconcile.
- Lookup uses `cf_openinform_id`. The sync patches or deletes only objects with
  the managed tag; foreign NetBox objects are not modified.
- Reconciliation is a full mirror. A tagged object whose `openinform_id` no
  longer exists in OpenInform is removed during the stale sweep.
- Integration state lives on the NetBox objects, not in a second mapping
  table, so reconciliation remains stateless across an OpenInform database
  rebuild.

These identifiers are persisted compatibility contracts. Renaming them
requires an explicit migration of existing NetBox objects.

## Entity mapping

| OpenInform | NetBox | Key (`openinform_id`) | Notes |
|------------|--------|---------------------|-------|
| Site | `dcim.sites` | `site:<id>` | slug from name; creates per-site VLAN group |
| Device (USW*) | `dcim.devices` | `device:<mac>` | manufacturer Ubiquiti, device type from model, role `Switch` |
| Device (UAP/U6/U7*) | `dcim.devices` | `device:<mac>` | same, role `Access Point` |
| Device.IpAddress | `ipam.ip-addresses` | `ip:<mac>` | unassigned IP object; DNS name from device name |
| Network | `ipam.vlans` and site VLAN group | `vlan:<site>:<vid>` | name and active status; valid subnet also creates `ipam.prefixes` |
| WifiNetwork | `wireless.wireless-lans` | `ssid:<site>:<ssid>` | security mapped to `auth_type`; active or disabled status |

NetBox 4.7.1 offers `open`, `wep`, `wpa-personal`, and `wpa-enterprise` as
wireless `auth_type` choices. WPA versions therefore collapse into those
choices, with the exact variant retained in the description. API GET
responses nest relations as `{"id":...}` and choice fields as
`{"value":...,"label":...}`; drift comparison unwraps both forms.

Deliberately not synchronized:

- Interfaces and ports. OpenInform does not yet model port inventory;
  `PortOverridesJson` contains assignments, not inventory. Devices therefore
  receive no interfaces, primary IPv4 address, or NetBox MACAddress objects.
- Wi-Fi passphrases. The security type is synchronized, but PSKs are not
  replicated into NetBox.
- Clients and machines.

## Sync engine

The `NetBox` configuration section supports `Enabled`, `BaseUrl`, `Token`,
`TlsSkipVerify`, and `ReconcileIntervalMinutes` (default 15). Supply `Token`
through the deployment's secret configuration. `TlsSkipVerify` is intended
only for a disposable test instance with a self-signed certificate.

- `NetBoxClient` is a typed HTTP wrapper using token authentication and
  GET-list, POST, PATCH, and DELETE operations.
- `NetBoxSyncService` reconciles on startup and at each interval. Failures
  are logged and retried later; a NetBox outage does not stop device
  management.
- Reconcile order is tag and custom field, sites, device types and roles,
  devices, IPs, VLAN groups, VLANs and prefixes, wireless LANs, then stale
  object cleanup.

Configure NetBox API token support according to the NetBox version's own
documentation. In NetBox 4.x, token-pepper configuration must be present
before minting current API tokens. OpenInform does not manage that setting or
insert tokens directly into the NetBox database.
