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

## Native inference

Default URL: `http://127.0.0.1:5088`. `/health` is liveness; `/api/brain/status` reports capabilities and model readiness. Set `BabyAi__EmotionPath` and `BabyAi__IntentPath` to v1 JSON exports. See [Colab export cell and format](COLAB-EXPORT.md). Restart after installing artifacts. CPU is default. `BabyAi__PreferGpu=true` optionally uses ILGPU CUDA for dense transforms; missing driver/device falls back to CPU. TF-IDF, cosine retrieval and orchestration are CPU operations. No proven TLex generator/tokenizer is bundled.

- `GET /api/music/similar/{aneedId}?limit=5` and `GET /api/music/search?q=artist&limit=10`: ranked catalog matches. Limits 1–25. Search is lexical, not generative.
- `POST /api/brain/infer`: e.g. `{"operation":"emotion","aneedId":"00000000-0000-0000-0000-000000000001"}`. `lookup`, `similar`, and `emotion` take recording UUIDs; `intent` and `search` take `text`. Optional `sessionId` UUID and `limit`. Success returns `{operation,sessionId,aneedId,songs,predictions}`. Each prediction carries label, meaning, probability and threshold decision. No dialogue or persistent listener state. SAM IDs are not recording IDs.
- `POST /api/chat/message`: `{sessionId,message}`; valid requests return 503 until a verified native generative lobe exists. No external fallback.
- Semantic errors use `{code,message}` with 400 for invalid requests, 404 for unknown recordings and 503 for unavailable lobes. Invalid JSON/types are rejected by ASP.NET Core. No playback/queue operations exist.

Run `dotnet test tests/Aneed.BabyAi.Tests` for native fixture coverage. Real-weight checks require the original catalog/manifest and notebook-generated portable exports with reference predictions. Keep private catalogs and weights outside the source tree.

The current repository also has an ASP.NET Core website. This folder is a **separate** executable service; do not put its endpoints in the public website. Keep its listener bound to loopback, and later add explicit authenticated integration from AneedWeb.
