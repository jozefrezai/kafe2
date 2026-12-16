using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Kafe2.Infrastructure.Growth.Migrations
{
    /// <inheritdoc />
    public partial class InitialGrowthFlags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "v2");

            migrationBuilder.CreateTable(
                name: "FeatureActivations",
                schema: "v2",
                columns: table => new
                {
                    Feature = table.Column<int>(type: "int", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    ChangedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ChangedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeatureActivations", x => x.Feature);
                    table.CheckConstraint("CK_V2_Feature_Audit", "([Revision] = 0 AND [Enabled] = 0 AND [ChangedUtc] IS NULL AND [ChangedByUserId] IS NULL) OR ([Revision] > 0 AND [ChangedUtc] IS NOT NULL AND [ChangedByUserId] IS NOT NULL)");
                    table.CheckConstraint("CK_V2_Feature_Range", "[Feature] BETWEEN 1 AND 14");
                });

            migrationBuilder.InsertData(
                schema: "v2",
                table: "FeatureActivations",
                columns: new[] { "Feature", "ChangedByUserId", "ChangedUtc", "Enabled", "Revision" },
                values: new object[,]
                {
                    { 1, null, null, false, 0 },
                    { 2, null, null, false, 0 },
                    { 3, null, null, false, 0 },
                    { 4, null, null, false, 0 },
                    { 5, null, null, false, 0 },
                    { 6, null, null, false, 0 },
                    { 7, null, null, false, 0 },
                    { 8, null, null, false, 0 },
                    { 9, null, null, false, 0 },
                    { 10, null, null, false, 0 },
                    { 11, null, null, false, 0 },
                    { 12, null, null, false, 0 },
                    { 13, null, null, false, 0 },
                    { 14, null, null, false, 0 }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FeatureActivations",
                schema: "v2");
        }
    }
}
