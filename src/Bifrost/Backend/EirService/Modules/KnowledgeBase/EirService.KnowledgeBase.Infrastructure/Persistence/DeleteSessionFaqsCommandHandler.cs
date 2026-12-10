using EirService.Contracts.KnowledgeBase.DeleteSessionData;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Shared.Infrastructure.Persistence;

namespace EirService.KnowledgeBase.Infrastructure.Persistence;

public sealed class DeleteSessionFaqsCommandHandler(EirKnowledgeBaseDbContext database)
    : ICommandHandler<DeleteSessionFaqsCommand>
{
    public async Task ExecuteAsync(DeleteSessionFaqsCommand command, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await SessionDataCleanup.LockAsync(database, command.SessionId, cancellationToken);
        await database.Faqs.Where(faq => faq.SessionId == command.SessionId).ExecuteDeleteAsync(cancellationToken);
        await SessionDataCleanup.DeleteMessagesAsync(database, command.SessionId, "knowledgebase", true, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
