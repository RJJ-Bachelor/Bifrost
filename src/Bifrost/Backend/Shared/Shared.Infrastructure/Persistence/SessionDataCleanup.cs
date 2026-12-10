using Microsoft.EntityFrameworkCore;

namespace Shared.Infrastructure.Persistence;

/// <summary>Coordinates session cleanup with writes and removes persisted message copies of its content.</summary>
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
        // All outbox payloads and inbox envelopes are JSON. Keep lifecycle receipts, which
        // contain only identifiers, including the receipt currently executing this cleanup.
        if (schema is not (null or "helprequests" or "knowledgebase"))
            throw new ArgumentOutOfRangeException(nameof(schema));
        var prefix = schema is null || !IsPostgres(database) ? "" : $"\"{schema}\".";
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
