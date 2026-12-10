using System.Net;
using EirService.Contracts.Exceptions;
using EirService.HelpRequests.Application.Repositories;
using EirService.HelpRequests.Domain.Entities;
using EirService.HelpRequests.Domain.ValueObjects;
using EirService.HelpRequests.Infrastructure.Persistence;
using EirService.KnowledgeBase.Domain.Entities;
using EirService.KnowledgeBase.Infrastructure.Persistence;
using EirService.Participants.Domain.Entities;
using EirService.Participants.Application.Repositories;
using EirService.Participants.Infrastructure.Persistence;
using EirService.Sessions.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Application.Messaging;
using Shared.Application.Messaging.Contracts;
using Shared.Application.Messaging.Outbox;
using Shared.Application.Persistence;
using Shared.Infrastructure.Persistence.Outbox;

namespace EirService.Test;

public sealed partial class SessionIntegrationTests
{
    [PostgresFact]
    public async Task ConcurrentJoinsLeaveConnectionsForSessionChecksAndLateJoinsCannotRecreateMembership()
    {
        var session = await CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await Task.WhenAll(Enumerable.Range(0, 64).Select(async number =>
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IParticipantRepository>().JoinAsync(
                SessionParticipant.Join(session.Id, $"student-{number}", ParticipantRole.Student, clock.Now), deadline.Token);
        }));
        await using (var verify = app.Services.CreateAsyncScope())
            Assert.Equal(64, await verify.ServiceProvider.GetRequiredService<EirParticipantDbContext>()
                .Participants.CountAsync(item => item.SessionId == session.Id));
        using var deleted = await teacher.DeleteAsync($"/api/teachers/sessions/{session.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var dispatcher = ActivatorUtilities.CreateInstance<InternalOutboxDispatcher<EirSessionDbContext>>(app.Services);
        await dispatcher.DispatchPendingAsync(default);
        await using var late = app.Services.CreateAsyncScope();
        await Assert.ThrowsAsync<OperationConflictException>(() => late.ServiceProvider.GetRequiredService<IParticipantRepository>()
            .JoinAsync(SessionParticipant.Join(session.Id, "late-student", ParticipantRole.Student, clock.Now), default));
        Assert.False(await late.ServiceProvider.GetRequiredService<EirParticipantDbContext>()
            .Participants.AnyAsync(item => item.SessionId == session.Id));
    }

