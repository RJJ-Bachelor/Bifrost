using GnaService.Application.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shared.Application.Messaging;
using Shared.Application.Messaging.Contracts;
using GnaService.Infrastructure.Persistence;

namespace GnaService.Infrastructure.Messaging;

// On deletion, remove stored notifications before asking clients to refresh.
// A failure in cleanup or SignalR leaves the broker message available for retry.
internal sealed class SessionChangedSubscriber(IMessageBus messageBus, IServiceScopeFactory scopeFactory) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var subscription = await messageBus.SubscribeAsync<SessionChangedMessage>(
            MessageRoutes.SessionChanged, MessageRoutes.Notifications, MessageRoutes.SessionChanged,
            SendAsync, stoppingToken);
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }

    private async Task SendAsync(MessageEnvelope<SessionChangedMessage> message, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        if (message.Payload.Change == nameof(SessionUpdateType.Deleted))
            await scope.ServiceProvider.GetRequiredService<SessionNotificationCleanup>()
                .DeleteAsync(message.Payload.SessionId, cancellationToken);
        await scope.ServiceProvider.GetRequiredService<IRealtimeSessionChangeSender>()
            .SendAsync(message.Id, message.Payload, cancellationToken);
    }
}
