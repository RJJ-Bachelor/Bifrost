using Microsoft.EntityFrameworkCore;

namespace Shared.Infrastructure.Persistence;

/// <summary>Locks session writes during cleanup and removes matching messages from this module's database.</summary>
public static class SessionDataCleanup
{
    private static bool IsPostgres(DbContext database) => database.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL";

    public static Task LockAsync(DbContext database, Guid sessionId, CancellationToken cancellationToken)
    {
        if (sessionId == Guid.Empty) throw new ArgumentException("A session id is required.", nameof(sessionId));
        if (database.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Session data locks require a transaction.");
        return IsPostgres(database)
            ? database.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({$"session-data:{sessionId}"}, 0))", cancellationToken)
            : Task.CompletedTask;
    }

    public static async Task DeleteMessagesAsync(DbContext database, Guid sessionId, string? schema,
        bool inbox, CancellationToken cancellationToken)
    {
        // Remove JSON payloads containing session content. Keep session.updated inbox receipts:
        // they contain identifiers and let repeated cleanup deliveries be recognised as duplicates.
        var schemaPrefix = schema switch
        {
            null => "",
            "helprequests" => "\"helprequests\".",
            "knowledgebase" => "\"knowledgebase\".",
            _ => throw new ArgumentOutOfRangeException(nameof(schema))
        };
        var prefix = schema is null || !IsPostgres(database) ? "" : schemaPrefix;
        var session = sessionId.ToString();
        var outboxSession = IsPostgres(database)
            ? "\"Payload\"::jsonb ->> 'sessionId'" : "json_extract(\"Payload\", '$.sessionId')";
        var outboxSql = $"DELETE FROM {prefix}\"outbox\" WHERE {outboxSession} = {{0}}";
        await database.Database.ExecuteSqlRawAsync(outboxSql, [session], cancellationToken);
        if (!inbox) return;
        var inboxSession = IsPostgres(database)
            ? "\"Envelope\"::jsonb -> 'payload' ->> 'sessionId'"
            : "json_extract(\"Envelope\", '$.payload.sessionId')";
        var inboxSql = $"DELETE FROM {prefix}\"inbox\" WHERE {inboxSession} = {{0}} AND \"MessageType\" <> 'session.updated'";
        await database.Database.ExecuteSqlRawAsync(inboxSql, [session], cancellationToken);
    }
}
