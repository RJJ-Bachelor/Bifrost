using EirService.Contracts.HelpRequests.HandleSessionChange;
using EirService.HelpRequests.Application.Repositories;
using FastEndpoints;
using Microsoft.Extensions.Logging;

namespace EirService.HelpRequests.Application.Features.Internal.HandleSessionChange;

public sealed class HandleSessionChangeCommandHandler(
    IArchivedConversationRepository repository,
    ILogger<HandleSessionChangeCommandHandler> logger) : ICommandHandler<HandleSessionChangeCommand>
{
    public async Task ExecuteAsync(HandleSessionChangeCommand command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command.EventType == SessionChangeType.Deleted)
        {
            await repository.DeleteSessionAsync(command.SessionId, cancellationToken);
            logger.LogInformation("Deleted all requests and archived conversations for session {SessionId}, across all generations. Event {EventId} at {UpdatedAtUtc}.",
                command.SessionId, command.EventId, command.UpdatedAtUtc);
        }
        if (command.EventType == SessionChangeType.Archived)
        {
            if (command.SessionId == Guid.Empty || command.PreviousGeneration is not { } generation || generation < 1 || generation != command.Generation - 1)
                throw new ArgumentException("An archive event requires a preceding generation.", nameof(command));
            await repository.ArchiveQueueAsync(command.SessionId, generation, cancellationToken);
        }
    }
}
