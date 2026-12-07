# OpenInform data layer and replication

OpenInform stores controller state through Entity Framework Core. Database
selection, backups, and replication are deployment concerns; the repository
does not require an external appliance or a separate replication project.

## Database providers

`OpenInform.Data` supports two providers, selected at runtime by
`Database:Provider`:

- `Sqlite` is the default. `Database:ConnectionString` selects the database
  file. This is suitable for a single OpenInform process with one writer.
- `MySql` uses Pomelo.EntityFrameworkCore.MySql and supports MariaDB through
  the configured connection string.

The providers have separate migration sets in `Migrations/Sqlite/` and
`Migrations/MySql/` in the same assembly. Apply the migration set matching
the configured provider before starting normal operation. Do not switch an
existing installation between providers by changing only the configuration;
export, migrate, and verify the data explicitly.

EF Core uses the 9.0.x line for compatibility with the pinned Pomelo release.
The SQLitePCLRaw bundle is pinned to 3.0.5 for the e_sqlite3 security fix
GHSA-2m69-gcr7-jv3q. The authoritative package versions are in
`Directory.Packages.props`.

## Backup and replication boundaries

OpenInform does not implement database replication or automatic failover.
Use the selected database's supported backup and replication mechanisms and
test recovery with the same OpenInform and schema versions.

For SQLite, keep one writer. Use SQLite's online backup mechanism or a tool
that understands live SQLite databases rather than copying a database file
while it is being written. A standby that receives a replaced database file
must reopen it before serving requests. Controller-generated identifiers and
queued device operations make multi-writer file synchronization unsafe.

For MySQL or MariaDB, replication is configured and monitored outside
OpenInform. A single primary is the default operational model. An
active-active database topology does not by itself make multiple OpenInform
writers safe: device adoption, configuration versioning, firmware-upgrade
coordination, and background reconciliation also need distributed ownership.
Do not run multiple active controller instances against one schema until that
coordination is implemented and tested.

Whichever provider is used, verify backups by restoring into an isolated
instance and checking device adoption state, pending configuration, and
firmware-upgrade state before returning the system to service.
