using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using EirService.Contracts.Exceptions;
using EirService.Contracts.HelpRequests.ApplyGeneralization;
using EirService.Contracts.Sessions.GetSessionGenerations;
using EirService.HelpRequests.Application.Features.Internal.ApplyGeneralization;
using EirService.HelpRequests.Application.Repositories;
using FastEndpoints;
using Shared.Application.Persistence;
using EirService.HelpRequests.Application.Features.Common;
using EirService.HelpRequests.Domain.Entities;
using EirService.HelpRequests.Infrastructure.Persistence;
using EirService.KnowledgeBase.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Application.Messaging.Contracts;
using Shared.Domain.Notifications;

namespace EirService.Test;

public sealed partial class SessionIntegrationTests
{
    [PostgresFact]
    public async Task AnsweringWhileAnotherStudentJoinsRetriesWithoutLosingTheirAnswer()
    {
        var session = await CreateAsync();
        await JoinAsync(session.Code);
        using var second = await OtherStudentAsync(session.Code);
        using var third = await OtherStudentAsync(session.Code);
        var firstId = await SubmitAsync(student, session.Id, HelpType.Digital);
        var secondId = await SubmitAsync(second, session.Id, HelpType.Digital);
        var payload = new GeneralizedCreatedMessage(Guid.NewGuid(), session.Id, 1, "Shared question", [firstId, secondId]);
        await DeliverGeneralizationAsync(payload);
        using var take = await teacher.PostAsync($"/api/teachers/sessions/{session.Id}/queue/take-next", null);
        Assert.Equal(HttpStatusCode.OK, take.StatusCode);
        var thirdId = await SubmitAsync(third, session.Id, HelpType.Digital);
        var joined = payload with { HelpRequestIds = [firstId, secondId, thirdId] };
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IHelpRequestRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork<IHelpRequestRepository>>();
            var beforeCommit = new BeforeFaqReuseCommit(unitOfWork, async () =>
            {
                using var answer = await teacher.PostAsJsonAsync($"/api/teachers/requests/{payload.GeneralizationId}/messages",
                    new { Text = "Saved answer" });
                Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            });
            var generations = scope.ServiceProvider.GetRequiredService<ICommandHandler<GetSessionGenerationsQuery, IReadOnlyDictionary<Guid, int>>>();
            var apply = new ApplyGeneralizationCommandHandler(repository, beforeCommit, clock, generations);

            await Assert.ThrowsAsync<OperationConflictException>(() => apply.ExecuteAsync(
                new(payload.GeneralizationId, session.Id, 1, payload.Question, joined.HelpRequestIds), default));
        }
        var beforeRetry = (await third.GetFromJsonAsync<HelpRequestResult>($"/api/students/requests/{thirdId}", FaqJsonOptions))!;
        Assert.Equal(HelpRequestStatus.Pending, beforeRetry.Status);
        Assert.Single(beforeRetry.Messages);
        await PersistFaqAnswerFromOutboxAsync();

        await DeliverGeneralizationAsync(joined);

