using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Growth.Migrations;

[DbContext(typeof(KafeGrowthDbContext))]
[Migration("20261215000100_SupportRoutingPreview")]
public sealed class SupportRoutingPreview : Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE v2.SupportRoutingPreview(
          Id bigint IDENTITY NOT NULL CONSTRAINT PK_V2_SupportRoutingPreview PRIMARY KEY,
          ThreadId uniqueidentifier NOT NULL,
          StaffId uniqueidentifier NOT NULL,
          Team varchar(16) NOT NULL,
          AssignedUtc datetimeoffset NOT NULL,
          CONSTRAINT CK_V2_SupportRoutingPreviewTeam CHECK(Team IN ('general','billing','booking')),
          CONSTRAINT FK_V2_SupportRoutingPreviewThread FOREIGN KEY(ThreadId) REFERENCES v2.GrowthSupportThreads(Id),
          CONSTRAINT FK_V2_SupportRoutingPreviewStaff FOREIGN KEY(StaffId) REFERENCES dbo.AspNetUsers(Id)
        );
        CREATE INDEX IX_V2_SupportRoutingPreviewThread ON v2.SupportRoutingPreview(ThreadId,Id DESC) INCLUDE (Team);
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("DROP TABLE v2.SupportRoutingPreview;");
}