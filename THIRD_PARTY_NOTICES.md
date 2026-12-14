# Runtime third-party notices

The preview bundles these pinned NuGet libraries. Python is used only by development verification and is not a runtime dependency.

| Library | Version | License | Source |
|---|---|---|---|
| Microsoft.Data.Sqlite / Microsoft.Data.Sqlite.Core | 10.0.12 | MIT | https://github.com/dotnet/efcore |
| SQLitePCLRaw bundle, core, native SQLite and provider packages | 2.1.12 | Apache-2.0 package license; SQLite itself is public domain | https://github.com/ericsink/SQLitePCL.raw |
| ZstdSharp.Port | 0.8.8 | MIT | https://github.com/oleg-st/ZstdSharp |

License texts are included in `licenses/`. Package identities and integrity hashes are pinned in `packages.lock.json`. The historical Python reference implementation under `tests/reference/` remains development-only and is not published with this application.
