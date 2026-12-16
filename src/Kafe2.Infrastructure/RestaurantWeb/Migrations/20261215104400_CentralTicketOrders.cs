using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261215104400_CentralTicketOrders")]
public sealed class CentralTicketOrders : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE v3.CentralTicketOrders(
            ThreadId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES v2.GrowthSupportThreads(Id),
            PurchaseId uniqueidentifier NOT NULL REFERENCES dbo.Purchases(Id)
        );
        """);
    protected override void Down(MigrationBuilder m) => m.Sql("DROP TABLE v3.CentralTicketOrders;");
}