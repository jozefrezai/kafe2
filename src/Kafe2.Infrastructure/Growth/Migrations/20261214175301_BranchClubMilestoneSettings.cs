using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Growth.Migrations
{
    /// <inheritdoc />
    public partial class BranchClubMilestoneSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE v2.BranchClubMilestoneSettings(
                 PolicyId uniqueidentifier NOT NULL CONSTRAINT PK_V2_BranchClubMilestones PRIMARY KEY,
                 ProgramId uniqueidentifier NOT NULL,
                 Kind int NOT NULL,
                 VisitTarget int NOT NULL,
                 SpendRial bigint NOT NULL,
                 IdleDays int NOT NULL,
                 PeriodFromUtc datetimeoffset NOT NULL,
                 PeriodUntilUtc datetimeoffset NOT NULL,
                 CreatedById uniqueidentifier NOT NULL,
                 CONSTRAINT FK_V2_BranchClubMilestones_Policy FOREIGN KEY (PolicyId,ProgramId)
                    REFERENCES v2.RewardPolicyVersions(Id,ProgramId),
                 CONSTRAINT FK_V2_BranchClubMilestones_Author FOREIGN KEY (CreatedById) REFERENCES dbo.AspNetUsers(Id),
                 CONSTRAINT CK_V2_BranchClubMilestones_Dates CHECK (PeriodUntilUtc>PeriodFromUtc),
                 CONSTRAINT CK_V2_BranchClubMilestones_Kind CHECK (
                    (Kind=1 AND VisitTarget>0 AND SpendRial=0 AND IdleDays=0) OR
                    (Kind=2 AND VisitTarget=0 AND SpendRial>0 AND IdleDays=0) OR
                    (Kind=3 AND VisitTarget=0 AND SpendRial=0 AND IdleDays BETWEEN 1 AND 3650))
                );
                """);
        

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE v2.BranchClubMilestoneSettings;");
        

        }
    }
}
