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
  "history": [],
  "saveTranscript": true
}
```

Returns `{ "sessionId": "...", "speaker": "Luna", "reply": "...", "model": "..." }`.
Set `OPENAI_API_KEY` in the server's environment first. Optional
`BabyAi__LunaModel` selects an API model that your account can access,
defaulting to `gpt-6-luna`.
Luna is the character and `gpt-6-luna` is the actual OpenAI API model identifier.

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


## Opt-in conversation capture

Add `"saveTranscript": true` to a Luna request. Successful responses contain
`saved: true` and an `exchangeId`. Without that flag, nothing is saved.
Conversation exchanges are appended to an `ANEED/BabyAiLab/conversations.jsonl`
file under the running account's local application-data directory, outside Git.
Override the parent folder with `BabyAi__LabTranscriptDirectory`. Do not configure
that path inside the repository or share it publicly; messages can contain
personal information.

Each record captures the session ID, exchange ID, time, TLex input, Luna reply,
model identifier, and an initial `pending` review status. For now this captures
one caller-supplied TLex message plus the returned Luna answer, **not**
automatically generated TLex output, which does not exist yet.

To mark a saved exchange after inspection:

```powershell
$review = @{ exchangeId = "<exchangeId returned by request>"; status = "approved"; notes = "Coherent answer" } | ConvertTo-Json
Invoke-RestMethod -Uri http://127.0.0.1:5088/api/lab/review -Method Post -ContentType application/json -Body $review
```

Allowed statuses are `approved` and `rejected`. Review changes are append-only
events, not live training updates. Train only after separately exporting and
curating approved examples; do not use unreviewed conversations as truth.
The recorder itself is available only through Development routes and the
loopback API. Delete local JSONL files as desired to remove recorded chats.


## TLex V8 ONNX / native generative inference (new)

The .NET 10 API includes `NativeTLex` using ONNX Runtime and the original
Hugging Face tokenizer (via Tokenizers.DotNet). It is **not** a new pretrained
model. If weights are missing or hashes or tokenizer golden IDs disagree,
the language lobe remains unavailable and `/api/chat/message` returns 503.

**Export separately in Colab:** run the `TLex_V8_Native_ONNX_Export.ipynb`
notebook supplied in the ANEED project conversation. It loads the trained
`MyDrive/ANEED_LLM/runs/tlex-grounding-08/best.pt` and
`MyDrive/ANEED_LLM/runs/v4-lab-01/tokenizer.json`, builds an ONNX
next-token-logits model, and verifies ONNX/PyTorch argmax agreement on three
input sequences. Retrieve `TLex_V8_Native_Export.zip` from Google Drive.

Extract `model.onnx`, `tokenizer.json`, and `manifest.json` to a
directory **outside** GitHub, such as `D:\\ANEED_LLM\\tlex-v8-native`.
In the Baby AI API launch environment:

```powershell
$env:BabyAi__LanguageBundlePath = "D:\\ANEED_LLM\\tlex-v8-native"
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project Aneed.BabyAi.Api/Aneed.BabyAi.Api.csproj
```

Check `GET http://127.0.0.1:5088/api/brain/status`: the `language`
lobe should say ready. Tokenizer mismatch, missing weights, or failed ONNX
load should keep readiness false.

Generate TLex alone:
```powershell
$id = [guid]::NewGuid()
$chat = @{ sessionId=$id; message="Hello. Can we talk about music?" } | ConvertTo-Json
Invoke-RestMethod http://127.0.0.1:5088/api/chat/message -Method Post -ContentType application/json -Body $chat
```

Generate TLex **and then** ask Luna one question, optionally saving both:
```powershell
$duet = @{ sessionId=$id; message="What would you like to talk about?"; history=@(); saveTranscript=$true } | ConvertTo-Json -Depth 5
Invoke-RestMethod http://127.0.0.1:5088/api/lab/duet -Method Post -ContentType application/json -Body $duet
```

One call = one TLex answer plus one OpenAI answer, **not** unattended looping.
The recorder is opt-in, saved to JSONL outside the repo. The model uses
deterministic argmax generation for initial evaluation, bounded at 72
tokens and constrained to its original 512-token context.
It was trained on `<DJ_CONTEXT>` task prompts. Plain incoming text is
wrapped in a simple social-dialogue context and may have poor quality;
that is a limitation, not evidence of full conversational generality.

**Validation still required:** local restore/build, actual checkpoint export,
ONNX CPU/Colab parity, tokenizer golden cases, real Nitro inference speed,
and conversation review. Do not claim TLex is production-ready yet.
