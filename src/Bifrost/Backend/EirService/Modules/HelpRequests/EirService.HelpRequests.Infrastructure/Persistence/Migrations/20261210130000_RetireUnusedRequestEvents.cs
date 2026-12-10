using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EirService.HelpRequests.Infrastructure.Persistence.Migrations;

[DbContext(typeof(EirRequestDbContext))]
[Migration("20261210130000_RetireUnusedRequestEvents")]
public sealed class RetireUnusedRequestEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // These routes no longer have consumers. Remove waiting deliveries so mandatory
        // publishing does not retry them forever; keep published history and active routes.
        migrationBuilder.Sql("""
            DELETE FROM helprequests.outbox
            WHERE "PublishedAtUtc" IS NULL AND "ExchangeName" = 'requests'
                AND "RoutingKey" IN ('request.updated', 'request.answered');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Retired deliveries cannot be reconstructed safely when rolling back.
    }
}
