using EirService.Contracts.HelpRequests.ApplyGeneralization;
using EirService.Contracts.Sessions.GetSessionGenerations;
using EirService.HelpRequests.Application.Features.Common;
using EirService.HelpRequests.Application.Repositories;
using EirService.HelpRequests.Domain.Entities;
using EirService.HelpRequests.Domain.ValueObjects;
using FastEndpoints;
using Shared.Application.Persistence;

namespace EirService.HelpRequests.Application.Features.Internal.ApplyGeneralization;

public sealed class ApplyGeneralizationCommandHandler(
    IHelpRequestRepository repository,
    IUnitOfWork<IHelpRequestRepository> unitOfWork,
    TimeProvider clock,
    ICommandHandler<GetSessionGenerationsQuery, IReadOnlyDictionary<Guid, int>> sessionGenerations)
    : ICommandHandler<ApplyGeneralizationCommand, bool>
{
    public async Task<bool> ExecuteAsync(ApplyGeneralizationCommand command, CancellationToken cancellationToken)
    {
        if (command.GeneralizationId == Guid.Empty || command.SessionId == Guid.Empty || command.Generation < 1 ||
            string.IsNullOrWhiteSpace(command.Question) || command.Question.Trim().Length > MessageText.MaxLength)
            return false;

        var generations = await sessionGenerations.ExecuteAsync(new GetSessionGenerationsQuery([command.SessionId]), cancellationToken);
        if (!generations.TryGetValue(command.SessionId, out var current) || current != command.Generation)
            return false;

        var targets = await GeneralizationTargets.FindAsync(repository, command.GeneralizationId, command.SessionId,
            command.Generation, command.HelpRequestIds, cancellationToken);
        if (targets is null) return false;

        var question = new MessageText(command.Question.Trim());
        var existingFaq = targets.ExistingFaq;
        if (existingFaq is not null)
        {
            // The teacher's answer can reach HelpRequests before KnowledgeBase records it.
            // Retry the delivery so late joiners are notified only after the canonical answer exists.
            if (existingFaq.Status == HelpRequestStatus.CompletedByDigital && command.RecordedAnswer is null)
                throw new InvalidOperationException("The FAQ answer must be recorded before more requests can join it.");
            if (existingFaq.Messages.SingleOrDefault(message => message.MessageType == HelpRequestMessageType.FaqQuestion)?.Text != question)
                return false;
        }

        var now = clock.GetUtcNow();
        var changed = false;
        foreach (var request in targets.Sources.Where(request => request.CanLinkToFaq))
        {
            // A replay must not offer an answer again after the student has rejected it.
            if (command.RecordedAnswer is { } previous && request.Messages.Any(message =>
                message.MessageType == HelpRequestMessageType.FaqAnswer && message.IsRejected &&
                message.AuthorId == previous.TeacherId && message.Text.Value == previous.Text &&
                request.Messages.Any(faqQuestion => faqQuestion.MessageType == HelpRequestMessageType.FaqQuestion &&
                    faqQuestion.IsRejected && faqQuestion.SequenceNumber == message.SequenceNumber - 1 && faqQuestion.Text == question)))
                continue;
            request.LinkToFaq(command.GeneralizationId, question, now);
            // Offer the recorded answer only to requests linked by this delivery.
            if (command.RecordedAnswer is { } recorded)
                request.SuggestFaq(command.GeneralizationId, recorded.TeacherId, new MessageText(recorded.Text), now,
                    question, answerRecorded: true);
            changed = true;
        }

        if (existingFaq is null)
        {
            await repository.AddAsync(HelpRequest.CreateFaq(command.GeneralizationId, command.SessionId,
                command.Generation, question, now), cancellationToken);
            changed = true;
        }
        else if (changed)
            // Include the FAQ's concurrency token: answering and extending it must not lose a late joiner.
            existingFaq.RegisterFaqSourcesChanged(now);
        // Commit the FAQ, source conversations and their outbox events together. Source xmin
        // conflicts propagate so the consumer retries against the latest request state.
        if (changed) await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }
}
