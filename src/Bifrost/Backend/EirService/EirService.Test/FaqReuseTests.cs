using System.Text.Json;
using EirService.HelpRequests.Application.Features.Common;
using EirService.Contracts.HelpRequests.ApplyGeneralization;
using EirService.Contracts.Sessions.GetSessionGenerations;
using EirService.HelpRequests.Application.Features.Internal.ApplyGeneralization;
using EirService.HelpRequests.Application.Features.Internal.CanApplyGeneralization;
using EirService.HelpRequests.Domain.Entities;
using EirService.HelpRequests.Domain.ValueObjects;
using EirService.KnowledgeBase.Application.Features.Internal.RegisterGeneralization;
using EirService.Participants.Application.Features.Student.JoinSession;
using EirService.Sessions.Application.Features.Teacher.CreateSession;
using FastEndpoints;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Application.Messaging;
using Shared.Application.Messaging.Contracts;
using Shared.Domain.Notifications;

namespace EirService.Test;

public sealed partial class CommandBusTests
{
    [Theory]
    [InlineData(HelpType.Digital)]
    [InlineData(HelpType.Physical)]
    public async Task AnsweredFaqIsReusedForNewStudentsAndOnlyNotifiesThemOnce(HelpType helpType)
    {
        var (handler, payload, faqs) = await ReuseFixtureAsync(answered: true);
        var first = _requests.Saved.Single(request => request.Id == payload.HelpRequestIds[0]);
        first.AcceptFaq(first.StudentId!, DateTimeOffset.UtcNow);
        await _requests.SaveChangesAsync();
        ClearReuseMessages();
        var existingSources = _requests.Saved.Where(request => !request.IsFaq).ToArray();
        var originalSources = existingSources.ToDictionary(request => request.Id, request => JsonSerializer.Serialize(request.ToResult()));
        var newcomer = AddReuseSource(payload.SessionId, helpType);
        var joined = payload with { HelpRequestIds = [.. payload.HelpRequestIds, newcomer.Id] };

        await handler.HandleAsync(new(Guid.NewGuid(), joined), default);

        var faq = Assert.Single(faqs.Faqs);
        Assert.Equal(3, faq.HelpRequestIds.Count);
        Assert.Equal(HelpRequestStatus.AwaitingConfirmation, newcomer.Status);
        Assert.Equal(payload.GeneralizationId, newcomer.FaqAnswerId);
        Assert.Equal(helpType, newcomer.HelpType);
        Assert.Equal(new[] { "Private question", "Teacher's question", "Saved answer" }, newcomer.Messages.Select(message => message.Text.Value));
        Assert.Equal("owner", newcomer.Messages.Last().AuthorId);
        var notice = Assert.Single(_requests.Notifications, item => item.Message.EventType == NotificationEventType.FaqAnswered).Message;
        Assert.Equal((newcomer.StudentId, newcomer.Id, "AwaitingConfirmation", "FaqSuggested"),
            (notice.UserId, notice.HelpRequestId, notice.Status, notice.Change));
        Assert.Equal(NotificationDeliveryType.RealtimeOrPush, notice.DeliveryType);
        Assert.All(_requests.Notifications.Where(item => item.Message.DeliveryType == NotificationDeliveryType.RealtimeOrPush),
            item => Assert.Equal(newcomer.StudentId, item.Message.UserId));
        foreach (var existingSource in existingSources)
            Assert.Equal(originalSources[existingSource.Id], JsonSerializer.Serialize(existingSource.ToResult()));
        Assert.DoesNotContain(_requests.Outgoing, item => item.Payload is HelpRequestUpdatedIntegrationEvent update &&
            existingSources.Any(request => request.StudentId == update.StudentId));
        Assert.Equal(HelpRequestStatus.CompletedByFaq, first.Status);
        Assert.Single(_requests.Saved, request => request.IsFaq);
        var outgoingCount = _requests.Outgoing.Count;

        await handler.HandleAsync(new(Guid.NewGuid(), joined), default);
        await handler.HandleAsync(new(Guid.NewGuid(), payload), default);

        Assert.Equal(outgoingCount, _requests.Outgoing.Count);
        Assert.Equal(3, newcomer.Messages.Count);
        newcomer.RejectFaq(newcomer.StudentId!, DateTimeOffset.UtcNow);
        await _requests.SaveChangesAsync();
        ClearReuseMessages();
        await handler.HandleAsync(new(Guid.NewGuid(), joined), default);
        Assert.Equal(HelpRequestStatus.Pending, newcomer.Status);
        Assert.Equal(3, newcomer.Messages.Count);
        Assert.Empty(_requests.Outgoing);
    }

