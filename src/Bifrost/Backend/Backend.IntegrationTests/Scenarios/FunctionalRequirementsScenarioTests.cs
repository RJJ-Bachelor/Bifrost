using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using EirService.HelpRequests.Application.Features.Common;
using EirService.HelpRequests.Domain.Entities;
using EirService.HelpRequests.Infrastructure.Persistence;
using EirService.Participants.Infrastructure.Persistence;
using EirService.Sessions.Application.Features.Teacher.Common;
using EirService.Sessions.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimirService.Infrastructure.Persistence;
using Shared.Application.Messaging;

namespace Backend.IntegrationTests.Scenarios;

public sealed partial class ReportScenarioTests
{
    [ReportScenarioFact]
    [Trait("Requirement", "F1")]
    public async Task F1_TeacherSessionOperationsRejectMissingInvalidAndExpiredAuthenticationWithoutChangingData()
    {
        await using var fixture = await ReportScenarioFixture.CreateAsync();
        using var owner = fixture.Teacher();
        using var student = fixture.Student();
        var session = await CreateSessionAsync(owner, "F1 private session", fixture.Token);
        await JoinAsync(student, session.Code, fixture.Token);
        var request = await CreateRequestAsync(student, session.Id, "F1 private question", fixture.Token);
        var sessionPath = $"/api/teachers/sessions/{session.Id}";
        var requestPath = $"/api/teachers/requests/{request.Id}";
        using var beforeResponse = await owner.GetAsync(sessionPath, fixture.Token);
        var beforeSession = await ReadAsync<SessionResult>(beforeResponse, HttpStatusCode.OK, fixture.Token);
        request = await ReadTeacherRequestAsync(owner, request.Id, fixture.Token);
        var operations = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Get, "/api/teachers/sessions", null),
            (HttpMethod.Post, "/api/teachers/sessions", new { Title = "Unauthorized session" }),
            (HttpMethod.Post, "/api/teachers/sessions/join", new { Code = session.TeacherCode }),
            (HttpMethod.Get, sessionPath, null),
            (HttpMethod.Patch, sessionPath, new { Title = "Unauthorized rename" }),
            (HttpMethod.Post, sessionPath + "/clear", new { ExpectedGeneration = session.CurrentGeneration }),
            (HttpMethod.Post, sessionPath + "/archive", new { ExpectedGeneration = session.CurrentGeneration }),
            (HttpMethod.Delete, sessionPath, null),
            (HttpMethod.Get, sessionPath + "/archives", null),
            (HttpMethod.Get, sessionPath + "/queue", null),
            (HttpMethod.Get, sessionPath + "/queue/status", null),
            (HttpMethod.Post, sessionPath + "/queue/take-next", null),
            (HttpMethod.Get, sessionPath + "/statistics", null),
            (HttpMethod.Get, sessionPath + "/faqs", null),
            (HttpMethod.Post, sessionPath + "/faqs", new { Question = "Unauthorized FAQ", Answer = "Unauthorized answer" }),
            (HttpMethod.Get, requestPath, null),
            (HttpMethod.Post, requestPath + "/messages", new { Text = "Unauthorized answer" }),
            (HttpMethod.Patch, requestPath + "/status", new { Action = "Complete" })
        };
        var credentials = new Func<HttpClient>[]
        {
            () => fixture.Student(), // A student cookie is not teacher authentication.
            () => fixture.Teacher(tokenOverride: "invalid-token"),
            () => fixture.Teacher(tokenOverride: fixture.TeacherToken(expires: DateTime.UtcNow.AddMinutes(-10)))
        };

        foreach (var createClient in credentials)
        {
            using var client = createClient();
            foreach (var (method, path, body) in operations)
                await AssertDeniedAsync(client, method, path, body, HttpStatusCode.Unauthorized,
                    session, request, fixture.Token);
        }

        using var allowed = await owner.GetAsync(sessionPath, fixture.Token);
        Assert.Equal(beforeSession, await ReadAsync<SessionResult>(allowed, HttpStatusCode.OK, fixture.Token));
        await AssertRequestUnchangedAsync(owner, request, fixture.Token);
        await using var scope = fixture.Services.CreateAsyncScope();
        var sessions = scope.ServiceProvider.GetRequiredService<EirSessionDbContext>();
        Assert.Equal(1, await sessions.Sessions.CountAsync(fixture.Token));
        Assert.Empty(await sessions.Archives.ToArrayAsync(fixture.Token));
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<EirParticipantDbContext>()
            .Participants.CountAsync(fixture.Token));

        // The same valid write succeeds with the owner's authenticated identity.
        using var rename = await owner.PatchAsJsonAsync(sessionPath, new { Title = "Authenticated rename" }, fixture.Token);
        Assert.Equal("Authenticated rename", (await ReadAsync<SessionResult>(rename, HttpStatusCode.OK, fixture.Token)).Title);
    }

    [ReportScenarioFact]
    [Trait("Requirement", "F2")]
    public async Task F2_TeachersAndStudentsSeeOnlyAuthorizedSessionsAndRequestsIncludingDirectIdAccess()
    {
        await using var fixture = await ReportScenarioFixture.CreateAsync();
        using var firstTeacher = fixture.Teacher(subject: "first-teacher");
        using var secondTeacher = fixture.Teacher(subject: "second-teacher");
        using var firstStudent = fixture.Student();
        using var secondStudent = fixture.Student();
        var firstSession = await CreateSessionAsync(firstTeacher, "F2 first private session", fixture.Token);
        var secondSession = await CreateSessionAsync(secondTeacher, "F2 second private session", fixture.Token);
        await JoinAsync(firstStudent, firstSession.Code, fixture.Token);
        await JoinAsync(secondStudent, secondSession.Code, fixture.Token);
        var firstRequest = await CreateRequestAsync(firstStudent, firstSession.Id, "F2 first private question", fixture.Token);
        var secondRequest = await CreateRequestAsync(secondStudent, secondSession.Id, "F2 second private question", fixture.Token);
        firstRequest = await ReadTeacherRequestAsync(firstTeacher, firstRequest.Id, fixture.Token);
        secondRequest = await ReadTeacherRequestAsync(secondTeacher, secondRequest.Id, fixture.Token);

        var users = new[]
        {
            (firstTeacher, firstStudent, firstSession, firstRequest, secondSession, secondRequest),
            (secondTeacher, secondStudent, secondSession, secondRequest, firstSession, firstRequest)
        };
        foreach (var (teacher, student, ownSession, ownRequest, otherSession, otherRequest) in users)
        {
            await AssertListIdsAsync(teacher, "/api/teachers/sessions", [ownSession.Id], fixture.Token);
            await AssertListIdsAsync(student, "/api/students/sessions", [ownSession.Id], fixture.Token);
            await AssertListIdsAsync(student, "/api/students/requests", [ownRequest.Id], fixture.Token);
            await AssertListIdsAsync(student, $"/api/students/requests?sessionId={ownSession.Id}", [ownRequest.Id], fixture.Token);
            await AssertRequestUnchangedAsync(teacher, ownRequest, fixture.Token);
            using (var response = await student.GetAsync($"/api/students/requests/{ownRequest.Id}", fixture.Token))
                Assert.Equal(ownRequest.Id, (await ReadAsync<HelpRequestResult>(response, HttpStatusCode.OK, fixture.Token)).Id);

            foreach (var path in new[]
            {
                $"/api/teachers/sessions/{otherSession.Id}",
                $"/api/teachers/sessions/{otherSession.Id}/queue",
                $"/api/teachers/sessions/{otherSession.Id}/queue/status",
                $"/api/teachers/sessions/{otherSession.Id}/statistics",
                $"/api/teachers/sessions/{otherSession.Id}/archives",
                $"/api/teachers/sessions/{otherSession.Id}/faqs",
                $"/api/teachers/requests/{otherRequest.Id}"
            })
                await AssertDeniedAsync(teacher, HttpMethod.Get, path, null, HttpStatusCode.NotFound,
                    otherSession, otherRequest, fixture.Token);

            foreach (var path in new[]
            {
                $"/api/students/sessions/{otherSession.Id}",
                $"/api/students/sessions/{otherSession.Id}/queue",
                $"/api/students/sessions/{otherSession.Id}/queue/status",
                $"/api/students/requests?sessionId={otherSession.Id}",
                $"/api/students/requests/{otherRequest.Id}"
            })
                await AssertDeniedAsync(student, HttpMethod.Get, path, null, HttpStatusCode.NotFound,
                    otherSession, otherRequest, fixture.Token);
        }

        // Session membership still does not grant access to another student's conversation.
        await JoinAsync(secondStudent, firstSession.Code, fixture.Token);
        await AssertDeniedAsync(secondStudent, HttpMethod.Get, $"/api/students/requests/{firstRequest.Id}",
            null, HttpStatusCode.NotFound, firstSession, firstRequest, fixture.Token);
        await AssertDeniedAsync(secondStudent, HttpMethod.Post, $"/api/students/requests/{firstRequest.Id}/messages",
            new { Text = "Impersonated follow-up" }, HttpStatusCode.NotFound, firstSession, firstRequest, fixture.Token);
        await AssertDeniedAsync(secondStudent, HttpMethod.Patch, $"/api/students/requests/{firstRequest.Id}/status",
            new { Action = "Cancel" }, HttpStatusCode.NotFound, firstSession, firstRequest, fixture.Token);
        await AssertListIdsAsync(secondStudent, "/api/students/sessions", [firstSession.Id, secondSession.Id], fixture.Token);
        await AssertListIdsAsync(secondStudent, "/api/students/requests", [secondRequest.Id], fixture.Token);
        await AssertListIdsAsync(secondStudent, $"/api/students/requests?sessionId={firstSession.Id}", [], fixture.Token);
        await AssertListIdsAsync(secondStudent, $"/api/students/requests?userId={firstRequest.StudentId}", [secondRequest.Id], fixture.Token);
        using var queue = await secondStudent.GetAsync($"/api/students/sessions/{firstSession.Id}/queue", fixture.Token);
        var queueBody = await ReadAsync<JsonElement>(queue, HttpStatusCode.OK, fixture.Token);
        Assert.Equal(JsonValueKind.Null, queueBody.GetProperty("ownRequestId").ValueKind);
        Assert.DoesNotContain(firstRequest.Messages.Single().Text, queueBody.GetRawText(), StringComparison.Ordinal);
        await AssertRequestUnchangedAsync(firstTeacher, firstRequest, fixture.Token);
    }

    [ReportScenarioFact]
    [Trait("Requirement", "F3")]
    public async Task F3_OnlySessionTeachersCanTakeAnswerOrCompleteHelpRequests()
    {
        await using var fixture = await ReportScenarioFixture.CreateAsync();
        using var owner = fixture.Teacher();
        using var collaborator = fixture.Teacher(subject: "collaborator");
        using var outsider = fixture.Teacher(subject: "unaffiliated-teacher");
        using var student = fixture.Student();
        var session = await CreateSessionAsync(owner, "F3 private session", fixture.Token);
        await JoinAsync(student, session.Code, fixture.Token);
        using (var join = await collaborator.PostAsJsonAsync("/api/teachers/sessions/join",
                   new { Code = session.TeacherCode }, fixture.Token))
            await ReadAsync<SessionResult>(join, HttpStatusCode.OK, fixture.Token);

        foreach (var helpType in new[] { HelpType.Digital, HelpType.Physical })
        {
            var request = await CreateRequestAsync(student, session.Id, $"F3 private {helpType} question", fixture.Token, helpType);
            request = await ReadTeacherRequestAsync(owner, request.Id, fixture.Token);
            await AssertDeniedAsync(outsider, HttpMethod.Post, $"/api/teachers/sessions/{session.Id}/queue/take-next",
                null, HttpStatusCode.NotFound, session, request, fixture.Token);
            await AssertTeacherChangesDeniedAsync(outsider, session, request, fixture.Token);
            await AssertRequestUnchangedAsync(owner, request, fixture.Token);

            var reserved = await TakeRequestAsync(collaborator, session.Id, request.Id, fixture.Token);
            Assert.Equal("collaborator", reserved.AssignedTeacherId);
            if (helpType == HelpType.Physical)
                reserved = await ChangeTeacherStatusAsync(collaborator, request.Id, "Start", fixture.Token);
            reserved = await ReadTeacherRequestAsync(owner, request.Id, fixture.Token);

            await AssertTeacherChangesDeniedAsync(outsider, session, reserved, fixture.Token);
            await AssertRequestUnchangedAsync(owner, reserved, fixture.Token);

            var completed = await CompleteRequestAsync(collaborator, reserved, fixture.Token);
            Assert.Equal(helpType == HelpType.Digital ? HelpRequestStatus.CompletedByDigital : HelpRequestStatus.CompletedByPhysical,
                completed.Status);
            using var visible = await student.GetAsync($"/api/students/requests/{request.Id}", fixture.Token);
            Assert.Equal(completed.Status, (await ReadAsync<HelpRequestResult>(visible, HttpStatusCode.OK, fixture.Token)).Status);
        }
    }

    [ReportScenarioFact]
    [Trait("Requirement", "F5")]
    public async Task F5_OpenPhysicalOrDigitalHelpBlocksDuplicatesButOtherSessionsAndClosedRequestsAllowNewHelp()
    {
        await using var fixture = await ReportScenarioFixture.CreateAsync();
        using var teacher = fixture.Teacher();
        foreach (var helpType in new[] { HelpType.Digital, HelpType.Physical })
        {
            using var student = fixture.Student();
            var session = await CreateSessionAsync(teacher, $"F5 {helpType} session", fixture.Token);
            var otherSession = await CreateSessionAsync(teacher, $"F5 other {helpType} session", fixture.Token);
            await JoinAsync(student, session.Code, fixture.Token);
            await JoinAsync(student, otherSession.Code, fixture.Token);
            var request = await CreateRequestAsync(student, session.Id, "F5 original question", fixture.Token, helpType);

            await AssertDuplicatesRejectedAsync(fixture, student, request);
            var other = await CreateRequestAsync(student, otherSession.Id, "F5 independent session question", fixture.Token, helpType);
            Assert.Equal(request.StudentId, other.StudentId);
            Assert.NotEqual(request.SessionId, other.SessionId);

            var reserved = await TakeRequestAsync(teacher, session.Id, request.Id, fixture.Token);
            if (helpType == HelpType.Physical)
            {
                reserved = await ChangeTeacherStatusAsync(teacher, request.Id, "Start", fixture.Token);
                Assert.Equal(HelpRequestStatus.Active, reserved.Status);
            }
            await AssertDuplicatesRejectedAsync(fixture, student, reserved);
            await CompleteRequestAsync(teacher, reserved, fixture.Token);

            var next = await CreateRequestAsync(student, session.Id, "F5 new question after completion", fixture.Token, helpType);
            Assert.NotEqual(request.Id, next.Id);
            using (var cancel = await student.PatchAsJsonAsync($"/api/students/requests/{next.Id}/status",
                       new { Action = "Cancel" }, fixture.Token))
                Assert.Equal(HelpRequestStatus.Cancelled, (await ReadAsync<HelpRequestResult>(cancel, HttpStatusCode.OK, fixture.Token)).Status);
            var afterCancellation = await CreateRequestAsync(student, session.Id, "F5 new question after cancellation", fixture.Token, helpType);
            Assert.NotEqual(next.Id, afterCancellation.Id);
            await AssertOnlyOpenRequestAsync(fixture, afterCancellation);
        }
    }

    [ReportScenarioFact]
    [Trait("Requirement", "F5")]
    public async Task F5_SimultaneousCreatesPersistExactlyOneRequestAndCreationEventPerStudentAndSession()
    {
        await using var fixture = await ReportScenarioFixture.CreateAsync();
        using var teacher = fixture.Teacher();
        foreach (var (firstType, secondType) in new[]
        {
            (HelpType.Digital, HelpType.Digital),
            (HelpType.Physical, HelpType.Physical),
            (HelpType.Digital, HelpType.Physical)
        })
        {
            using var student = fixture.Student();
            var session = await CreateSessionAsync(teacher, $"F5 concurrent {firstType}/{secondType}", fixture.Token);
            await JoinAsync(student, session.Code, fixture.Token);
            var responses = await Task.WhenAll(
                student.PostAsJsonAsync($"/api/students/sessions/{session.Id}/requests",
                    new { Message = "F5 first concurrent question", HelpType = firstType.ToString() }, fixture.Token),
                student.PostAsJsonAsync($"/api/students/sessions/{session.Id}/requests",
                    new { Message = "F5 second concurrent question", HelpType = secondType.ToString() }, fixture.Token));
            try
            {
                var accepted = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
                Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
                var request = await ReadAsync<HelpRequestResult>(accepted, HttpStatusCode.Created, fixture.Token);
                await AssertOnlyOpenRequestAsync(fixture, request);
                await using var scope = fixture.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<EirRequestDbContext>();
                var saved = Assert.Single(await db.Requests.AsNoTracking().Include(item => item.Messages)
                    .Where(item => item.SessionId == session.Id).ToArrayAsync(fixture.Token));
                Assert.Equal(request.Id, saved.Id);
                Assert.Equal(request.HelpType, saved.HelpType);
                Assert.Equal(request.Messages.Single().Text, Assert.Single(saved.Messages).Text.Value);
                var creationEvents = await db.Outbox.AsNoTracking()
                    .Where(item => item.RoutingKey == MessageRoutes.HelpRequestCreated).ToArrayAsync(fixture.Token);
                Assert.Single(creationEvents, item =>
                {
                    using var payload = JsonDocument.Parse(item.Payload);
                    return payload.RootElement.GetProperty("helpRequestId").GetGuid() == request.Id;
                });
            }
            finally { foreach (var response in responses) response.Dispose(); }
        }
    }

    [ReportScenarioFact]
    [Trait("Requirement", "F5")]
    public async Task F5_RequestsAwaitingFaqOrConfirmationRemainOpenUntilTheStudentAcceptsTheAnswer()
    {
        await using var fixture = await ReportScenarioFixture.CreateAsync(withMimir: true);
        using var teacher = fixture.Teacher();
        using var firstStudent = fixture.Student();
        using var secondStudent = fixture.Student();
        var session = await CreateSessionAsync(teacher, "F5 FAQ session", fixture.Token);
        await JoinAsync(firstStudent, session.Code, fixture.Token);
        await JoinAsync(secondStudent, session.Code, fixture.Token);
        var first = await CreateRequestAsync(firstStudent, session.Id, "How do I solve the first part of the shared problem?", fixture.Token);
        await ReportScenarioFixture.WaitUntilAsync(async () =>
        {
            await using var scope = fixture.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<MimirRequestDbContext>().Requests
                .AnyAsync(item => item.Id == first.Id, fixture.Token);
        }, fixture.Token);
        var second = await CreateRequestAsync(secondStudent, session.Id, "I am stuck on the same shared problem. How should I proceed?", fixture.Token);

        foreach (var status in new[] { HelpRequestStatus.AwaitingFaq, HelpRequestStatus.AwaitingConfirmation })
        {
            await ReportScenarioFixture.WaitUntilAsync(async () =>
            {
                await using var scope = fixture.Services.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<EirRequestDbContext>().Requests
                    .CountAsync(item => (item.Id == first.Id || item.Id == second.Id) && item.Status == status, fixture.Token) == 2;
            }, fixture.Token);
            await AssertDuplicatesRejectedAsync(fixture, firstStudent, first);
            await AssertDuplicatesRejectedAsync(fixture, secondStudent, second);

            if (status == HelpRequestStatus.AwaitingFaq)
            {
                using var response = await teacher.GetAsync($"/api/teachers/requests/{first.Id}", fixture.Token);
                var linked = await ReadAsync<HelpRequestResult>(response, HttpStatusCode.OK, fixture.Token);
                Assert.NotNull(linked.FaqAnswerId);
                var faq = await TakeRequestAsync(teacher, session.Id, linked.FaqAnswerId.Value, fixture.Token);
                await CompleteRequestAsync(teacher, faq, fixture.Token);
            }
        }

        using var accept = await firstStudent.PatchAsJsonAsync($"/api/students/requests/{first.Id}/faq",
            new { Accept = true }, fixture.Token);
        Assert.Equal(HelpRequestStatus.CompletedByFaq, (await ReadAsync<HelpRequestResult>(accept, HttpStatusCode.OK, fixture.Token)).Status);
        var next = await CreateRequestAsync(firstStudent, session.Id, "F5 new question after accepting FAQ", fixture.Token, HelpType.Physical);
        await AssertOnlyOpenRequestAsync(fixture, next);
    }

    private static async Task AssertDeniedAsync(HttpClient client, HttpMethod method, string path, object? body,
        HttpStatusCode expected, SessionResult session, HelpRequestResult request, CancellationToken token)
    {
        using var message = new HttpRequestMessage(method, path);
        if (body is not null) message.Content = JsonContent.Create(body, options: JsonOptions);
        using var response = await client.SendAsync(message, token);
        var content = await response.Content.ReadAsStringAsync(token);
        Assert.True(response.StatusCode == expected, $"{method} {path}: expected {expected}, got {response.StatusCode}: {content}");
        foreach (var secret in new[] { session.Title, session.Code, session.TeacherCode, request.Messages.First().Text })
            Assert.DoesNotContain(secret, content, StringComparison.Ordinal);
    }

    private static async Task AssertListIdsAsync(HttpClient client, string path, Guid[] expected, CancellationToken token)
    {
        using var response = await client.GetAsync(path, token);
        var body = await ReadAsync<JsonElement>(response, HttpStatusCode.OK, token);
        Assert.Equal(expected.Order().ToArray(), body.EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Order().ToArray());
    }

    private static async Task AssertRequestUnchangedAsync(HttpClient teacher, HelpRequestResult expected, CancellationToken token)
    {
        var actual = await ReadTeacherRequestAsync(teacher, expected.Id, token);
        Assert.Equal(JsonSerializer.Serialize(expected, JsonOptions), JsonSerializer.Serialize(actual, JsonOptions));
    }

    private static async Task<HelpRequestResult> ReadTeacherRequestAsync(HttpClient teacher, Guid id, CancellationToken token)
    {
        using var response = await teacher.GetAsync($"/api/teachers/requests/{id}", token);
        return await ReadAsync<HelpRequestResult>(response, HttpStatusCode.OK, token);
    }

    private static async Task AssertTeacherChangesDeniedAsync(HttpClient outsider, SessionResult session,
        HelpRequestResult request, CancellationToken token)
    {
        await AssertDeniedAsync(outsider, HttpMethod.Post, $"/api/teachers/requests/{request.Id}/messages",
            new { Text = "Unauthorized answer" }, HttpStatusCode.NotFound, session, request, token);
        await AssertDeniedAsync(outsider, HttpMethod.Patch, $"/api/teachers/requests/{request.Id}/status",
            new { Action = "Complete" }, HttpStatusCode.NotFound, session, request, token);
    }

    private static async Task<HelpRequestResult> TakeRequestAsync(HttpClient teacher, Guid sessionId, Guid requestId, CancellationToken token)
    {
        using var response = await teacher.PostAsync($"/api/teachers/sessions/{sessionId}/queue/take-next", null, token);
        var request = await ReadAsync<HelpRequestResult>(response, HttpStatusCode.OK, token);
        Assert.Equal(requestId, request.Id);
        return request;
    }

    private static async Task<HelpRequestResult> ChangeTeacherStatusAsync(HttpClient teacher, Guid id, string action, CancellationToken token)
    {
        using var response = await teacher.PatchAsJsonAsync($"/api/teachers/requests/{id}/status", new { Action = action }, token);
        return await ReadAsync<HelpRequestResult>(response, HttpStatusCode.OK, token);
    }

    private static async Task<HelpRequestResult> CompleteRequestAsync(HttpClient teacher, HelpRequestResult request, CancellationToken token)
    {
        if (request.HelpType == HelpType.Physical)
        {
            var completed = await ChangeTeacherStatusAsync(teacher, request.Id, "Complete", token);
            Assert.Equal(HelpRequestStatus.CompletedByPhysical, completed.Status);
            return completed;
        }
        using var response = await teacher.PostAsJsonAsync($"/api/teachers/requests/{request.Id}/messages",
            new { Text = "Integration test answer" }, token);
        var answered = await ReadAsync<HelpRequestResult>(response, HttpStatusCode.OK, token);
        Assert.Equal(HelpRequestStatus.CompletedByDigital, answered.Status);
        Assert.Contains(answered.Messages, message => message.Text == "Integration test answer");
        return answered;
    }

    private static async Task AssertDuplicatesRejectedAsync(ReportScenarioFixture fixture, HttpClient student, HelpRequestResult request)
    {
        using var beforeResponse = await student.GetAsync($"/api/students/requests/{request.Id}", fixture.Token);
        var before = await ReadAsync<HelpRequestResult>(beforeResponse, HttpStatusCode.OK, fixture.Token);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EirRequestDbContext>();
        var beforeCount = await db.Requests.CountAsync(item => item.SessionId == request.SessionId, fixture.Token);
        foreach (var helpType in new[] { HelpType.Digital, HelpType.Physical })
        {
            using var response = await student.PostAsJsonAsync($"/api/students/sessions/{request.SessionId}/requests",
                new { Message = "F5 duplicate question", HelpType = helpType.ToString() }, fixture.Token);
            var body = await response.Content.ReadAsStringAsync(fixture.Token);
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"Expected a duplicate to return Conflict, got {response.StatusCode}: {body}");
        }
        using var afterResponse = await student.GetAsync($"/api/students/requests/{request.Id}", fixture.Token);
        var after = await ReadAsync<HelpRequestResult>(afterResponse, HttpStatusCode.OK, fixture.Token);
        Assert.Equal(JsonSerializer.Serialize(before, JsonOptions), JsonSerializer.Serialize(after, JsonOptions));
        Assert.Equal(beforeCount, await db.Requests.CountAsync(item => item.SessionId == request.SessionId, fixture.Token));
        await AssertOnlyOpenRequestAsync(fixture, request);
    }

    private static async Task AssertOnlyOpenRequestAsync(ReportScenarioFixture fixture, HelpRequestResult expected)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var requests = await scope.ServiceProvider.GetRequiredService<EirRequestDbContext>().Requests.AsNoTracking()
            .Where(item => item.SessionId == expected.SessionId && item.Generation == expected.Generation && item.StudentId == expected.StudentId)
            .ToArrayAsync(fixture.Token);
        Assert.Equal(expected.Id, Assert.Single(requests, item => item.IsOpen).Id);
    }
}
