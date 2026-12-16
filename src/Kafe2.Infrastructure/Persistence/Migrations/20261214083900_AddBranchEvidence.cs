using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;
[DbContext(typeof(KafeDbContext))]
[Migration("20261214083900_AddBranchEvidence")]
public sealed class AddBranchEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
      CREATE TABLE dbo.BranchEvidence(
        BranchId uniqueidentifier NOT NULL REFERENCES dbo.Branches(Id),
        Kind int NOT NULL CHECK(Kind IN(1,2)),
        AssetId uniqueidentifier NOT NULL, StoredUtc datetimeoffset NOT NULL,
        CONSTRAINT PK_BranchEvidence PRIMARY KEY(BranchId,Kind),
        CONSTRAINT UQ_BranchEvidence_Asset UNIQUE(AssetId)
      );
      """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
      IF EXISTS(SELECT TOP 1 1 FROM dbo.BranchEvidence)
        THROW 51127, 'Keep private evidence references before database rollback.', 1;
      DROP TABLE dbo.BranchEvidence;
      """);
}
