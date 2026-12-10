using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shared.Infrastructure.Persistence;

namespace GnaService.Infrastructure.Persistence.Migrations;

[DbContext(typeof(GnaNotificationDbContext))]
[Migration("20261209120000_DeleteSessionData")]
public sealed class DeleteSessionData : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => DeletedSessionMigrationV1.Up(migrationBuilder, "notifications");
    protected override void Down(MigrationBuilder migrationBuilder) => DeletedSessionMigrationV1.Down(migrationBuilder, "notifications");
}
