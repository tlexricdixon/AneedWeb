# TLex V8 ↔ OpenAI Luna rehearsal

Development-only Blazor page: `/tlex-luna`. This connects to the real OpenAI Responses API
using `gpt-6-luna` by default, without changing ANEED's existing DJ Studio or SAM
playback. Each browser circuit has isolated in-memory conversation state (maximum
24 messages), and a human must initiate each request. There is no autonomous loop.

## Setup

1. Register the scoped `TLexLunaRehearsal` in `Program.cs`:
   `builder.Services.AddScoped<TLexLunaRehearsal>();`
   and an `AddHttpClient("TLexLocal", ...)` with a reasonable timeout.
2. Set `OPENAI_API_KEY` in the process environment, restart Visual Studio, and run
   `ASPNETCORE_ENVIRONMENT=Development`.
3. Browse to `/tlex-luna`. Type a TLex test message and click **Send TLex message to Luna**.
   Luna's reply comes from the OpenAI API. You can paste TLex's next text manually.
4. For fully local generative TLex, export V8 and run a loopback HTTP inference adapter.
   Set `ANEED_TLEX_ENDPOINT=http://127.0.0.1:PORT/generate`. The required wire
   contract is `POST {"prompt":"TLex: ...\\nLuna: ...","max_new_tokens":96}`
   returning `{"text":"..."}`. **The V8 ONNX export and this adapter are not
   part of this commit**, so don't claim autonomous V8 conversation works yet.
5. Optional: `ANEED_LUNA_MODEL=gpt-6-luna` (must be accessible on your API account).

The page is nonfunctional in Production; the service independently enforces that
restriction. API keys remain in environment variables, never source control.
Only a loopback URL is allowed for the optional local TLex service.
OpenAI API calls are billable and the API does not automatically share this ChatGPT
conversation or its identity with Luna. The app defines Luna's own conversational role.

## Remaining work

- Export the tested V8 best checkpoint to ONNX, including tokenizer metadata.
- Build and test the actual C# autoregressive token generation adapter.
- Add automated build and integration tests against a local stub and a fake API.
- Inspect the existing `DjGroupRoom` / `Studio.razor` code before any merge:
  the current default branch appears to contain inconsistent declarations and
  signatures; this branch does not alter that legacy studio code.
- Add authentication, per-user usage controls, auditability and moderation before
  ever considering a public endpoint.
