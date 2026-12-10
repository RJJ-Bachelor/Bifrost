using EirService.HelpRequests.Domain.Entities;

namespace EirService.HelpRequests.Application.Repositories;

// Queue status and statistics need these fields, but not the conversation messages.
public sealed record HelpRequestActivity(
    Guid Id, string? StudentId, int RequestNumber, HelpType HelpType, HelpRequestStatus Status,
    string? AssignedTeacherId, DateTimeOffset QueuedAt, DateTimeOffset? StartedAt, DateTimeOffset? ClosedAt)
{
    public DateTimeOffset? ReturnedToQueueAt { get; init; }

    public bool IsOpen => Status is HelpRequestStatus.Pending or HelpRequestStatus.Active or
        HelpRequestStatus.AwaitingFaq or HelpRequestStatus.AwaitingConfirmation;
    public bool IsCompleted => Status is HelpRequestStatus.CompletedByFaq or
        HelpRequestStatus.CompletedByDigital or HelpRequestStatus.CompletedByPhysical;
    public string DisplayNumber => $"{(StudentId is null ? "FAQ" : "BF")}-{RequestNumber:D3}";
}
