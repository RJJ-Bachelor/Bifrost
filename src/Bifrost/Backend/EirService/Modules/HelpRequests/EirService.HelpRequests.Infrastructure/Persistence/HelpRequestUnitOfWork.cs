using EirService.Contracts.Sessions.GetSessionGenerations;
using FastEndpoints;
using EirService.Contracts.Exceptions;
using EirService.HelpRequests.Application.Repositories;
using EirService.HelpRequests.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shared.Application.Persistence;
using Shared.Infrastructure.Persistence.UnitOfWork;
using Shared.Infrastructure.Persistence;

namespace EirService.HelpRequests.Infrastructure.Persistence;

public sealed class HelpRequestUnitOfWork(EirRequestDbContext dbContext, TimeProvider timeProvider)
    : IUnitOfWork<IHelpRequestRepository>
{
    // Domain event handlers query other modules before this transaction commits.
    // Limit waiting writers so those queries can still get connections from the shared pool.
    private static readonly SemaphoreSlim WriteSlots = new(8, 8);

    internal static async Task<IDisposable> EnterWriteAsync(CancellationToken cancellationToken)
    {
        await WriteSlots.WaitAsync(cancellationToken);
        return new WriteSlot();
    }

    private sealed class WriteSlot : IDisposable
    {
        public void Dispose() => WriteSlots.Release();
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var queuesToLock = dbContext.ChangeTracker.Entries<HelpRequest>()
            .Where(entry => entry.State == EntityState.Added || entry.Entity.GetDomainEvents().Count > 0)
            .Select(entry => (entry.Entity.SessionId, entry.Entity.Generation)).Distinct()
            .OrderBy(queue => queue.SessionId).ThenBy(queue => queue.Generation).ToArray();
        using var writeSlot = queuesToLock.Length > 0 && dbContext.Database.CurrentTransaction is null
            ? await EnterWriteAsync(cancellationToken) : null;
        await using var transaction = queuesToLock.Length > 0 && dbContext.Database.CurrentTransaction is null
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        // Use the same locks as session clearing, deletion and queue reservation.
        foreach (var sessionId in queuesToLock.Select(queue => queue.SessionId).Distinct())
            await SessionDataCleanup.LockAsync(dbContext, sessionId, cancellationToken);
        foreach (var queue in queuesToLock)
        {
            var queueKey = $"helprequests:{queue.SessionId}:{queue.Generation}";
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({queueKey}, 0))", cancellationToken);
        }
        if (queuesToLock.Length > 0)
        {
            // The generation may have changed while this writer was waiting for the lock.
            var generations = await new GetSessionGenerationsQuery(queuesToLock.Select(queue => queue.SessionId).Distinct().ToArray())
                .ExecuteAsync(cancellationToken);
            if (queuesToLock.Any(queue => !generations.TryGetValue(queue.SessionId, out var current) || current != queue.Generation))
                throw new OperationConflictException("The session generation changed. Refresh and try again.");
        }
        // Adding a message alone does not update the request row. Touch QueuedAt so PostgreSQL
        // advances its xmin concurrency token and a competing request update detects the change.
        foreach (var entry in dbContext.ChangeTracker.Entries<HelpRequest>()
            .Where(entry => entry.State == EntityState.Unchanged && entry.Entity.GetDomainEvents().Count > 0))
            entry.Property(request => request.QueuedAt).IsModified = true;
        try
        {
            await new UnitOfWork<IHelpRequestRepository, EirRequestDbContext>(dbContext, timeProvider).SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        catch (UnitOfWorkConcurrencyException)
        {
            throw new OperationConflictException("The request changed during this operation. Refresh and try again.");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_HelpRequest_OneOpenPerStudent" })
        {
            throw new OperationConflictException("You already have an open request in this session.");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_HelpRequestMessage_HelpRequestId_SequenceNumber" })
        {
            throw new OperationConflictException("A message was added concurrently. Refresh and try again.");
        }
    }
}