        var newcomer = (await third.GetFromJsonAsync<HelpRequestResult>($"/api/students/requests/{thirdId}", FaqJsonOptions))!;
        Assert.Equal(HelpRequestStatus.AwaitingConfirmation, newcomer.Status);
        Assert.Equal("Saved answer", newcomer.Messages.Last().Text);
        Assert.Single(await ReadNotificationsAsync(), item => item.Message.HelpRequestId == thirdId &&
            item.Message.EventType == NotificationEventType.FaqAnswered);
    }

    private sealed class BeforeFaqReuseCommit(IUnitOfWork<IHelpRequestRepository> inner, Func<Task> beforeCommit)
        : IUnitOfWork<IHelpRequestRepository>
    {
        public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            await beforeCommit();
            await inner.SaveChangesAsync(cancellationToken);
        }
    }

    [PostgresFact]
    public async Task AnsweredFaqAcceptsLateMembersAndPersistsTheirAnswerAndNotificationExactlyOnce()
    {
        var session = await CreateAsync();
        await JoinAsync(session.Code);
        using var second = await OtherStudentAsync(session.Code);
        using var third = await OtherStudentAsync(session.Code);
        var firstId = await SubmitAsync(student, session.Id, HelpType.Digital);
        var secondId = await SubmitAsync(second, session.Id, HelpType.Digital);
        var payload = new GeneralizedCreatedMessage(Guid.NewGuid(), session.Id, 1, "Original question", [firstId, secondId]);
        await DeliverGeneralizationAsync(payload);
        using var take = await teacher.PostAsync($"/api/teachers/sessions/{session.Id}/queue/take-next", null);
        Assert.Equal(HttpStatusCode.OK, take.StatusCode);
        using var answer = await teacher.PostAsJsonAsync($"/api/teachers/requests/{payload.GeneralizationId}/messages",
            new { Text = "Saved answer", Question = "Teacher's question" });
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        await PersistFaqAnswerFromOutboxAsync();
        using var accept = await student.PatchAsJsonAsync($"/api/students/requests/{firstId}/faq", new { Accept = true });
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        using var reject = await second.PatchAsJsonAsync($"/api/students/requests/{secondId}/faq", new { Accept = false });
        Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
        var thirdId = await SubmitAsync(third, session.Id, HelpType.Physical);
        var joined = payload with { HelpRequestIds = [firstId, secondId, thirdId] };
        var firstBefore = (await student.GetFromJsonAsync<HelpRequestResult>($"/api/students/requests/{firstId}", FaqJsonOptions))!;
        var secondBefore = (await second.GetFromJsonAsync<HelpRequestResult>($"/api/students/requests/{secondId}", FaqJsonOptions))!;
        var noticesBefore = (await ReadNotificationsAsync()).Select(item => item.Id).ToHashSet();

        await DeliverGeneralizationAsync(joined);

        var firstAfter = (await student.GetFromJsonAsync<HelpRequestResult>($"/api/students/requests/{firstId}", FaqJsonOptions))!;
        var secondAfter = (await second.GetFromJsonAsync<HelpRequestResult>($"/api/students/requests/{secondId}", FaqJsonOptions))!;
        Assert.Equal(JsonSerializer.Serialize(firstBefore), JsonSerializer.Serialize(firstAfter));
        Assert.Equal(JsonSerializer.Serialize(secondBefore), JsonSerializer.Serialize(secondAfter));
        var newNotices = (await ReadNotificationsAsync()).Where(item => !noticesBefore.Contains(item.Id)).ToArray();
        Assert.Equal(thirdId, Assert.Single(newNotices).Message.HelpRequestId);

        var newcomer = (await third.GetFromJsonAsync<HelpRequestResult>($"/api/students/requests/{thirdId}", FaqJsonOptions))!;
        Assert.Equal(HelpRequestStatus.AwaitingConfirmation, newcomer.Status);
        Assert.Equal(payload.GeneralizationId, newcomer.FaqAnswerId);
        Assert.Equal("Teacher's question", newcomer.Messages.Single(message => message.MessageType == HelpRequestMessageType.FaqQuestion).Text);
        Assert.Equal("Saved answer", newcomer.Messages.Last().Text);
        var notices = (await ReadNotificationsAsync()).Where(item => item.Message.EventType == NotificationEventType.FaqAnswered).ToArray();
        Assert.Equal(3, notices.Length);
        Assert.Equal("AwaitingConfirmation", Assert.Single(notices, item => item.Message.HelpRequestId == thirdId).Message.Status);
        int outboxCount;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var canonical = Assert.Single(await scope.ServiceProvider.GetRequiredService<EirKnowledgeBaseDbContext>().Faqs.ToArrayAsync());
            Assert.Equal(new[] { firstId, secondId, thirdId }.Order(), canonical.HelpRequestIds);
            Assert.Equal(("Teacher's question", "Saved answer"), (canonical.Question, canonical.Answer));
            var requests = scope.ServiceProvider.GetRequiredService<EirRequestDbContext>();
            Assert.Single(await requests.Requests.Where(request => request.StudentId == null).ToArrayAsync());
            outboxCount = await requests.Outbox.CountAsync();
        }

        await DeliverGeneralizationAsync(payload);
        await DeliverGeneralizationAsync(joined);
        await using (var scope = app.Services.CreateAsyncScope())
            Assert.Equal(outboxCount, await scope.ServiceProvider.GetRequiredService<EirRequestDbContext>().Outbox.CountAsync());
        Assert.Equal(HelpRequestStatus.CompletedByFaq,
            (await student.GetFromJsonAsync<HelpRequestResult>($"/api/students/requests/{firstId}", FaqJsonOptions))!.Status);
        Assert.Equal(HelpRequestStatus.Pending,
            (await second.GetFromJsonAsync<HelpRequestResult>($"/api/students/requests/{secondId}", FaqJsonOptions))!.Status);
        using var newcomerAccept = await third.PatchAsJsonAsync($"/api/students/requests/{thirdId}/faq", new { Accept = true });
        Assert.Equal(HttpStatusCode.OK, newcomerAccept.StatusCode);
        Assert.Equal(HelpRequestStatus.CompletedByFaq,
            (await newcomerAccept.Content.ReadFromJsonAsync<HelpRequestResult>(FaqJsonOptions))!.Status);
    }
}
