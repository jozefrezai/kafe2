using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"CREATE TABLE dbo.CustomerSessions(
    Id uniqueidentifier NOT NULL CONSTRAINT PK_CustomerSessions PRIMARY KEY,
    UserId uniqueidentifier NOT NULL,
    TokenHash char(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    IssuedUtc datetimeoffset(7) NOT NULL,
    ExpiresUtc datetimeoffset(7) NOT NULL,
    RevokedUtc datetimeoffset(7) NULL,
    CONSTRAINT FK_CustomerSessions_User FOREIGN KEY (UserId) REFERENCES dbo.AspNetUsers(Id),
    CONSTRAINT CK_CustomerSession_Window CHECK (IssuedUtc < ExpiresUtc AND (RevokedUtc IS NULL OR IssuedUtc<=RevokedUtc))
);
CREATE UNIQUE INDEX IX_CustomerSession_TokenHash ON dbo.CustomerSessions(TokenHash);
CREATE INDEX IX_CustomerSession_User ON dbo.CustomerSessions(UserId,ExpiresUtc);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS(SELECT 1 FROM dbo.CustomerSessions) THROW 51115,'Keep the compatible customer session schema; rollback would erase session state.',1;");
            migrationBuilder.Sql("DROP TABLE dbo.CustomerSessions;");
        }
    }
}


