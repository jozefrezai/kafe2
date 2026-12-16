using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261215094500_RestaurantQueuePolicy")]
public sealed class RestaurantQueuePolicyMigration : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            CREATE TABLE v3.RestaurantQueuePolicies(
                BranchId uniqueidentifier NOT NULL,
                Revision int NOT NULL,
                RequestId uniqueidentifier NOT NULL,
                ChangedById uniqueidentifier NOT NULL,
                ChangedUtc datetimeoffset NOT NULL,
                MaximumWaiting int NOT NULL,
                AdvanceDays int NOT NULL,
                MaximumWindowMinutes int NOT NULL,
                InvitationMinutes int NOT NULL,
                CONSTRAINT PK_V3_RestaurantQueuePolicies PRIMARY KEY(BranchId,Revision),
                CONSTRAINT UQ_V3_QueuePolicyRequest UNIQUE(BranchId,RequestId),
                CONSTRAINT FK_V3_QueuePolicyBranch FOREIGN KEY(BranchId) REFERENCES dbo.Branches(Id),
                CONSTRAINT FK_V3_QueuePolicyActor FOREIGN KEY(ChangedById) REFERENCES dbo.AspNetUsers(Id),
                CONSTRAINT CK_V3_QueuePolicyBounds CHECK(Revision>0 AND DATEPART(TZOFFSET,ChangedUtc)=0 AND
                    MaximumWaiting BETWEEN 1 AND 10000 AND AdvanceDays BETWEEN 1 AND 90 AND
                    MaximumWindowMinutes BETWEEN 15 AND 1440 AND InvitationMinutes BETWEEN 1 AND 30)
            );
            INSERT dbo.Permissions([Key]) VALUES(N'Restaurant.Queue.Configure');
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_RestaurantQueuePolicies_AppendOnly ON v3.RestaurantQueuePolicies
            INSTEAD OF UPDATE, DELETE AS
            BEGIN
                SET NOCOUNT ON;
                THROW 51293, 'Queue policy history is append-only.',1;
            END
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        DROP TABLE v3.RestaurantQueuePolicies;
        DELETE dbo.RolePermissions WHERE PermissionKey=N'Restaurant.Queue.Configure';
        DELETE dbo.Permissions WHERE [Key]=N'Restaurant.Queue.Configure';
        """);
}
