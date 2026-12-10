using MimirService.Domain.Entities;
using Shared.Application.Messaging.Outbox;

namespace MimirService.Application.Repositories;

public interface IHelpRequestRepository
{
    Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken);
    Task<bool> IsSessionDeletedAsync(Guid sessionId, CancellationToken cancellationToken);

    // The returned requests are tracked, so linking one to a generalization is saved by TryAddAsync.
    Task<IReadOnlyList<HelpRequest>> GetWaitingAsync(Guid sessionId, int generation, CancellationToken cancellationToken);

    Task<IReadOnlyList<Generalization>> GetGeneralizationsAsync(Guid sessionId, int generation, CancellationToken cancellationToken);

    Task<IReadOnlyList<Guid>> GetGeneralizationMemberIdsAsync(Guid generalizationId, CancellationToken cancellationToken);

    Task<Generalization?> GetGeneralizationAsync(Guid id, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);

    Task<AddHelpRequestResult> TryAddAsync(HelpRequest request, Generalization? generalization, OutgoingMessage? reply,
        CancellationToken cancellationToken);

    Task<(int Requests, int Generalizations)> DeleteSessionDataAsync(Guid sessionId, int? beforeGeneration,
        CancellationToken cancellationToken);
}
