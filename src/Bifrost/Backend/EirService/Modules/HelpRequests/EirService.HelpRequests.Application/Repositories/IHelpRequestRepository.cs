using EirService.Contracts.HelpRequests.GetWaitingCounts;
using EirService.HelpRequests.Domain.Entities;

namespace EirService.HelpRequests.Application.Repositories;

public interface IHelpRequestRepository
{
    Task AddAsync(HelpRequest request, CancellationToken cancellationToken);
    Task<HelpRequest?> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<HelpRequest>> GetByUserIdAsync(string studentId, Guid? sessionId = null,
        CancellationToken cancellationToken = default);
    // Includes conversation messages and returns requests in queue order.
    Task<IReadOnlyList<HelpRequest>> GetForSessionAsync(Guid sessionId, int generation, CancellationToken cancellationToken);
    // A reserved request or FAQ still keeps the queue open for queue-start notifications.
    Task<bool> HasOtherPendingAsync(Guid sessionId, int generation, Guid excludedRequestId, CancellationToken cancellationToken);
    // Loads activity without conversation messages. Callers choose the ordering they need.
    Task<IReadOnlyList<HelpRequestActivity>> GetSessionActivityAsync(Guid sessionId, int generation, CancellationToken cancellationToken);
    Task<string[]> GetWaitingStudentIdsAsync(Guid sessionId, int generation, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, WaitingCounts>> GetWaitingCountsAsync(
        IReadOnlyDictionary<Guid, int> sessionGenerations, CancellationToken cancellationToken);
    Task<IReadOnlyList<HelpRequest>> GetByIdsAsync(Guid[] ids, CancellationToken cancellationToken);
    Task<IReadOnlyList<HelpRequest>> GetLinkedToFaqAsync(Guid faqId, CancellationToken cancellationToken);
    Task<bool> HasOpenAsync(Guid sessionId, int generation, string studentId, CancellationToken cancellationToken);
    Task<HelpRequest?> TakeNextAsync(Guid sessionId, int generation, string teacherId, CancellationToken cancellationToken);
}
