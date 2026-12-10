using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EirService.HelpRequests.Domain.Entities;
using EirService.HelpRequests.Domain.ValueObjects;
using EirService.HelpRequests.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Application.Messaging;
using Shared.Application.Messaging.Contracts;
using Shared.Application.Messaging.Outbox;
using Shared.Infrastructure.Persistence.Outbox;

namespace EirService.Test;

public sealed partial class SessionIntegrationTests
{
    [PostgresFact]
    public async Task CreatingAndAnsweringARequestPublishesOnlyConsumedRoutes()
    {
        var session = await CreateAsync();
        await JoinAsync(session.Code);
        var requestId = await SubmitAsync(student, session.Id, HelpType.Digital);
        using var take = await teacher.PostAsync($"/api/teachers/sessions/{session.Id}/queue/take-next", null);
        Assert.Equal(HttpStatusCode.OK, take.StatusCode);
        using var answer = await teacher.PostAsJsonAsync($"/api/teachers/requests/{requestId}/messages", new { Text = "Saved answer" });
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);

        var dispatcher = new OutboxDispatcher<EirRequestDbContext>(app.Services.GetRequiredService<IServiceScopeFactory>(),
            bus, clock, NullLogger<OutboxDispatcher<EirRequestDbContext>>.Instance);
        await dispatcher.PublishPendingAsync(default);

        Assert.Contains(bus.Messages, message => message.RoutingKey == MessageRoutes.HelpRequestCreated);
        Assert.Contains(bus.Messages, message => message.RoutingKey == MessageRoutes.SessionChanged);
        Assert.All(bus.Messages, message => Assert.Contains(message.RoutingKey, new[]
        {
            MessageRoutes.HelpRequestCreated, MessageRoutes.NotificationCreated, MessageRoutes.SessionChanged
        }));
        var notices = bus.Messages.Where(message => message.RoutingKey == MessageRoutes.NotificationCreated)
            .Select(message => JsonSerializer.Deserialize<NotificationCreatedMessage>(((JsonElement)message.Payload).GetRawText(), FaqJsonOptions)!)
            .ToArray();
        Assert.Single(notices, notice => notice.HelpRequestId == requestId && notice.Change == "Answered");
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EirRequestDbContext>();
        var saved = await db.Requests.Include(request => request.Messages).SingleAsync(request => request.Id == requestId);
        Assert.Equal(HelpRequestStatus.CompletedByDigital, saved.Status);
        Assert.Equal(new[] { "Question", "Saved answer" },
            saved.Messages.OrderBy(message => message.SequenceNumber).Select(message => message.Text.Value));
        Assert.All(await db.Outbox.ToArrayAsync(), message => Assert.NotNull(message.PublishedAtUtc));
    }

    [PostgresFact]
    public async Task RetirementMigrationRemovesOnlyUnpublishedEventsOnTheUnusedRequestRoutes()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EirRequestDbContext>();
        var migrator = db.GetService<IMigrator>();
        const string previousMigration = "20261116120000_UnifyMessageDelivery";
        await migrator.MigrateAsync(previousMigration);
        var sessionId = Guid.NewGuid();
        var request = HelpRequest.Create(sessionId, 1, "student", HelpType.Digital, new MessageText("Keep this question"), clock.Now);
        db.Requests.Add(request);
        OutboxMessage Legacy(string route, string exchange = MessageRoutes.Requests)
        {
            var eventId = Guid.NewGuid();
            object payload = route == MessageRoutes.HelpRequestAnswered
                ? new HelpRequestAnsweredMessage(request.Id, sessionId, 1, "Question", "Answer")
                : new HelpRequestUpdatedIntegrationEvent(eventId, request.Id, sessionId, 1,
                    "student", "Created", "Pending", "Digital", null, clock.Now, clock.Now);
            return OutboxMessage.Create(new(eventId, payload, exchange, route), clock.Now);
        }
        var waitingUpdate = Legacy(MessageRoutes.HelpRequestUpdated);
        waitingUpdate.ScheduleRetry(clock.Now, new IOException("No consumer is bound."));
        var parkedAnswer = Legacy(MessageRoutes.HelpRequestAnswered);
        parkedAnswer.ScheduleRetry(clock.Now, new InvalidDataException("Legacy malformed payload."), permanent: true);
        var publishedUpdate = Legacy(MessageRoutes.HelpRequestUpdated);
        var publishedAnswer = Legacy(MessageRoutes.HelpRequestAnswered);
        publishedUpdate.MarkPublished(clock.Now);
        publishedAnswer.MarkPublished(clock.Now);
        var otherExchange = Legacy(MessageRoutes.HelpRequestUpdated, "other-exchange");
        var activeInput = OutboxMessage.Create(new OutgoingMessage(Guid.NewGuid(),
            new HelpRequestCreatedMessage(request.Id, sessionId, 1, "Keep this question"),
            MessageRoutes.Requests, MessageRoutes.HelpRequestCreated), clock.Now);
        var activeNotice = OutboxMessage.Create(new OutgoingMessage(Guid.NewGuid(),
            new NotificationCreatedMessage("student", "Keep this notice", sessionId, 1, request.Id),
            MessageRoutes.Notifications, MessageRoutes.NotificationCreated), clock.Now);
        OutboxMessage[] retained = [publishedUpdate, publishedAnswer, otherExchange, activeInput, activeNotice];
        db.Outbox.AddRange(retained.Concat([waitingUpdate, parkedAnswer]));
        await db.SaveChangesAsync();
        var requestIdsBefore = await db.Requests.AsNoTracking().OrderBy(item => item.Id).Select(item => item.Id).ToArrayAsync();
        var messagesBefore = await db.Messages.AsNoTracking().OrderBy(message => message.Id)
            .Select(message => new { message.Id, message.HelpRequestId, message.MessageType, message.Text, message.SequenceNumber })
            .ToArrayAsync();

        await db.Database.MigrateAsync();
        db.ChangeTracker.Clear();

        var remaining = await db.Outbox.AsNoTracking().ToDictionaryAsync(message => message.Id);
        Assert.Equal(retained.Select(message => message.Id).Order(), remaining.Keys.Order());
        foreach (var original in retained)
        {
            Assert.Equal(original.Payload, remaining[original.Id].Payload);
            Assert.Equal(original.PublishedAtUtc, remaining[original.Id].PublishedAtUtc);
        }
        var messagesAfter = await db.Messages.AsNoTracking().OrderBy(message => message.Id)
            .Select(message => new { message.Id, message.HelpRequestId, message.MessageType, message.Text, message.SequenceNumber })
            .ToArrayAsync();
        Assert.Equal(messagesBefore, messagesAfter);
        Assert.Contains(messagesAfter, message => message.HelpRequestId == request.Id &&
            message.MessageType == HelpRequestMessageType.StudentQuestion && message.Text.Value == "Keep this question");
        Assert.Equal(requestIdsBefore,
            await db.Requests.AsNoTracking().OrderBy(item => item.Id).Select(item => item.Id).ToArrayAsync());

        // A deployment retry must leave the retained history and active deliveries unchanged.
        await migrator.MigrateAsync(previousMigration);
        await db.Database.MigrateAsync();
        Assert.Equal(retained.Select(message => message.Id).Order(),
            (await db.Outbox.AsNoTracking().Select(message => message.Id).ToArrayAsync()).Order());
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
