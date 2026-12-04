# ANEED Baby AI — native .NET 10 local API

Standalone ASP.NET Core API project. **No Python scripts, Python runtime, model API, OpenAI service, or subprocesses.**

## Run

```powershell
dotnet run --project Aneed.BabyAi.Api/Aneed.BabyAi.Api.csproj
```

Configure the following environment variables with local paths to files exported from *our* Colab training runs:

- `BabyAi__CatalogPath` — `ANEED_LLM/music/tlex_music.jsonl`
- `BabyAi__ManifestPath` — `ANEED_LLM/music/tlex_music.manifest.json`
- `BabyAi__CatalogIdsPath` — optional but recommended `ANEED_LLM/runs/tlex-music-09/catalog_ids.json`

Example:
```powershell
$env:BabyAi__CatalogPath = "D:\\ANEED_LLM\\music\\tlex_music.jsonl"
$env:BabyAi__ManifestPath = "D:\\ANEED_LLM\\music\\tlex_music.manifest.json"
$env:BabyAi__CatalogIdsPath = "D:\\ANEED_LLM\\runs\\tlex-music-09\\catalog_ids.json"
dotnet run --project Aneed.BabyAi.Api/Aneed.BabyAi.Api.csproj
```

Endpoints (loopback-only; no authenticated public interface):
- `GET /health` — current artifact status
- `GET /v1/brain/status` — lobe readiness (never fakes an unavailable model)
- `GET /v1/music/similar/{aneedId}?limit=5` — actual 512-dimensional CLAP cosine retrieval
- `GET /v1/music/search?q=...&limit=10` — V13 metadata/descriptor term overlap

**Scope:** This is the first working native C# music lobe. It does not claim to load the trained scikit-learn models: their `.joblib` format is Python-specific. We must export their learned coefficients/MLP parameters and TF-IDF vocabulary into a versioned neutral representation from the *existing Colab training notebooks*, then implement and validate inference parity in .NET. No Python services, and no Python converter running at home. The conversational model must be demonstrated before exposing chat; no fake template-based 'AI' endpoint is added. SAM queue actions remain disabled.

The current repository also has an ASP.NET Core website. This folder is a **separate** executable service; do not put its endpoints in the public website. Keep its listener bound to loopback, and later add explicit authenticated integration from AneedWeb.
