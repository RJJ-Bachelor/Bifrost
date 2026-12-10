using Microsoft.EntityFrameworkCore;

namespace Shared.Infrastructure.Persistence;

// Only the identifier is retained, so delayed broker messages cannot recreate deleted content.
public sealed class DeletedSession
{
    public Guid SessionId { get; set; }
}

public static class DeletedSessionModel
{
    public static void AddDeletedSessions(this ModelBuilder builder) => builder.Entity<DeletedSession>(entity =>
    {
        entity.ToTable("deleted_sessions");
        entity.HasKey(session => session.SessionId);
        entity.Property(session => session.SessionId).ValueGeneratedNever();
    });
}
