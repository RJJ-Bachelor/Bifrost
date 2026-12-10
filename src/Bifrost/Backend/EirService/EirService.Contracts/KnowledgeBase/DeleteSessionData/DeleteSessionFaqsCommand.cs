using FastEndpoints;

namespace EirService.Contracts.KnowledgeBase.DeleteSessionData;

public sealed record DeleteSessionFaqsCommand(Guid SessionId) : ICommand;