    [Fact]
    public async Task ReusingAnAnswerOnlyChangesNewlyLinkedRequests()
    {
        var (handler, payload, faqs) = await ReuseFixtureAsync(answered: false);
        var existingSources = _requests.Saved.Where(request => !request.IsFaq).ToArray();
        var originalSources = existingSources.ToDictionary(request => request.Id, request => JsonSerializer.Serialize(request.ToResult()));
        var faq = _requests.Saved.Single(request => request.IsFaq);
        var now = DateTimeOffset.UtcNow;
        faq.Reserve("owner", now);
        faq.Answer("owner", new MessageText("Saved answer"), now);
        faqs.Faqs.Single().RecordAnswer("Saved answer", "owner", now);
        await _requests.SaveChangesAsync();
        ClearReuseMessages();
        var newcomer = AddReuseSource(payload.SessionId, HelpType.Digital);

        await handler.HandleAsync(new(Guid.NewGuid(), payload with { HelpRequestIds = [.. payload.HelpRequestIds, newcomer.Id] }), default);

        Assert.Equal(HelpRequestStatus.AwaitingConfirmation, newcomer.Status);
        foreach (var existingSource in existingSources)
            Assert.Equal(originalSources[existingSource.Id], JsonSerializer.Serialize(existingSource.ToResult()));
        var notice = Assert.Single(_requests.Notifications, item => item.Message.EventType == NotificationEventType.FaqAnswered);
        Assert.Equal(newcomer.StudentId, notice.Message.UserId);
        Assert.DoesNotContain(_requests.Outgoing, item => item.Payload is HelpRequestUpdatedIntegrationEvent update &&
            existingSources.Any(request => request.StudentId == update.StudentId));
    }

    [Fact]
    public async Task UnansweredGeneralizationCanGrowWithoutCreatingAnotherQueueItem()
    {
        var (handler, payload, faqs) = await ReuseFixtureAsync(answered: false);
        var newcomer = AddReuseSource(payload.SessionId, HelpType.Digital);

        await handler.HandleAsync(new(Guid.NewGuid(), payload with { HelpRequestIds = [.. payload.HelpRequestIds, newcomer.Id] }), default);

        Assert.Equal(HelpRequestStatus.AwaitingFaq, newcomer.Status);
        Assert.Null(Assert.Single(faqs.Faqs).Answer);
        Assert.Single(_requests.Saved, request => request.IsFaq);
        Assert.Equal(3, faqs.Faqs.Single().HelpRequestIds.Count);
        Assert.DoesNotContain(_requests.Notifications, item => item.Message.EventType == NotificationEventType.FaqAnswered);
    }

    [Fact]
    public async Task JoiningAnAnsweredFaqRetriesUntilTheCanonicalAnswerIsStored()
    {
        var (handler, payload, faqs) = await ReuseFixtureAsync(answered: false);
        var faq = _requests.Saved.Single(request => request.IsFaq);
        faq.Reserve("owner", DateTimeOffset.UtcNow);
        faq.Answer("owner", new MessageText("Saved answer"), DateTimeOffset.UtcNow, new MessageText("Teacher's question"));
        foreach (var source in _requests.Saved.Where(request => !request.IsFaq))
            source.SuggestFaq(faq.Id, "owner", new MessageText("Saved answer"), DateTimeOffset.UtcNow, new MessageText("Teacher's question"));
        await _requests.SaveChangesAsync();
        ClearReuseMessages();
        var newcomer = AddReuseSource(payload.SessionId, HelpType.Digital);
        var joined = payload with { HelpRequestIds = [.. payload.HelpRequestIds, newcomer.Id] };

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(new(Guid.NewGuid(), joined), default));

