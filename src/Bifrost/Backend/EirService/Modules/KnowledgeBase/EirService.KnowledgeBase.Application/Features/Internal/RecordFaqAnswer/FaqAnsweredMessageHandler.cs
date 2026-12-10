using EirService.Contracts.KnowledgeBase.RecordFaqAnswer;
using FastEndpoints;
using EirService.Contracts.Sessions.GetSessionGenerations;
using Microsoft.Extensions.Logging;
using Shared.Application.Messaging;
using Shared.Application.Messaging.Contracts;

namespace EirService.KnowledgeBase.Application.Features.Internal.RecordFaqAnswer;

public sealed class FaqAnsweredMessageHandler(ICommandHandler<RecordFaqAnswerCommand> commands,
    ICommandHandler<GetSessionGenerationsQuery, IReadOnlyDictionary<Guid, int>> sessions,
    ILogger<FaqAnsweredMessageHandler> logger)
    : IMessageHandler<FaqAnsweredIntegrationEvent>
{
    public async Task HandleAsync(MessageEnvelope<FaqAnsweredIntegrationEvent> message, CancellationToken cancellationToken)
    {
        var answer = message.Payload;
        if (answer.FaqId == Guid.Empty || answer.SessionId == Guid.Empty || answer.Generation < 1 ||
            string.IsNullOrWhiteSpace(answer.Answer) || answer.Answer.Length > 4000 ||
            string.IsNullOrWhiteSpace(answer.TeacherId) || answer.TeacherId.Length > 100 ||
            answer.Question is { Length: > 4000 })
            throw new MessageRejectedException("The FAQ answer has invalid identifiers, generation or text.");
        if (!(await sessions.ExecuteAsync(new([answer.SessionId]), cancellationToken)).ContainsKey(answer.SessionId))
        {
            logger.LogDebug("Ignored FAQ answer message {MessageId} for missing session {SessionId}.",
                message.Id, answer.SessionId);
            return;
        }
        await commands.ExecuteAsync(new(answer.FaqId, answer.SessionId, answer.Generation, answer.Answer,
            answer.TeacherId, answer.AnsweredAt, answer.Question), cancellationToken);
    }
}