    [PostgresFact]
    public async Task DeletingSessionCleansEveryModuleAndGenerationAndKeepsOtherSessions()
    {
        var session = await CreateAsync();
        var other = await CreateAsync("Keep this session");
        await JoinAsync(session.Code);
        var requestId = await SubmitAsync(student, session.Id, HelpType.Digital);
        await using (var seed = app.Services.CreateAsyncScope())
        {
            var requests = seed.ServiceProvider.GetRequiredService<EirRequestDbContext>();
            var request = await requests.Requests.Include(item => item.Messages).SingleAsync(item => item.Id == requestId);
            request.Reserve("teacher", clock.Now);
            request.Answer("teacher", new MessageText("Private answer"), clock.Now);
            request.AddStudentMessage(request.StudentId!, new MessageText("Follow-up"), clock.Now.AddMinutes(1));
            await requests.SaveChangesAsync();
            var faqs = seed.ServiceProvider.GetRequiredService<EirKnowledgeBaseDbContext>();
            faqs.Faqs.Add(FaqAnswer.CreateAnswered(session.Id, 1, "Old FAQ", "Answer", "teacher", clock.Now));
            faqs.Faqs.Add(FaqAnswer.CreateAnswered(other.Id, 1, "Keep FAQ", "Keep answer", "teacher", clock.Now));
            await faqs.SaveChangesAsync();
            var participants = seed.ServiceProvider.GetRequiredService<EirParticipantDbContext>();
            participants.IdentityTransfers.Add(StudentIdentityTransfer.Create("student", clock.Now));
            await participants.SaveChangesAsync();
        }
        using var archive = await ArchiveAsync(session.Id, 1);
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        using var dispatcher = ActivatorUtilities.CreateInstance<InternalOutboxDispatcher<EirSessionDbContext>>(app.Services);
        await dispatcher.DispatchPendingAsync(default);
        await using (var before = app.Services.CreateAsyncScope())
            Assert.True(await before.ServiceProvider.GetRequiredService<EirRequestDbContext>().ArchivedConversations.AnyAsync());
        var currentRequestId = await SubmitAsync(student, session.Id, HelpType.Digital);
        await using var stale = app.Services.CreateAsyncScope();
        var staleRequest = (await stale.ServiceProvider.GetRequiredService<IHelpRequestRepository>().GetAsync(currentRequestId, default))!;
        staleRequest.Cancel(staleRequest.StudentId!, AuthorRole.Student, clock.Now);
        await using (var seed = app.Services.CreateAsyncScope())
        {
            var requests = seed.ServiceProvider.GetRequiredService<EirRequestDbContext>();
            var keep = HelpRequest.Create(other.Id, 1, "other-student", HelpType.Digital, new MessageText("Keep question"), clock.Now);
            requests.Requests.Add(keep);
            requests.Outbox.Add(OutboxMessage.Create(new(Guid.NewGuid(),
                new HelpRequestCreatedMessage(Guid.NewGuid(), session.Id, 2, "Delete queued content"),
                MessageRoutes.Requests, MessageRoutes.HelpRequestCreated), clock.Now));
            await requests.SaveChangesAsync();
            var faqs = seed.ServiceProvider.GetRequiredService<EirKnowledgeBaseDbContext>();
            faqs.Faqs.Add(FaqAnswer.CreateAnswered(session.Id, 2, "Current FAQ", "Answer", "teacher", clock.Now));
            await faqs.SaveChangesAsync();
        }
        using var deleted = await teacher.DeleteAsync($"/api/teachers/sessions/{session.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await dispatcher.DispatchPendingAsync(default);
        await dispatcher.DispatchPendingAsync(default); // Polling again must leave the session data deleted.
        await Assert.ThrowsAsync<OperationConflictException>(() => stale.ServiceProvider
            .GetRequiredService<IUnitOfWork<IHelpRequestRepository>>().SaveChangesAsync());
        await using var verify = app.Services.CreateAsyncScope();
        var requestsDb = verify.ServiceProvider.GetRequiredService<EirRequestDbContext>();
        var sessionsDb = verify.ServiceProvider.GetRequiredService<EirSessionDbContext>();
        var faqsDb = verify.ServiceProvider.GetRequiredService<EirKnowledgeBaseDbContext>();
        var participantsDb = verify.ServiceProvider.GetRequiredService<EirParticipantDbContext>();
        Assert.False(await sessionsDb.Sessions.AnyAsync(item => item.Id == session.Id));
        Assert.False(await sessionsDb.Archives.AnyAsync(item => item.SessionId == session.Id));
        Assert.False(await requestsDb.Requests.AnyAsync(item => item.SessionId == session.Id));
        Assert.False(await requestsDb.Messages.AnyAsync(item => item.HelpRequestId == requestId || item.HelpRequestId == currentRequestId));
        Assert.Empty(await requestsDb.ArchivedConversations.ToArrayAsync());
        Assert.False(await requestsDb.Set<Dictionary<string, object>>("HelpRequestNumberCounter")
            .AnyAsync(item => EF.Property<Guid>(item, "SessionId") == session.Id));
        Assert.False(await requestsDb.Outbox.AnyAsync(item => item.Payload.Contains(session.Id.ToString())));
        Assert.False(await faqsDb.Faqs.AnyAsync(item => item.SessionId == session.Id));
        Assert.False(await participantsDb.Participants.AnyAsync(item => item.SessionId == session.Id));
        Assert.Single(await participantsDb.IdentityTransfers.ToArrayAsync());
        Assert.True(await sessionsDb.Sessions.AnyAsync(item => item.Id == other.Id));
        Assert.True(await requestsDb.Requests.AnyAsync(item => item.SessionId == other.Id));
        Assert.True(await faqsDb.Faqs.AnyAsync(item => item.SessionId == other.Id));
        Assert.All(await sessionsDb.Outbox.Where(item => item.ExchangeName == InternalMessageRoutes.Exchange).ToArrayAsync(),
            item => Assert.NotNull(item.PublishedAtUtc));
        // A delayed archive and repeated cleanup must not bring private conversations back.
        var repository = verify.ServiceProvider.GetRequiredService<IArchivedConversationRepository>();
        await repository.ArchiveQueueAsync(session.Id, 1, default);
        await repository.DeleteSessionAsync(session.Id, default);
        Assert.Empty(await requestsDb.ArchivedConversations.ToArrayAsync());
    }
}
