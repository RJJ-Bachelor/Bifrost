using FastEndpoints;

namespace EirService.Contracts.Participants.DeleteSessionData;

public sealed record DeleteSessionParticipantsCommand(Guid SessionId) : ICommand;
