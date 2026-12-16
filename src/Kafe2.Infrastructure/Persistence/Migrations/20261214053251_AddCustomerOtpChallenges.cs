using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerOtpChallenges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"CREATE TABLE dbo.CustomerOtpChallenges(
    Id uniqueidentifier NOT NULL CONSTRAINT PK_CustomerOtpChallenges PRIMARY KEY,
    SubjectHash char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    ProofHash char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    IssuedUtc datetimeoffset(7) NOT NULL,
    ExpiresUtc datetimeoffset(7) NOT NULL,
    DeliveredUtc datetimeoffset(7) NULL,
    ConsumedUtc datetimeoffset(7) NULL,
    InvalidatedUtc datetimeoffset(7) NULL,
    AttemptsRemaining int NOT NULL,
    CONSTRAINT CK_CustomerOtp_Window CHECK (IssuedUtc < ExpiresUtc),
    CONSTRAINT CK_CustomerOtp_Attempts CHECK (AttemptsRemaining BETWEEN 0 AND 5),
    CONSTRAINT CK_CustomerOtp_Consume CHECK (ConsumedUtc IS NULL OR (DeliveredUtc IS NOT NULL AND AttemptsRemaining=0))
);
CREATE INDEX IX_CustomerOtp_Subject_IssuedUtc ON dbo.CustomerOtpChallenges(SubjectHash,IssuedUtc);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS(SELECT 1 FROM dbo.CustomerOtpChallenges) THROW 51114,'Keep the compatible OTP schema; rollback would erase issued challenge history.',1;");
            migrationBuilder.Sql("DROP TABLE dbo.CustomerOtpChallenges;");
        }
    }
}


