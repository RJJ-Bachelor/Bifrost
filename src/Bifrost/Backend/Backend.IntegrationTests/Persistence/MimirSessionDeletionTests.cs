using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using MimirService.Application.Repositories;
using MimirService.Domain.Entities;
using MimirService.Infrastructure.Persistence;
using MimirService.Infrastructure.Repositories;
using Shared.Application.Messaging;
using Shared.Application.Messaging.Contracts;
using Shared.Application.Messaging.Outbox;
using Shared.Infrastructure.Persistence;
using Shared.Testing;

namespace Backend.IntegrationTests.Persistence;

public sealed class MimirSessionDeletionTests
{
    [SessionDeletionPostgresFact]
    public async Task ConcurrentWritesAndDeletionSerializeInEitherOrder()
    {
        await using var database = new PostgresTestDatabase("mimir_delete_race");
        await database.InitializeAsync(Environment.GetEnvironmentVariable("BIFROST_TEST_POSTGRES")!);
        var options = new DbContextOptionsBuilder<MimirRequestDbContext>().UseNpgsql(database.ConnectionString).Options;
        await using var owner = new MimirRequestDbContext(options);
        await owner.Database.MigrateAsync();
        foreach (var writerFirst in new[] { true, false })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var token = timeout.Token;
            var sessionId = Guid.NewGuid();
            await using var transaction = await owner.Database.BeginTransactionAsync(token);
            await SessionDataCleanup.LockAsync(owner, sessionId, token);
            await using var competitor = new MimirRequestDbContext(options);
            await competitor.Database.OpenConnectionAsync(token);
            var connection = (NpgsqlConnection)competitor.Database.GetDbConnection();
            var repository = new HelpRequestRepository(competitor, TimeProvider.System);
            Task competing;
            if (writerFirst)
            {
                var writer = new HelpRequestRepository(owner, TimeProvider.System);
                Assert.Equal(AddHelpRequestResult.Added,
                    await writer.TryAddAsync(HelpRequest.Create(Guid.NewGuid(), sessionId, 1, "Question"), null, null, token));
                competing = repository.DeleteSessionDataAsync(sessionId, null, token);
            }
            else
            {
                await owner.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO deleted_sessions (\"SessionId\") VALUES ({sessionId})", token);
                competing = repository.TryAddAsync(HelpRequest.Create(Guid.NewGuid(), sessionId, 1, "Late question"), null, null, token);
            }
            // Wait for PostgreSQL itself to confirm the competing operation is blocked on our lock.
            await using var waiting = new NpgsqlCommand(
                $"SELECT EXISTS (SELECT 1 FROM pg_locks WHERE pid = {connection.ProcessID} AND locktype = 'advisory' AND NOT granted)",
                (NpgsqlConnection)owner.Database.GetDbConnection(), (NpgsqlTransaction)transaction.GetDbTransaction());
            while (!(bool)(await waiting.ExecuteScalarAsync(token))!)
            {
                Assert.False(competing.IsCompleted, "The competing write/deletion bypassed the session lock.");
                await Task.Delay(10, token);
            }
            await transaction.CommitAsync(token);
            await competing.WaitAsync(token);
            if (!writerFirst) Assert.Equal(AddHelpRequestResult.SessionDeleted, await (Task<AddHelpRequestResult>)competing);
            await using var verify = new MimirRequestDbContext(options);
            Assert.False(await verify.Requests.AnyAsync(item => item.SessionId == sessionId, token));
            Assert.True(await verify.Set<DeletedSession>().AnyAsync(item => item.SessionId == sessionId, token));
        }
    }

    [SessionDeletionPostgresFact]
    public async Task DuplicateRequestReturnsAlreadyExistsWithoutAddingGeneralizationOrReply()
    {
        await using var database = new PostgresTestDatabase("mimir_duplicate_test");
        await database.InitializeAsync(Environment.GetEnvironmentVariable("BIFROST_TEST_POSTGRES")!);
        var options = new DbContextOptionsBuilder<MimirRequestDbContext>().UseNpgsql(database.ConnectionString).Options;
        var sessionId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        await using (var original = new MimirRequestDbContext(options))
        {
            await original.Database.MigrateAsync();
            var repository = new HelpRequestRepository(original, TimeProvider.System);
            Assert.Equal(AddHelpRequestResult.Added,
                await repository.TryAddAsync(HelpRequest.Create(requestId, sessionId, 1, "Original question"), null, null, default));
        }
        await using (var duplicate = new MimirRequestDbContext(options))
        {
            var generalization = Generalization.Create(Guid.NewGuid(), sessionId, 1, "Question", DateTimeOffset.UtcNow);
            var request = HelpRequest.Create(requestId, sessionId, 1, "Duplicate question");
            request.LinkToGeneralization(generalization);
            var reply = new OutgoingMessage(Guid.NewGuid(),
                new GeneralizedCreatedMessage(generalization.Id, sessionId, 1, "Question", [request.Id, Guid.NewGuid()]),
                MessageRoutes.Requests, MessageRoutes.GeneralizedCreated);
            var repository = new HelpRequestRepository(duplicate, TimeProvider.System);
            Assert.Equal(AddHelpRequestResult.AlreadyExists,
                await repository.TryAddAsync(request, generalization, reply, default));
        }
        await using var verify = new MimirRequestDbContext(options);
        var stored = Assert.Single(await verify.Requests.ToArrayAsync());
        Assert.Equal(requestId, stored.Id);
        Assert.Equal("Original question", stored.Message);
        Assert.Null(stored.GeneralizationId);
        Assert.Empty(await verify.Generalizations.ToArrayAsync());
        Assert.Empty(await verify.Outbox.ToArrayAsync());
        Assert.Empty(await verify.Set<DeletedSession>().ToArrayAsync());
    }

    [SessionDeletionPostgresFact]
    public async Task DeletionIsAtomicIdempotentAndRejectsLateRequestsAndGeneralizations()
    {
        await using var database = new PostgresTestDatabase("mimir_delete_test");
        await database.InitializeAsync(Environment.GetEnvironmentVariable("BIFROST_TEST_POSTGRES")!);
        var options = new DbContextOptionsBuilder<MimirRequestDbContext>()
            .UseNpgsql(database.ConnectionString, postgres => postgres.EnableRetryOnFailure()).Options;
        var sessionId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        await using (var db = new MimirRequestDbContext(options))
        {
            await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
            var repository = new HelpRequestRepository(db, TimeProvider.System);
            foreach (var generation in new[] { 1, 2 })
            {
                var generalization = Generalization.Create(Guid.NewGuid(), sessionId, generation, "Question", DateTimeOffset.UtcNow);
                var request = HelpRequest.Create(Guid.NewGuid(), sessionId, generation, "Private question");
                request.LinkToGeneralization(generalization);
                var reply = new OutgoingMessage(Guid.NewGuid(),
                    new GeneralizedCreatedMessage(generalization.Id, sessionId, generation, "Question", [request.Id, Guid.NewGuid()]),
                    MessageRoutes.Requests, MessageRoutes.GeneralizedCreated);
                Assert.Equal(AddHelpRequestResult.Added,
                    await repository.TryAddAsync(request, generalization, reply, default));
            }
            Assert.Equal(AddHelpRequestResult.Added,
                await repository.TryAddAsync(HelpRequest.Create(Guid.NewGuid(), otherId, 1, "Keep question"), null, null, default));
            Assert.Equal((2, 2), await repository.DeleteSessionDataAsync(sessionId, null, default));
            Assert.Equal((0, 0), await repository.DeleteSessionDataAsync(sessionId, null, default));
        }
        await using (var delayed = new MimirRequestDbContext(options))
        {
            var generalization = Generalization.Create(Guid.NewGuid(), sessionId, 1, "Late question", DateTimeOffset.UtcNow);
            var request = HelpRequest.Create(Guid.NewGuid(), sessionId, 1, "Late private question");
            request.LinkToGeneralization(generalization);
            var reply = new OutgoingMessage(Guid.NewGuid(),
                new GeneralizedCreatedMessage(generalization.Id, sessionId, 1, "Late question", [request.Id, Guid.NewGuid()]),
                MessageRoutes.Requests, MessageRoutes.GeneralizedCreated);
            var repository = new HelpRequestRepository(delayed, TimeProvider.System);
            Assert.True(await repository.IsSessionDeletedAsync(sessionId, default));
            Assert.Equal(AddHelpRequestResult.SessionDeleted,
                await repository.TryAddAsync(request, generalization, reply, default));
        }
        await using var verify = new MimirRequestDbContext(options);
        Assert.Equal(otherId, Assert.Single(await verify.Requests.ToArrayAsync()).SessionId);
        Assert.Empty(await verify.Generalizations.ToArrayAsync());
        Assert.Empty(await verify.Outbox.ToArrayAsync());
        Assert.Equal(sessionId, Assert.Single(await verify.Set<DeletedSession>().ToArrayAsync()).SessionId);
    }
}

public sealed class SessionDeletionPostgresFactAttribute : FactAttribute
{
    public SessionDeletionPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BIFROST_TEST_POSTGRES")))
            Skip = "Set BIFROST_TEST_POSTGRES to an isolated PostgreSQL test server.";
    }
}
