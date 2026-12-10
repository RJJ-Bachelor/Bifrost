using Microsoft.EntityFrameworkCore;
using Shared.Infrastructure.Persistence;

namespace GnaService.Infrastructure.Persistence;

public sealed class SessionNotificationCleanup(GnaNotificationDbContext database)
{
    public Task DeleteAsync(Guid sessionId, CancellationToken cancellationToken) =>
        database.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
            await SessionDataCleanup.LockAsync(database, sessionId, cancellationToken);
            await database.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO deleted_sessions (\"SessionId\") VALUES ({sessionId}) ON CONFLICT DO NOTHING", cancellationToken);
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM outbox WHERE "Payload"::jsonb ->> 'notificationId' IN
                    (SELECT "Id"::text FROM notifications WHERE "SessionId" = {sessionId})
                """, cancellationToken);
            await database.Notifications.Where(notification => notification.SessionId == sessionId).ExecuteDeleteAsync(cancellationToken);
            // Gna does not persist incoming messages in an inbox.
            await SessionDataCleanup.DeleteMessagesAsync(database, sessionId, null, false, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
}
