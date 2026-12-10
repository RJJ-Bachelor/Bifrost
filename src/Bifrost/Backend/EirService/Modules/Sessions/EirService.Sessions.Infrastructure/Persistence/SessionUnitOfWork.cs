using EirService.Sessions.Application.Repositories;
using EirService.Sessions.Domain.DomainEvents;
using EirService.Sessions.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shared.Application.Persistence;
using Shared.Infrastructure.Persistence.UnitOfWork;
using Shared.Infrastructure.Persistence;

namespace EirService.Sessions.Infrastructure.Persistence;

public sealed class SessionUnitOfWork(EirSessionDbContext dbContext, TimeProvider timeProvider)
    : IUnitOfWork<ISessionRepository>
{
    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var generations = dbContext.ChangeTracker.Entries<Session>()
            .SelectMany(entry => entry.Entity.GetDomainEvents())
            .Select(domainEvent => domainEvent switch
            {
                SessionArchivedDomainEvent archived => (archived.SessionId, Generation: archived.PreviousGeneration),
                SessionClearedDomainEvent cleared => (cleared.SessionId, Generation: cleared.PreviousGeneration),
                SessionDeletedDomainEvent deleted => (deleted.SessionId, deleted.Generation),
                _ => (SessionId: Guid.Empty, Generation: 0)
            })
            .Where(generation => generation.Generation > 0).Distinct()
            .OrderBy(generation => generation.SessionId).ThenBy(generation => generation.Generation).ToArray();
        await using var transaction = generations.Length > 0 && dbContext.Database.CurrentTransaction is null
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        // Queue writes, FAQ creation and archive cleanup take these locks too, so they
        // cannot commit while this operation changes the generation or deletes the session.
        foreach (var sessionId in generations.Select(generation => generation.SessionId).Distinct())
            await SessionDataCleanup.LockAsync(dbContext, sessionId, cancellationToken);
        foreach (var generation in generations)
        {
            var queueKey = $"helprequests:{generation.SessionId}:{generation.Generation}";
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({queueKey}, 0))", cancellationToken);
        }
        try
        {
            await new UnitOfWork<ISessionRepository, EirSessionDbContext>(dbContext, timeProvider)
                .SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_archives_SessionId_Generation" })
        {
            // Two archives can collide on the unique index before EF detects the generation conflict.
            throw new UnitOfWorkConcurrencyException(exception);
        }
    }
}
