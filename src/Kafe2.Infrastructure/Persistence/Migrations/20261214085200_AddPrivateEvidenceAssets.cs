using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;
[DbContext(typeof(KafeDbContext))]
[Migration("20261214085200_AddPrivateEvidenceAssets")]
public sealed class AddPrivateEvidenceAssets : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
      CREATE TABLE dbo.PrivateEvidenceAssets(
        Id uniqueidentifier NOT NULL PRIMARY KEY,
        OwnerId uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
        Kind int NOT NULL CHECK(Kind IN(1,2)),
        Mime nvarchar(32) NOT NULL CHECK(Mime IN('image/jpeg','image/png')),
        ByteCount int NOT NULL CHECK(ByteCount BETWEEN 1 AND 5242880),
        BodySha256 char(64) NOT NULL, StoredUtc datetimeoffset NOT NULL
      );
      CREATE INDEX IX_PrivateEvidenceAssets_Owner ON dbo.PrivateEvidenceAssets(OwnerId,StoredUtc);
      """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
      IF EXISTS(SELECT TOP 1 1 FROM dbo.PrivateEvidenceAssets)
        THROW 51129, 'Keep private asset metadata before database rollback.', 1;
      DROP TABLE dbo.PrivateEvidenceAssets;
      """);
}
