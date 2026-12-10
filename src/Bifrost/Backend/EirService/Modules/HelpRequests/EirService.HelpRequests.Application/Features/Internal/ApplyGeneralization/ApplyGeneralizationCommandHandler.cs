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
            // HelpRequests may already have the teacher's answer while KnowledgeBase is still saving it.
            // Retry until that saved answer is available, so new sources receive the same answer.
            if (existingFaq.Status == HelpRequestStatus.CompletedByDigital && command.RecordedAnswer is null)
                throw new InvalidOperationException("The FAQ answer must be recorded before more requests can join it.");
            if (existingFaq.Messages.SingleOrDefault(message => message.MessageType == HelpRequestMessageType.FaqQuestion)?.Text != question)
                return false;
        }

        var now = clock.GetUtcNow();
        var changed = false;
        foreach (var request in targets.Sources.Where(request => request.CanLinkToFaq))
        {
            // A repeated delivery must not offer the same answer after the student has rejected it.
            if (command.RecordedAnswer is { } previous && request.Messages.Any(message =>
                message.MessageType == HelpRequestMessageType.FaqAnswer && message.IsRejected &&
                message.AuthorId == previous.TeacherId && message.Text.Value == previous.Text &&
                request.Messages.Any(faqQuestion => faqQuestion.MessageType == HelpRequestMessageType.FaqQuestion &&
                    faqQuestion.IsRejected && faqQuestion.SequenceNumber == message.SequenceNumber - 1 && faqQuestion.Text == question)))
                continue;
            request.LinkToFaq(command.GeneralizationId, question, now);
            // Only sources linked now need an answer; existing sources may already have responded.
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
            // Also update the FAQ row so a concurrent teacher answer detects the new source requests.
            existingFaq.RegisterFaqSourcesChanged(now);
        // Save the FAQ, source conversations and outgoing events together. A concurrent
        // source update fails this save, and the consumer retries with the latest request state.
        if (changed) await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }
}
