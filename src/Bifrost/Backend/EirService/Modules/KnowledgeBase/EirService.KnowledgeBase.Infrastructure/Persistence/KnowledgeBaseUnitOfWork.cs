using EirService.Contracts.Exceptions;
using EirService.Contracts.Sessions.GetSessionGenerations;
using EirService.KnowledgeBase.Application.Repositories;
using EirService.KnowledgeBase.Domain.Entities;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Shared.Application.Persistence;
using Shared.Infrastructure.Persistence.UnitOfWork;
using Shared.Infrastructure.Persistence;

namespace EirService.KnowledgeBase.Infrastructure.Persistence;

public sealed class KnowledgeBaseUnitOfWork(EirKnowledgeBaseDbContext dbContext, TimeProvider timeProvider,
    ICommandHandler<GetSessionGenerationsQuery, IReadOnlyDictionary<Guid, int>> sessions)
    : IUnitOfWork<IFaqRepository>
{
    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // A teacher can create a FAQ only in the current generation. A delayed answer
        // may still complete an existing FAQ from an archived generation.
        var generationsToLock = dbContext.ChangeTracker.Entries<FaqAnswer>()
            .Where(entry => entry.State == EntityState.Added && entry.Entity.Answer is not null &&
                entry.Entity.HelpRequestIds.Count == 0)
            .Select(entry => (entry.Entity.SessionId, entry.Entity.Generation)).Distinct()
            .OrderBy(faq => faq.SessionId).ThenBy(faq => faq.Generation).ToArray();
        var sessionsToLock = dbContext.ChangeTracker.Entries<FaqAnswer>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified || entry.Entity.GetDomainEvents().Count > 0)
            .Select(entry => entry.Entity.SessionId).Distinct().Order().ToArray();
        await using var transaction = sessionsToLock.Length > 0 && dbContext.Database.CurrentTransaction is null
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        foreach (var sessionId in sessionsToLock)
            await SessionDataCleanup.LockAsync(dbContext, sessionId, cancellationToken);
        var currentGenerations = sessionsToLock.Length > 0
            ? await sessions.ExecuteAsync(new(sessionsToLock), cancellationToken) : new Dictionary<Guid, int>();
        if (sessionsToLock.Any(sessionId => !currentGenerations.ContainsKey(sessionId)))
        {
            if (generationsToLock.Length > 0)
                throw new OperationConflictException("The session no longer exists.");
            // Discard the FAQ changes but leave the inbox receipt tracked, so the receiver
            // can mark this delayed message as handled after the session was deleted.
            foreach (var entry in dbContext.ChangeTracker.Entries<FaqAnswer>().ToArray())
                entry.State = EntityState.Detached;
            return;
        }
        foreach (var generation in generationsToLock)
        {
            var queueKey = $"helprequests:{generation.SessionId}:{generation.Generation}";
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({queueKey}, 0))", cancellationToken);
        }
        if (generationsToLock.Length > 0)
        {
            if (generationsToLock.Any(faq => !currentGenerations.TryGetValue(faq.SessionId, out var current) || current != faq.Generation))
                throw new OperationConflictException("The session generation changed. Refresh and try again.");
        }

        await new UnitOfWork<IFaqRepository, EirKnowledgeBaseDbContext>(dbContext, timeProvider)
            .SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }
}
