using EirService.HelpRequests.Application.Repositories;
using EirService.HelpRequests.Domain.Entities;

namespace EirService.HelpRequests.Application.Features.Common;

internal static class QueueWaitEstimate
{
    public static int? ForPosition(IReadOnlyList<HelpRequestActivity> requests, int requestsAhead) =>
        FromStarts(requests.Where(request => request.Status is not (HelpRequestStatus.Cancelled or HelpRequestStatus.CompletedByFaq))
            .Select(request => request.StartedAt), requestsAhead);

    public static int? ForPosition(IReadOnlyList<HelpRequest> requests, int requestsAhead) =>
        FromStarts(requests.Where(request => request.Status is not (HelpRequestStatus.Cancelled or HelpRequestStatus.CompletedByFaq))
            .Select(request => request.StartedAt), requestsAhead);

    private static int? FromStarts(IEnumerable<DateTimeOffset?> startedAt, int requestsAhead)
    {
        var starts = startedAt.Where(start => start is not null)
            .Select(start => start!.Value).Order().ToArray();
        if (starts.Length < 2) return null;

        // Use the time between the first and last starts to estimate how fast the queue moves.
        // Keep simultaneous starts in the count, since several teachers can help in parallel.
        var averageMinutesPerPosition = (starts[^1] - starts[0]).TotalMinutes / (starts.Length - 1);
        if (averageMinutesPerPosition <= 0) return null;

        return (int)Math.Ceiling(requestsAhead * averageMinutesPerPosition);
    }
}
