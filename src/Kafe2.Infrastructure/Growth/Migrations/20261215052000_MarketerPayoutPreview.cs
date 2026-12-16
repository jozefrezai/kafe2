using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Growth.Migrations;

[DbContext(typeof(KafeGrowthDbContext))]
[Migration("20261215052000_MarketerPayoutPreview")]
public sealed class MarketerPayoutPreview : Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE v2.MarketerPayoutPreviewEvents(
            AwardId uniqueidentifier NOT NULL,
            Revision int NOT NULL,
            RequestId uniqueidentifier NOT NULL,
            State int NOT NULL,
            ReviewedBy uniqueidentifier NOT NULL,
            RecordedUtc datetimeoffset NOT NULL,
            CONSTRAINT PK_V2_MarketerPayoutPreview PRIMARY KEY(AwardId,Revision),
            CONSTRAINT UQ_V2_MarketerPayoutPreviewRequest UNIQUE (AwardId,RequestId),
            CONSTRAINT FK_V2_MarketerPayoutPreviewAward FOREIGN KEY(AwardId) REFERENCES v2.MarketerRewardEvents(Id),
            CONSTRAINT FK_V2_MarketerPayoutPreviewReviewer FOREIGN KEY(ReviewedBy) REFERENCES dbo.AspNetUsers(Id),
            CONSTRAINT CK_V2_MarketerPayoutPreviewState CHECK(Revision>0 AND State IN (1,2,3))
        );
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("DROP TABLE v2.MarketerPayoutPreviewEvents;");
}
