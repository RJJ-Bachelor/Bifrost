using EirService.Contracts.HelpRequests.HandleSessionChange;
using EirService.Contracts.Messaging;
using EirService.Contracts.Participants.DeleteSessionData;
using EirService.Contracts.KnowledgeBase.DeleteSessionData;
using EirService.Sessions.Application.Features.Internal.Common;
using Microsoft.Extensions.DependencyInjection;
using EirService.Sessions.Domain.DomainEvents;
using FastEndpoints;
using Shared.Application.DomainEvents;
using Shared.Application.Messaging;
using Shared.Application.Messaging.Contracts;
using Shared.Application.Messaging.Outbox;

namespace EirService.Sessions.Application.Features.Internal.SessionDeleted;

public sealed class SessionDeletedIntegrationEventUpgradeHandler(IServiceScopeFactory scopeFactory)
    : IEventHandler<DomainEventNotification<SessionDeletedDomainEvent>>
{
    public async Task HandleAsync(DomainEventNotification<SessionDeletedDomainEvent> notification, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var domainEvent = notification.DomainEvent;
        var integrationEvent = new SessionUpdatedIntegrationEvent(domainEvent.Id, domainEvent.SessionId,
            domainEvent.Generation, SessionUpdateType.Deleted, domainEvent.DeletedAtUtc);
        notification.EnqueueIntegrationEvent(OutgoingMessage.Event(domainEvent.Id, integrationEvent,
            MessageRoutes.Sessions, MessageRoutes.SessionUpdated, domainEvent.DeletedAtUtc));
        notification.EnqueueModuleEvent(integrationEvent, EirModuleRoutes.SessionUpdated, domainEvent.DeletedAtUtc);
        notification.EnqueueIntegrationEvent(OutgoingMessage.Internal(Guid.NewGuid(),
            new DeleteSessionParticipantsCommand(domainEvent.SessionId), EirModuleRoutes.DeleteSessionParticipants));
        notification.EnqueueIntegrationEvent(OutgoingMessage.Internal(Guid.NewGuid(),
            new DeleteSessionFaqsCommand(domainEvent.SessionId), EirModuleRoutes.DeleteSessionFaqs));
        await SessionChangeNotifications.EnqueueAsync(scopeFactory, domainEvent.SessionId, domainEvent.Generation,
            "Deleted", notification.EnqueueIntegrationEvent, cancellationToken, domainEvent.Id, domainEvent.DeletedAtUtc);
    }
}
