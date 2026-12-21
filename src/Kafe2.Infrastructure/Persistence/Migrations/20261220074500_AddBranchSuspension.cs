using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.Persistence.Migrations;

[DbContext(typeof(KafeDbContext))]
[Migration("20261220074500_AddBranchSuspension")]
public sealed class AddBranchSuspension : Migration
{
    protected override void Up(MigrationBuilder m) =>
        m.AddColumn<bool>("IsSuspended", "Branches", type: "bit", nullable: false, defaultValue: false);

    protected override void Down(MigrationBuilder m)
    {
        m.Sql("IF EXISTS (SELECT 1 FROM dbo.Branches WHERE IsSuspended = 1) THROW 51013, 'Cannot remove active branch suspensions.', 1;");
        m.DropColumn("IsSuspended", "Branches");
    }
}
