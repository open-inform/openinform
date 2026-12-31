# Third-party notices

OpenInform is licensed under AGPL-3.0-only; see `LICENSE`. This file inventories third-party software included in the self-contained controller archives produced by `publish.sh`. Versions below track `src/OpenInform.Server/packages.lock.json` and the runtime packs selected by the SDK.

Every archive contains this inventory, the OpenInform `LICENSE` and `NOTICE`, and the complete `licenses/` directory. The legal texts are bundled as files, not merely linked. `licenses/SOURCES.md` records the exact upstream text and package-metadata source for each component.

## Redistributed runtime software

| Package or component | Version | License | Bundled license and notice files |
| --- | --- | --- | --- |
| Microsoft.AspNetCore.OpenApi | 10.0.15 | MIT | `licenses/aspnetcore-10.0.15.LICENSE.txt`, `licenses/aspnetcore-10.0.15.THIRD-PARTY-NOTICES.txt` |
| Microsoft.OpenApi | 2.13.0 | MIT | `licenses/Microsoft.OpenApi-2.13.0.LICENSE` |
| BouncyCastle.Cryptography | 2.6.2 | MIT | `licenses/BouncyCastle.Cryptography-2.6.2.LICENSE.md` |
| Snappier | 1.3.3 | BSD-3-Clause | `licenses/Snappier-1.3.3.LICENSE` |
| Microsoft.EntityFrameworkCore, .Abstractions, .Analyzers, .Relational, .Sqlite, .Sqlite.Core, and Microsoft.Data.Sqlite.Core | 9.0.23 | MIT | `licenses/efcore-9.0.23.LICENSE.txt` |
| Microsoft.Extensions.DependencyModel | 9.0.23 | MIT | `licenses/dotnet-runtime-9.0.23.LICENSE.TXT` |
| Pomelo.EntityFrameworkCore.MySql | 9.0.0 | MIT | `licenses/Pomelo.EntityFrameworkCore.MySql-9.0.0.LICENSE` |
| MySqlConnector | 2.6.1 | MIT | `licenses/MySqlConnector-2.6.1.LICENSE` |
| SQLitePCLRaw.bundle_e_sqlite3, .config.e_sqlite3, .core, and .provider.e_sqlite3 | 3.0.5 | Apache-2.0 | `licenses/SQLitePCLRaw-3.0.5.LICENSE.TXT`, `licenses/SQLitePCLRaw-3.0.5.NOTICE.TXT` |
| SQLite native library (`e_sqlite3`) | 3.53.4 | Public domain | `licenses/SQLite.LICENSE.txt`, `licenses/SQLite-PUBLIC-DOMAIN.html` |
| Microsoft.NETCore.App runtime packs | 10.0.15 | MIT and third-party licenses identified in the notice | `licenses/dotnet-runtime-10.0.15.LICENSE.TXT`, `licenses/dotnet-runtime-10.0.15.THIRD-PARTY-NOTICES.TXT` |
| Microsoft.AspNetCore.App runtime packs | 10.0.15 | MIT and third-party licenses identified in the notice | `licenses/aspnetcore-10.0.15.LICENSE.txt`, `licenses/aspnetcore-10.0.15.THIRD-PARTY-NOTICES.txt` |

The two runtime notice files are the complete upstream texts from the `v10.0.15` tags of `dotnet/runtime` and `dotnet/aspnetcore`. `publish.sh` copies the full legal-text tree into each RID-specific output directory before creating its archive.

## Development and test software

Build, design-time, and test-only packages are not redistributed by `publish.sh` and are omitted from this inventory. This includes Microsoft.EntityFrameworkCore.Design, the .NET SDK, Microsoft.NET.Test.Sdk, xUnit, and coverlet. Their licenses still apply when obtaining and using the development toolchain.

This is a dependency inventory, not a legal opinion. Review the bundled license texts and redistribution obligations before publishing an archive.
