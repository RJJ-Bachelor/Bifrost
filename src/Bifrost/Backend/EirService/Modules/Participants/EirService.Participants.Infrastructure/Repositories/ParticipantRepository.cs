using EirService.Participants.Application.Repositories;
using EirService.Participants.Domain.Entities;
using EirService.Participants.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using FastEndpoints;
using EirService.Contracts.Sessions.GetSessionGenerations;
using EirService.Contracts.Exceptions;
using Shared.Infrastructure.Persistence;

namespace EirService.Participants.Infrastructure.Repositories;

public sealed class ParticipantRepository(EirParticipantDbContext dbContext) : IParticipantRepository
{
    // Each join holds a connection while checking Sessions through another context.
    // Limit concurrent joins so that check can still get a connection from the shared pool.
    private static readonly SemaphoreSlim JoinSlots = new(8, 8);

    public async Task JoinAsync(SessionParticipant participant, CancellationToken cancellationToken)
    {
        await JoinSlots.WaitAsync(cancellationToken);
        try { await JoinCoreAsync(participant, cancellationToken); }
        finally { JoinSlots.Release(); }
    }

    private async Task JoinCoreAsync(SessionParticipant participant, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await SessionDataCleanup.LockAsync(dbContext, participant.SessionId, cancellationToken);
        var sessions = await new GetSessionGenerationsQuery([participant.SessionId]).ExecuteAsync(cancellationToken);
        if (!sessions.ContainsKey(participant.SessionId))
            throw new OperationConflictException("The session no longer exists.");
        var existing = await dbContext.Participants.SingleOrDefaultAsync(member => member.SessionId == participant.SessionId &&
            member.SubjectId == participant.SubjectId && member.Role == participant.Role, cancellationToken);
        if (existing is not null)
        {
            existing.UpdateDisplayName(participant.DisplayName);
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }
        dbContext.Participants.Add(participant);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_session_participants" })
        {
            // Reload the membership saved by the other join instead of replacing it.
            dbContext.ChangeTracker.Clear();
            await transaction.RollbackAsync(cancellationToken);
            await transaction.DisposeAsync();
            await JoinCoreAsync(participant, cancellationToken);
        }
    }

    public Task<bool> IsParticipantAsync(Guid sessionId, string subjectId, ParticipantRole role, CancellationToken cancellationToken) =>
        dbContext.Participants.AsNoTracking().AnyAsync(participant => participant.SessionId == sessionId &&
            participant.SubjectId == subjectId && participant.Role == role, cancellationToken);

    public Task<Guid[]> GetSessionIdsAsync(string subjectId, ParticipantRole role, CancellationToken cancellationToken) =>
        dbContext.Participants.AsNoTracking().Where(participant => participant.SubjectId == subjectId && participant.Role == role)
            .Select(participant => participant.SessionId).ToArrayAsync(cancellationToken);

    public Task<string[]> GetParticipantIdsAsync(Guid sessionId, CancellationToken cancellationToken) =>
        dbContext.Participants.AsNoTracking().Where(participant => participant.SessionId == sessionId)
            .Select(participant => participant.SubjectId).Distinct().OrderBy(subjectId => subjectId).ToArrayAsync(cancellationToken);

    public Task<string[]> GetSubjectIdsAsync(Guid sessionId, ParticipantRole role, CancellationToken cancellationToken) =>
        dbContext.Participants.AsNoTracking().Where(participant => participant.SessionId == sessionId && participant.Role == role)
            .OrderBy(participant => participant.SubjectId).Select(participant => participant.SubjectId).ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<SessionParticipant>> GetTeachersAsync(Guid[] sessionIds, CancellationToken cancellationToken) =>
        await dbContext.Participants.AsNoTracking().Where(participant => sessionIds.Contains(participant.SessionId) &&
            participant.Role == ParticipantRole.Teacher).ToArrayAsync(cancellationToken);
}
