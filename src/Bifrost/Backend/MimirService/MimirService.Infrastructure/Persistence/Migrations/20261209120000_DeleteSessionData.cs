using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shared.Infrastructure.Persistence;

namespace MimirService.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MimirRequestDbContext))]
[Migration("20261209120000_DeleteSessionData")]
public sealed class DeleteSessionData : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => DeletedSessionMigrationV1.Up(migrationBuilder, "requests", "generalizations");
    protected override void Down(MigrationBuilder migrationBuilder) => DeletedSessionMigrationV1.Down(migrationBuilder, "requests", "generalizations");
}
