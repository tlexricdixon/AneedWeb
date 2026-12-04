# TLex ↔ Luna lab (native API branch)

This development-only capability lives in the existing **Aneed.BabyAi.Api**
.NET 10 executable, not in AneedWeb's website or DJ Studio.

The native read-only music / emotion / intent lobes are unchanged.
TLex generative inference is still unavailable until a verified V8 ONNX
checkpoint, tokenizer and C# autoregressive generator are added.
`POST /api/chat/message` intentionally continues returning 503.

## What works in this patch

`POST http://127.0.0.1:5088/api/lab/luna` with JSON:

```json
{
  "sessionId": "fbc934ca-7870-4f1b-8ab0-c9c1bec6e9cd",
  "message": "Hi Luna, I'm TLex. I'm learning how to talk about music.",
  "history": []
}
```

Returns `{ "sessionId": "...", "speaker": "Luna", "reply": "...", "model": "..." }`.
Set `OPENAI_API_KEY` in the server's environment first. Optional
`BabyAi__LunaModel` selects an API model that your account can access,
defaulting to the existing ANEED DJ Studio choice `gpt-5.4-mini`.
The "Luna" name is a *character*, not an assumed API model identifier.

This is **not** an autonomous two-model loop. You can send TLex's output to
Luna manually now, and wire actual local TLex generation later. No model
weights are uploaded or sourced from OpenAI; your model remains yours.
The route is only mapped in Development and the API listener stays loopback-only.
No web CORS, public exposure, persistent chat, queue or playback actions.
Calls to OpenAI are billable. Set a usage budget and do not commit the API key.

## Local smoke test

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:OPENAI_API_KEY = "<set-locally-not-in-source-control>"
dotnet run --project Aneed.BabyAi.Api/Aneed.BabyAi.Api.csproj
```

From a second terminal:

```powershell
$body = @{ sessionId = [guid]::NewGuid(); message = "Hello Luna, I'm TLex."; history = @() } | ConvertTo-Json
Invoke-RestMethod http://127.0.0.1:5088/api/lab/luna -Method Post -ContentType application/json -Body $body
```

Build and validate locally before merge. This patch is API-only and doesn't
alter website components. No live OpenAI request or dotnet build has been run
inside the GitHub connector.
