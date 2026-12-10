using Microsoft.EntityFrameworkCore;
using MimirService.Application.Repositories;
using MimirService.Domain.Entities;
using MimirService.Infrastructure.Persistence;
using Npgsql;
using Shared.Application.Messaging.Outbox;
using Shared.Infrastructure.Persistence.Outbox;
using Shared.Infrastructure.Persistence;

namespace MimirService.Infrastructure.Repositories;

public sealed class HelpRequestRepository(MimirRequestDbContext dbContext, TimeProvider timeProvider) : IHelpRequestRepository
{
    public Task<bool> IsSessionDeletedAsync(Guid sessionId, CancellationToken cancellationToken) =>
        dbContext.Set<DeletedSession>().AnyAsync(session => session.SessionId == sessionId, cancellationToken);
    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.Requests.AnyAsync(existing => existing.Id == id, cancellationToken);

    public async Task<IReadOnlyList<HelpRequest>> GetWaitingAsync(Guid sessionId, int generation,
        CancellationToken cancellationToken) =>
        await dbContext.Requests
            .Where(request => request.SessionId == sessionId && request.Generation == generation &&
                request.GeneralizationId == null)
            .OrderBy(request => request.ReceivedAt)
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<Generalization>> GetGeneralizationsAsync(Guid sessionId, int generation,
        CancellationToken cancellationToken) =>
        await dbContext.Generalizations
            .Where(generalization => generalization.SessionId == sessionId && generalization.Generation == generation)
            .OrderBy(generalization => generalization.CreatedAt)
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> GetGeneralizationMemberIdsAsync(Guid generalizationId,
        CancellationToken cancellationToken) =>
        await dbContext.Requests
            .Where(request => request.GeneralizationId == generalizationId)
            .Select(request => request.Id)
            .ToArrayAsync(cancellationToken);

    public Task<Generalization?> GetGeneralizationAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.Generalizations.SingleOrDefaultAsync(generalization => generalization.Id == id, cancellationToken);

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try { await dbContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (IsDeletedSession(exception)) { dbContext.ChangeTracker.Clear(); }
    }

    private static bool IsDeletedSession(DbUpdateException exception) => exception.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.CheckViolation, ConstraintName: "deleted_session_data" };

    public async Task<AddHelpRequestResult> TryAddAsync(HelpRequest request, Generalization? generalization, OutgoingMessage? reply,
        CancellationToken cancellationToken)
    {
        if (await dbContext.Requests.AnyAsync(existing => existing.Id == request.Id, cancellationToken))
            return AddHelpRequestResult.AlreadyExists;
        if (generalization is not null) dbContext.Generalizations.Add(generalization);
        dbContext.Requests.Add(request);
        if (reply is not null) dbContext.Outbox.Add(OutboxMessage.Create(reply, timeProvider.GetUtcNow()));
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return AddHelpRequestResult.Added;
        }
        catch (DbUpdateException exception) when (IsDeletedSession(exception))
        {
            dbContext.ChangeTracker.Clear();
            return AddHelpRequestResult.SessionDeleted;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_requests" })
        {
            // The original request, generalization and reply were committed together. A redelivery needs no new reply.
            dbContext.ChangeTracker.Clear();
            return AddHelpRequestResult.AlreadyExists;
        }
    }

    public async Task<(int Requests, int Generalizations)> DeleteSessionDataAsync(Guid sessionId, int? beforeGeneration,
        CancellationToken cancellationToken)
    {
        return await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            await SessionDataCleanup.LockAsync(dbContext, sessionId, cancellationToken);
            if (beforeGeneration is null)
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO deleted_sessions (\"SessionId\") VALUES ({sessionId}) ON CONFLICT DO NOTHING", cancellationToken);
            var requests = dbContext.Requests.Where(request => request.SessionId == sessionId);
            var generalizations = dbContext.Generalizations.Where(generalization => generalization.SessionId == sessionId);
            if (beforeGeneration is { } generation)
            {
                requests = requests.Where(request => request.Generation < generation);
                generalizations = generalizations.Where(generalization => generalization.Generation < generation);
            }

            // Requests reference generalizations, so they go first; the deletion and marker commit together.
            var deletedRequests = await requests.ExecuteDeleteAsync(cancellationToken);
            var deletedGeneralizations = await generalizations.ExecuteDeleteAsync(cancellationToken);
            // Mimir does not persist incoming messages in an inbox.
            if (beforeGeneration is null)
                await SessionDataCleanup.DeleteMessagesAsync(dbContext, sessionId, null, false, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (deletedRequests, deletedGeneralizations);
        });
    }
}
