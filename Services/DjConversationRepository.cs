using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace AneedWeb.Services;

public sealed record DjGeneratedReply(string Text, string Model, string? ResponseId,
    int? InputTokens, int? OutputTokens, int? TotalTokens);

/// <summary>Archives accepted live DJ turns in the existing AI schema. Never modifies historical drafts.</summary>
public sealed class DjConversationRepository(ILogger<DjConversationRepository> logger)
{
    private const string PromptVersion = "live-radio-v1";

    public async Task SaveTurnAsync(Guid conversationId, VerifiedMusicContext context, string characterName,
        int sequence, DjGeneratedReply reply, string input, DateTimeOffset publishedAt)
    {
        if (context.AneedId is not Guid aneedId || aneedId == Guid.Empty)
        {
            logger.LogWarning("DJ archive skipped: unresolved ANEED ID for session {SessionId}, SAM song {SamSongId}.", conversationId, context.SamSongId);
            return;
        }

        await WithConnectionAsync(conversationId, async (connection, token) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(token);
            var songContext = JsonSerializer.Serialize(new
            {
                source = "live_radio", sam_song_id = context.SamSongId, aneed_id = aneedId,
                artist = context.Artist, title = context.Title, music_context = context
            });
            await using (var command = new NpgsqlCommand("""
                INSERT INTO ai.conversations (conversation_id, aneed_id, song_context, status, created_at)
                VALUES (@conversation, @aneed, @context, 'active', @at)
                ON CONFLICT (conversation_id) DO NOTHING
                """, connection, transaction))
            {
                command.Parameters.AddWithValue("conversation", conversationId);
                command.Parameters.AddWithValue("aneed", aneedId);
                command.Parameters.AddWithValue("context", NpgsqlDbType.Jsonb, songContext);
                command.Parameters.AddWithValue("at", publishedAt.ToUniversalTime());
                await command.ExecuteNonQueryAsync(token);
            }
            // Only the matching live session can receive new messages; lock its row for idempotency.
            await using (var command = new NpgsqlCommand("""
                SELECT conversation_id FROM ai.conversations
                WHERE conversation_id = @conversation AND aneed_id = @aneed
                  AND song_context->>'source' = 'live_radio' AND status = 'active'
                FOR UPDATE
                """, connection, transaction))
            {
                command.Parameters.AddWithValue("conversation", conversationId);
                command.Parameters.AddWithValue("aneed", aneedId);
                if (await command.ExecuteScalarAsync(token) is null)
                    throw new InvalidOperationException("Live conversation identity or status mismatch.");
            }
            await using (var command = new NpgsqlCommand("""
                SELECT 1 FROM ai.messages WHERE conversation_id = @conversation AND sequence_number = @sequence
                """, connection, transaction))
            {
                command.Parameters.AddWithValue("conversation", conversationId);
                command.Parameters.AddWithValue("sequence", sequence);
                if (await command.ExecuteScalarAsync(token) is not null) return;
            }
            Guid characterId;
            await using (var command = new NpgsqlCommand("""
                SELECT character_id FROM ai.characters WHERE name = @name AND is_active AND character_type = 'dj'
                """, connection, transaction))
            {
                command.Parameters.AddWithValue("name", characterName);
                if (await command.ExecuteScalarAsync(token) is not Guid id)
                    throw new InvalidOperationException("Active DJ character not found.");
                characterId = id;
            }
            var generationId = Guid.NewGuid();
            var inputContext = JsonSerializer.Serialize(new
            {
                source = "live_radio", speaker = characterName, sequence_number = sequence,
                input, usage_reported = new { input_tokens = reply.InputTokens, output_tokens = reply.OutputTokens, total_tokens = reply.TotalTokens }
            });
            await using (var command = new NpgsqlCommand("""
                INSERT INTO ai.generation_runs
                    (generation_id, conversation_id, provider, model_id, prompt_version, input_context, status,
                     provider_request_id, prompt_tokens, output_tokens, total_tokens, created_at, completed_at)
                VALUES (@generation, @conversation, 'openai', @model, @version, @context, 'completed',
                    @response, @input, @output, @total, @at, @at)
                """, connection, transaction))
            {
                command.Parameters.AddWithValue("generation", generationId);
                command.Parameters.AddWithValue("conversation", conversationId);
                command.Parameters.AddWithValue("model", reply.Model);
                command.Parameters.AddWithValue("version", PromptVersion);
                command.Parameters.AddWithValue("context", NpgsqlDbType.Jsonb, inputContext);
                command.Parameters.AddWithValue("response", NpgsqlDbType.Text, (object?)reply.ResponseId ?? DBNull.Value);
                command.Parameters.AddWithValue("input", reply.InputTokens ?? 0);
                command.Parameters.AddWithValue("output", reply.OutputTokens ?? 0);
                command.Parameters.AddWithValue("total", reply.TotalTokens ?? 0);
                command.Parameters.AddWithValue("at", publishedAt.ToUniversalTime());
                await command.ExecuteNonQueryAsync(token);
            }
            await using (var command = new NpgsqlCommand("""
                INSERT INTO ai.messages
                    (conversation_id, generation_id, character_id, sequence_number, message_text, status, created_at)
                VALUES (@conversation, @generation, @character, @sequence, @text, 'published', @at)
                """, connection, transaction))
            {
                command.Parameters.AddWithValue("conversation", conversationId);
                command.Parameters.AddWithValue("generation", generationId);
                command.Parameters.AddWithValue("character", characterId);
                command.Parameters.AddWithValue("sequence", sequence);
                command.Parameters.AddWithValue("text", reply.Text);
                command.Parameters.AddWithValue("at", publishedAt.ToUniversalTime());
                await command.ExecuteNonQueryAsync(token);
            }
            await transaction.CommitAsync(token);
            logger.LogInformation("Archived DJ message {Sequence} for session {SessionId}.", sequence, conversationId);
        });
    }

    public Task EndAsync(Guid conversationId, string status) =>
        WithConnectionAsync(conversationId, async (connection, token) =>
        {
            await using var command = new NpgsqlCommand("""
                UPDATE ai.conversations SET status = @status, ended_at = now()
                WHERE conversation_id = @conversation AND song_context->>'source' = 'live_radio' AND status = 'active'
                """, connection);
            command.Parameters.AddWithValue("status", status);
            command.Parameters.AddWithValue("conversation", conversationId);
            await command.ExecuteNonQueryAsync(token);
        });

    private async Task WithConnectionAsync(Guid conversationId, Func<NpgsqlConnection, CancellationToken, Task> action)
    {
        try
        {
            var connectionString = Environment.GetEnvironmentVariable("ANEED_POSTGRES");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                logger.LogWarning("DJ archive unavailable: ANEED_POSTGRES is not configured.");
                return;
            }
            var settings = new NpgsqlConnectionStringBuilder(connectionString)
            {
                Timeout = 3, CommandTimeout = 3
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await using var connection = new NpgsqlConnection(settings.ConnectionString);
            await connection.OpenAsync(timeout.Token);
            await action(connection, timeout.Token);
        }
        catch (Exception exception)
        {
            // Never expose the connection string or prompt in diagnostics; playback continues.
            logger.LogWarning("DJ archive write failed for session {SessionId} ({ErrorType}, SQL state {SqlState}).",
                conversationId, exception.GetType().Name, (exception as PostgresException)?.SqlState);
        }
    }
}