        Assert.Equal(HelpRequestStatus.Pending, newcomer.Status);
        Assert.Single(newcomer.Messages);
        Assert.Empty(_requests.Outgoing);
        faqs.Faqs.Single().RecordAnswer("Saved answer", "owner", DateTimeOffset.UtcNow, "Teacher's question");
        await handler.HandleAsync(new(Guid.NewGuid(), joined), default);
        Assert.Equal(HelpRequestStatus.AwaitingConfirmation, newcomer.Status);
        Assert.Single(_requests.Notifications, item => item.Message.EventType == NotificationEventType.FaqAnswered);
    }

    [Theory]
    [InlineData("Reserved")]
    [InlineData("Cancelled")]
    [InlineData("Answered")]
    [InlineData("FollowUp")]
    public async Task ReusingAFaqPreservesUnavailableOrReopenedRequests(string state)
    {
        var (handler, payload, _) = await ReuseFixtureAsync(answered: true);
        var newcomer = AddReuseSource(payload.SessionId, HelpType.Digital);
        var now = DateTimeOffset.UtcNow;
        if (state == "Cancelled") newcomer.Cancel(newcomer.StudentId!, AuthorRole.Student, now);
        else if (state == "FollowUp")
        {
            newcomer.LinkToFaq(Guid.NewGuid(), new MessageText("Earlier question"), now);
            newcomer.SuggestFaq(newcomer.FaqAnswerId!.Value, "owner", new MessageText("Earlier answer"), now);
            newcomer.AcceptFaq(newcomer.StudentId!, now);
            newcomer.AddStudentMessage(newcomer.StudentId!, new MessageText("New follow-up"), now);
        }
        else
        {
            newcomer.Reserve("owner", now);
            if (state == "Answered") newcomer.Answer("owner", new MessageText("Individual answer"), now);
        }
        newcomer.ClearDomainEvents();
        var status = newcomer.Status;
        var messageCount = newcomer.Messages.Count;

        await handler.HandleAsync(new(Guid.NewGuid(), payload with { HelpRequestIds = [.. payload.HelpRequestIds, newcomer.Id] }), default);

        Assert.Equal(status, newcomer.Status);
        Assert.Equal(messageCount, newcomer.Messages.Count);
        Assert.Null(newcomer.FaqAnswerId);
        Assert.Empty(_requests.Outgoing);
    }

    [Fact]
    public async Task RejectingAnotherQuestionWithTheSameAnswerDoesNotBlockTheNewSuggestion()
    {
        var (handler, payload, _) = await ReuseFixtureAsync(answered: true);
        var newcomer = AddReuseSource(payload.SessionId, HelpType.Digital);
        var now = DateTimeOffset.UtcNow;
        var otherFaq = Guid.NewGuid();
        newcomer.LinkToFaq(otherFaq, new MessageText("Another question"), now);
        newcomer.SuggestFaq(otherFaq, "owner", new MessageText("Saved answer"), now);
        newcomer.RejectFaq(newcomer.StudentId!, now);
        newcomer.ClearDomainEvents();

        await handler.HandleAsync(new(Guid.NewGuid(), payload with { HelpRequestIds = [.. payload.HelpRequestIds, newcomer.Id] }), default);

        Assert.Equal(HelpRequestStatus.AwaitingConfirmation, newcomer.Status);
        Assert.Equal(payload.GeneralizationId, newcomer.FaqAnswerId);
        Assert.Equal(5, newcomer.Messages.Count);
    }

    private async Task<(RegisterGeneralizationMessageHandler Handler, GeneralizedCreatedMessage Payload,
        MemoryApplicationFaqRepository Faqs)> ReuseFixtureAsync(bool answered)
    {
        var session = await new CreateSessionCommand("owner", "Course").ExecuteAsync();
        for (var i = 1; i <= 3; i++)
            await new JoinSessionCommand(session.Code, $"reuse-student-{i}").ExecuteAsync();
        var first = AddReuseSource(session.Id, HelpType.Digital, "reuse-student-1");
        var second = AddReuseSource(session.Id, HelpType.Digital, "reuse-student-2");
        var faqs = new MemoryApplicationFaqRepository();
        var sessions = _app.Services.GetRequiredService<ICommandHandler<GetSessionGenerationsQuery, IReadOnlyDictionary<Guid, int>>>();
        var handler = new RegisterGeneralizationMessageHandler(NullLogger<RegisterGeneralizationMessageHandler>.Instance,
            faqs, faqs, TimeProvider.System, sessions, new CanApplyGeneralizationQueryHandler(_requests),
            new ApplyGeneralizationCommandHandler(_requests, _requests, TimeProvider.System, sessions));
        var payload = new GeneralizedCreatedMessage(Guid.NewGuid(), session.Id, 1, "Original question", [first.Id, second.Id]);
        await handler.HandleAsync(new(Guid.NewGuid(), payload), default);
        if (answered)
        {
            var faq = _requests.Saved.Single(request => request.IsFaq);
            var now = DateTimeOffset.UtcNow;
            faq.Reserve("owner", now);
            faq.Answer("owner", new MessageText("Saved answer"), now, new MessageText("Teacher's question"));
            foreach (var source in new[] { first, second })
                source.SuggestFaq(faq.Id, "owner", new MessageText("Saved answer"), now, new MessageText("Teacher's question"));
            faqs.Faqs.Single().RecordAnswer("Saved answer", "owner", now, "Teacher's question");
            await _requests.SaveChangesAsync();
        }
        ClearReuseMessages();
        return (handler, payload, faqs);
    }

    private HelpRequest AddReuseSource(Guid sessionId, HelpType helpType, string studentId = "reuse-student-3")
    {
        var request = HelpRequest.Create(sessionId, 1, studentId, helpType, new MessageText("Private question"), DateTimeOffset.UtcNow);
        request.ClearDomainEvents();
        _requests.Saved.Add(request);
        return request;
    }

    private void ClearReuseMessages()
    {
        _requests.Notifications.Clear();
        _requests.Outgoing.Clear();
    }
}
