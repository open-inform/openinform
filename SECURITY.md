# Security policy

## Report a vulnerability

Use [GitHub private vulnerability reporting](https://github.com/open-inform/openinform/security/advisories/new)
for suspected OpenInform vulnerabilities. Do not open a public issue with
reproduction details, credentials, private captures, or customer network
information.

Include the affected commit or release, the configuration needed to reproduce
the issue, the observed impact, and a minimal reproduction. Remove secrets
and private identifiers from logs and packet captures. Until versioned
releases are available, identify reports against a commit on `main`.

## Credential handling

Set `Admin:ApiKey` before using the admin API or GUI. Use a long random key,
inject it through the deployment's secret mechanism, and protect admin
connections with HTTPS. An empty key disables admin access with HTTP 503; it
does not allow anonymous access.

The GUI keeps the key in tab-scoped session storage, not local storage.
Device inform, status, identity, firmware download, and database health
endpoints intentionally remain outside admin authentication. Restrict their
network exposure according to the deployment.

Never commit real values for `Admin:ApiKey`, `NetBox:Token`,
`UnifiNeighbor:AdminPassword`, device authkeys, database connection strings
containing credentials, or authorization headers. Rotate any credential that
was included in a report or exposed accidentally.

The legacy API key does not replace named users and TOTP step-up for SSH
grants, terminal access, or hardening. Follow the
[SSH management security architecture](docs/ssh-management.md) and
[staged hardening runbook](docs/ssh-hardening-runbook.md). No live
U5GMAXO/Dropbear hardening validation has been established.

## Deployment considerations

Keep databases and firmware on persistent storage with access limited to the
service account. Only cataloged firmware images are downloadable, so review
images before placing them in the store. Keep NetBox TLS verification enabled
outside test environments. Co-located UniFi MongoDB and controller API
connections should remain on loopback by default.

OpenInform applies database migrations at startup. Back up the database and
verify the service after upgrades, including migration completion and log
review.
