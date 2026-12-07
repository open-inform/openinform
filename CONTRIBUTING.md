# Contributing to OpenInform

## Development setup

Install the .NET SDK version selected by `global.json`, then run the locked
restore, build, and test commands in [README.md](README.md). Build
`tools/OpenInform.DeviceSim` separately when changing code it uses.

Use small, focused changes. Follow the surrounding C# naming, nullable,
dependency injection, and minimal API patterns. Add or update tests for
behavior changes, including negative cases for security and protocol parsing.
Update operator documentation when configuration or external behavior
changes.

## Dependency updates

Runtime package versions are centralized in `Directory.Packages.props` for
projects that opt into central package management. Test projects retain their
own explicit versions. Avoid broad upgrades unrelated to the change.

After an intentional dependency change, regenerate every lock file:

```bash
dotnet restore OpenInform.sln --force-evaluate
dotnet restore tools/OpenInform.DeviceSim/OpenInform.DeviceSim.csproj --force-evaluate
```

Review the resulting `packages.lock.json` diffs. CI uses `--locked-mode` and
fails when declarations and lock files disagree. Do not suppress vulnerability
warnings to make a restore pass.

## Tests and fixtures

Run the complete solution test suite before submitting a change:

```bash
dotnet test OpenInform.sln -c Release
```

Server tests create temporary SQLite databases and disable UDP discovery by
default. Keep ordinary tests independent of local services, real controller
credentials, and hardware. The optional NetBox live test requires
`NETBOX_LIVE_URL` and `NETBOX_LIVE_TOKEN`; point it only at a disposable
instance.

Public fixtures must contain synthetic or deliberately scrubbed identifiers.
Do not submit raw customer captures, private network mappings, authentication
keys, tokens, passwords, device credentials, or personally identifying data.
Existing scrubbed fixtures are sufficient for normal build and test work.

## Security changes

Every new route under `/api` is protected by the central admin bearer-key
middleware. Device-facing endpoints must remain outside that surface only
when the device protocol requires it. Never log admin keys, device authkeys,
NetBox tokens, neighbor credentials, or authorization headers.

Read [SECURITY.md](SECURITY.md) before changing authentication, firmware
serving, credential handling, or network-facing parsers.

## Submitting changes

Explain the observed problem, the behavior change, and how it was tested.
Include the exact test command and result for protocol or security changes.
Do not include generated `bin`, `obj`, `dist`, local database, or secret
configuration files.

## Developer Certificate of Origin

Every commit must include a `Signed-off-by` trailer using the contributor's
real name and an email address they control:

```text
Signed-off-by: Jane Contributor <jane@example.net>
```

The sign-off certifies the terms in [DCO](DCO). Add it with `git commit -s`.
It is a certification of origin, not a copyright assignment.

Contributors must have the right to submit everything in their change.
AI-assisted contributions are subject to the same review, testing, DCO, and
license requirements as other contributions. Do not submit generated material
that you have not reviewed or cannot license under these terms.

Contributions are licensed under `AGPL-3.0-only`, matching [LICENSE](LICENSE).
Participation follows the [Code of Conduct](CODE_OF_CONDUCT.md). Project roles
and decision-making are described in [GOVERNANCE.md](GOVERNANCE.md).
