using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261222000000_AddGlobalOfferFloorRevisions")]
public sealed class AddGlobalOfferFloorRevisions : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            CREATE TABLE dbo.GlobalOfferFloorRevisions (
                Revision int NOT NULL PRIMARY KEY CHECK (Revision > 0),
                MinimumBasisPoints int NOT NULL CHECK (MinimumBasisPoints BETWEEN 1 AND 10000),
                ChangedById uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
                RequestId uniqueidentifier NOT NULL,
                RecordedUtc datetimeoffset(7) NOT NULL,
                UNIQUE (ChangedById, RequestId)
            );
            """);
        m.Sql("""
            EXEC(N'CREATE TRIGGER dbo.TR_GlobalOfferFloor_AppendOnly
            ON dbo.GlobalOfferFloorRevisions INSTEAD OF UPDATE, DELETE AS
            BEGIN
                THROW 51001, ''Offer floor history is append only.'', 1;
            END');
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        IF EXISTS (SELECT 1 FROM dbo.GlobalOfferFloorRevisions)
            THROW 51002, 'Cannot discard offer floor history.', 1;
        DROP TABLE dbo.GlobalOfferFloorRevisions;
        """);
}
