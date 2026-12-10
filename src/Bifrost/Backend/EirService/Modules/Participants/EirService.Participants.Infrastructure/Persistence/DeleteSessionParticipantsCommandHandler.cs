using EirService.Contracts.Participants.DeleteSessionData;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Shared.Infrastructure.Persistence;

namespace EirService.Participants.Infrastructure.Persistence;

public sealed class DeleteSessionParticipantsCommandHandler(EirParticipantDbContext database)
    : ICommandHandler<DeleteSessionParticipantsCommand>
{
    public async Task ExecuteAsync(DeleteSessionParticipantsCommand command, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await SessionDataCleanup.LockAsync(database, command.SessionId, cancellationToken);
        await database.Participants.Where(participant => participant.SessionId == command.SessionId)
            .ExecuteDeleteAsync(cancellationToken);
        // Identity transfer codes belong to the user, not to this session.
        await transaction.CommitAsync(cancellationToken);
    }
}
