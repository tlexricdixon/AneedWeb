# AneedWeb

.NET 10 Blazor Interactive Server website for A Need Static System, with Live365 playback and a public, read-only Azure SQL song catalog.

## Database

Set `ANEED_AZURE_SQL_CONNECTION` as a **server-side** environment variable (Azure App Service application setting or local development environment). The connection points at the Azure SQL `AneedCatalog` database and the `dbo.Songs` table; never commit its value. Use a SELECT-only database principal for the deployed website.

The catalog is populated separately from SAM Broadcaster's MariaDB. The public site must not connect to SAM or modify rotation/playback data. Song URLs are keyed by the stable `SamSongId`; artist routes use deterministic IDs derived from artist names by `Data/ArtistIdentity.cs`.

## Local run

```powershell
if (-not $env:ANEED_AZURE_SQL_CONNECTION) { throw "ANEED_AZURE_SQL_CONNECTION is not set" }
dotnet restore
dotnet build
dotnet run --urls http://localhost:5200
```

Visit `http://localhost:5200/library`, browse artists at `/artists`, and test the Live365 player. The catalog uses `Microsoft.Data.SqlClient`; it has no PostgreSQL requirement.

## Tests

```powershell
dotnet run --project tests/RepositoryChecks/RepositoryChecks.csproj
```

These checks cover deterministic artist IDs, SQL search escaping, pagination bounds, and missing configuration; they do not replace a live Azure SQL integration test.

## Other responsibilities

Live365 metadata and streaming remain managed by `Services/BroadcastService.cs` and the player components. `Data/feed.json` supplies website editorial/news posts. AI analysis, artist biography drafting, Ollama, CLAP import, and PostgreSQL migrations belong in the separate `AneedStaticSystem` repository and are not required to deploy AneedWeb.


## Album artwork and standalone AI

The canonical album-cover directory is `wwwroot/media/covers` (public URL `/media/covers/<filename>`). Legacy local cover URLs under `/images/media/covers/` are normalized at the catalog/broadcast boundary; no database update is required for those URLs. External HTTP(S) artwork URLs are retained. Both artwork folders were previously ignored by Git, so a clone cannot recover untracked local images.

From the repository root, inventory and safely consolidate an old local artwork folder:

```powershell
.\scripts\Consolidate-Covers.ps1
.\scripts\Consolidate-Covers.ps1 -Apply
```

The first invocation is read-only. The second copies unique artwork into the canonical directory, verifies file hashes, and removes only verified duplicates from the legacy directory. It never overwrites conflicting images; resolve any conflicts manually before removing the legacy folder. Keep a backup of local artwork and ensure the canonical directory is included in your website deployment; a clean checkout includes only tracked artwork.

`AneedWeb.sln` contains two independent application projects: `AneedWeb.csproj` and `Aneed.BabyAi.Api/Aneed.BabyAi.Api.csproj`, plus the API's separate inference test project. The website project excludes the API subtree and has no project reference to it. Website CI restores, builds and publishes only `AneedWeb.csproj`; build or run the API separately for local inference. The full solution can be built in Visual Studio for development. Website regression checks still live under `tests/RepositoryChecks`. The development-only TLex rehearsal calls a separately running loopback HTTP service via `ANEED_TLEX_ENDPOINT`; the website does not compile or launch Baby AI.
