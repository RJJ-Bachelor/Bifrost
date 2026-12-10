using Microsoft.EntityFrameworkCore.Migrations;

namespace Shared.Infrastructure.Persistence;

// Versioned because applied migrations must keep their original SQL.
public static class DeletedSessionMigrationV1
{
    public static void Up(MigrationBuilder migration, params string[] tables)
    {
        migration.CreateTable("deleted_sessions", columns: table => new
        {
            SessionId = table.Column<Guid>(type: "uuid", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_deleted_sessions", row => row.SessionId));
        // The guard runs in the same transaction as the aggregate and its outbox.
        // It also covers handlers that were already working when deletion arrived.
        migration.Sql("""
            CREATE FUNCTION reject_deleted_session_data() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW."SessionId" IS NOT NULL THEN
                    PERFORM pg_advisory_xact_lock(hashtextextended('session-data:' || NEW."SessionId"::text, 0));
                    IF EXISTS (SELECT 1 FROM deleted_sessions WHERE "SessionId" = NEW."SessionId") THEN
                        RAISE EXCEPTION 'Session data has been deleted'
                            USING ERRCODE = '23514', CONSTRAINT = 'deleted_session_data';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $$;
            """);
        foreach (var table in tables)
            migration.Sql($"CREATE TRIGGER reject_deleted_session_data BEFORE INSERT OR UPDATE ON \"{table}\" " +
                "FOR EACH ROW EXECUTE FUNCTION reject_deleted_session_data();");
    }

    public static void Down(MigrationBuilder migration, params string[] tables)
    {
        foreach (var table in tables)
            migration.Sql($"DROP TRIGGER reject_deleted_session_data ON \"{table}\";");
        migration.Sql("DROP FUNCTION reject_deleted_session_data();");
        migration.DropTable("deleted_sessions");
    }
}
