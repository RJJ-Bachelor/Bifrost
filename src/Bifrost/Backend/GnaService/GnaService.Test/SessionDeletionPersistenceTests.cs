using GnaService.Application.Repositories;
using GnaService.Application.Services.Messaging;
using GnaService.Domain.Entities;
using GnaService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Application.Messaging;
using Shared.Application.Messaging.Contracts;
using Shared.Application.Persistence;
using Shared.Infrastructure.Persistence;

namespace GnaService.Test;

public sealed partial class NotificationPersistenceTests
{
    [GnaPostgresFact]
    public async Task SessionDeletionRemovesHistoryAndPendingDeliveryAcrossGenerationsButKeepsSubscriptions()
    {
        var sessionId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetRequiredService<INotificationMessageHandler>();
            foreach (var generation in new[] { 1, 2 })
                await handler.HandleAsync(new(Guid.NewGuid(), new("student", "Private answer", sessionId, generation)), default);
            await handler.HandleAsync(new(Guid.NewGuid(), new("student", "Keep this", otherId, 1)), default);
            await scope.ServiceProvider.GetRequiredService<IPushSubscriptionRepository>()
                .SaveAsync(PushSubscription.Create("student", "https://push.example/keep", "key", "auth"), default);
        }
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var cleanup = scope.ServiceProvider.GetRequiredService<SessionNotificationCleanup>();
            await cleanup.DeleteAsync(sessionId, default);
            await cleanup.DeleteAsync(sessionId, default);
        }
        await using var verify = app.Services.CreateAsyncScope();
        var db = verify.ServiceProvider.GetRequiredService<GnaNotificationDbContext>();
        Assert.Equal(otherId, Assert.Single(await db.Notifications.ToArrayAsync()).SessionId);
        Assert.DoesNotContain(await db.Outbox.ToArrayAsync(), item => item.Payload.Contains(sessionId.ToString()));
        Assert.Single(await db.PushSubscriptions.ToArrayAsync());
        Assert.Equal(sessionId, Assert.Single(await db.Set<DeletedSession>().ToArrayAsync()).SessionId);
        await verify.ServiceProvider.GetRequiredService<INotificationMessageHandler>()
            .HandleAsync(new(Guid.NewGuid(), new("student", "Late private answer", sessionId, 1)), default);
        Assert.Single(await db.Notifications.ToArrayAsync());
    }

    [GnaPostgresFact]
    public async Task NotificationAlreadyStagedWhenSessionIsDeletedCannotCommitItselfOrItsOutbox()
    {
        var sessionId = Guid.NewGuid();
        await using var delayed = app.Services.CreateAsyncScope();
        Assert.True(await delayed.ServiceProvider.GetRequiredService<INotificationRepository>()
            .TryAddAsync(Notification.Create(Guid.NewGuid(), "student", "Late answer", sessionId: sessionId), default));
        await using (var cleanup = app.Services.CreateAsyncScope())
            await cleanup.ServiceProvider.GetRequiredService<SessionNotificationCleanup>().DeleteAsync(sessionId, default);
        await delayed.ServiceProvider.GetRequiredService<IUnitOfWork<INotificationRepository>>().SaveChangesAsync();
        await using var verify = app.Services.CreateAsyncScope();
        var db = verify.ServiceProvider.GetRequiredService<GnaNotificationDbContext>();
        Assert.Empty(await db.Notifications.ToArrayAsync());
        Assert.Empty(await db.Outbox.ToArrayAsync());
    }
}
