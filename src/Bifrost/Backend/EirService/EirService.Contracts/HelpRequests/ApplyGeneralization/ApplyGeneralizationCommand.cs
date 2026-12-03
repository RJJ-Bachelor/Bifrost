using FastEndpoints;

namespace EirService.Contracts.HelpRequests.ApplyGeneralization;

public sealed record ApplyGeneralizationCommand(
    Guid GeneralizationId,
    Guid SessionId,
    int Generation,
    string Question,
    Guid[] HelpRequestIds,
    RecordedGeneralizationAnswer? RecordedAnswer = null) : ICommand<bool>;

public sealed record RecordedGeneralizationAnswer(string Text, string TeacherId);
