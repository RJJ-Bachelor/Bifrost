using EirService.Sessions.Application.Features.Teacher.Common;
using FastEndpoints;
using Microsoft.Extensions.Logging;
using EirService.Sessions.Application.Repositories;
using EirService.Sessions.Domain.Entities;
using EirService.Sessions.Domain.ValueObjects;

namespace EirService.Sessions.Application.Features.Teacher.CreateSession;

public sealed class CreateSessionCommandHandler(
    ISessionRepository repository, TimeProvider timeProvider, ILogger<CreateSessionCommandHandler> logger)
    : ICommandHandler<CreateSessionCommand, SessionResult>
{
    public async Task<SessionResult> ExecuteAsync(CreateSessionCommand request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var now = timeProvider.GetUtcNow();
        // The unique index rejects duplicate codes even when two sessions are created at once.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var studentCode = SessionCode.Generate();
            var teacherCode = SessionCode.Generate();
            if (studentCode == teacherCode) continue;
            var session = Session.Create(request.Title, studentCode, teacherCode, request.TeacherId, request.DisplayName, now);
            if (await repository.TryAddAsync(session, cancellationToken))
            {
                logger.LogInformation("CreateSession handler called for teacher {TeacherId}", request.TeacherId);
                return SessionResult.From(session);
            }
        }

        throw new InvalidOperationException("A unique session code could not be allocated.");
    }
}
