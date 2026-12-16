using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Growth.Migrations
{
    /// <inheritdoc />
    public partial class RegionVenueMediaAndServices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BranchMediaAssets",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Review = table.Column<int>(type: "int", nullable: false),
                    StorageKey = table.Column<string>(type: "varchar(120)", unicode: false, maxLength: 120, nullable: false),
                    AlternativeText = table.Column<string>(type: "nvarchar(240)", maxLength: 240, nullable: true),
                    Position = table.Column<int>(type: "int", nullable: false),
                    DurationSeconds = table.Column<int>(type: "int", nullable: true),
                    ReviewedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReviewedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchMediaAssets", x => x.Id);
                    table.CheckConstraint("CK_V2_BranchMedia_Review", "([Review]=1 AND [ReviewedById] IS NULL AND [ReviewedUtc] IS NULL) OR ([Review] IN(2,3) AND [ReviewedById] IS NOT NULL AND [ReviewedUtc] IS NOT NULL)");
                    table.CheckConstraint("CK_V2_BranchMedia_Type", "[Position]>=0 AND (([Kind]=2 AND [DurationSeconds] IS NOT NULL AND [DurationSeconds] BETWEEN 1 AND 3600) OR ([Kind] IN(1,3) AND [DurationSeconds] IS NULL))");
                    table.ForeignKey(
                        name: "FK_BranchMediaAssets_AspNetUsers_ReviewedById",
                        column: x => x.ReviewedById,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_BranchMediaAssets_Branches_BranchId",
                        column: x => x.BranchId,
                        principalSchema: "dbo",
                        principalTable: "Branches",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "LocalAreas",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Slug = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    BoundaryGeoJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocalAreas", x => x.Id);
                    table.UniqueConstraint("AK_LocalAreas_Id_CityId", x => new { x.Id, x.CityId });
                    table.CheckConstraint("CK_V2_Area_KindBoundary", "[Kind] BETWEEN 1 AND 3 AND ([ParentId] IS NULL OR [ParentId]<>[Id]) AND ([BoundaryGeoJson] IS NULL OR (LEN([BoundaryGeoJson])<=200000 AND ISJSON([BoundaryGeoJson])=1))");
                    table.ForeignKey(
                        name: "FK_LocalAreas_Cities_CityId",
                        column: x => x.CityId,
                        principalSchema: "dbo",
                        principalTable: "Cities",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_LocalAreas_LocalAreas_ParentId_CityId",
                        columns: x => new { x.ParentId, x.CityId },
                        principalSchema: "v2",
                        principalTable: "LocalAreas",
                        principalColumns: new[] { "Id", "CityId" });
                });

            migrationBuilder.CreateTable(
                name: "OptionalVenueServices",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(60)", unicode: false, maxLength: 60, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OptionalVenueServices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OptionalVenueServices_Branches_BranchId",
                        column: x => x.BranchId,
                        principalSchema: "dbo",
                        principalTable: "Branches",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "VenueFacilities",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VenueFacilities", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BranchGeoProfiles",
                schema: "v2",
                columns: table => new
                {
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AreaId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProfileSlug = table.Column<string>(type: "varchar(110)", unicode: false, maxLength: 110, nullable: true),
                    PublicDescription = table.Column<string>(type: "nvarchar(3000)", maxLength: 3000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchGeoProfiles", x => x.BranchId);
                    table.ForeignKey(
                        name: "FK_BranchGeoProfiles_Branches_BranchId",
                        column: x => x.BranchId,
                        principalSchema: "dbo",
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_BranchGeoProfiles_Cities_CityId",
                        column: x => x.CityId,
                        principalSchema: "dbo",
                        principalTable: "Cities",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_BranchGeoProfiles_LocalAreas_AreaId_CityId",
                        columns: x => new { x.AreaId, x.CityId },
                        principalSchema: "v2",
                        principalTable: "LocalAreas",
                        principalColumns: new[] { "Id", "CityId" });
                });

            migrationBuilder.CreateTable(
                name: "RegionalManagerScopes",
                schema: "v2",
                columns: table => new
                {
                    ManagerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AreaId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GrantedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RevokedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegionalManagerScopes", x => new { x.ManagerId, x.AreaId });
                    table.CheckConstraint("CK_V2_RegionalGrant_Dates", "[RevokedUtc] IS NULL OR [RevokedUtc]>=[GrantedUtc]");
                    table.ForeignKey(
                        name: "FK_RegionalManagerScopes_AspNetUsers_ManagerId",
                        column: x => x.ManagerId,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_RegionalManagerScopes_LocalAreas_AreaId",
                        column: x => x.AreaId,
                        principalSchema: "v2",
                        principalTable: "LocalAreas",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "OptionalServiceTerms",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    PriceRial = table.Column<long>(type: "bigint", nullable: false),
                    MinimumLeadMinutes = table.Column<int>(type: "int", nullable: false),
                    CapacityPerWindow = table.Column<int>(type: "int", nullable: false),
                    EffectiveFromUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EffectiveUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OptionalServiceTerms", x => x.Id);
                    table.UniqueConstraint("AK_OptionalServiceTerms_Id_ServiceId", x => new { x.Id, x.ServiceId });
                    table.CheckConstraint("CK_V2_ServiceTerms_Cost", "[Revision]>0 AND [PriceRial]>=0 AND [MinimumLeadMinutes]>=0 AND [CapacityPerWindow]>0 AND ([EffectiveUntilUtc] IS NULL OR [EffectiveUntilUtc]>[EffectiveFromUtc])");
                    table.ForeignKey(
                        name: "FK_OptionalServiceTerms_OptionalVenueServices_ServiceId",
                        column: x => x.ServiceId,
                        principalSchema: "v2",
                        principalTable: "OptionalVenueServices",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "BranchFacilities",
                schema: "v2",
                columns: table => new
                {
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FacilityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PublicDetails = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchFacilities", x => new { x.BranchId, x.FacilityId });
                    table.ForeignKey(
                        name: "FK_BranchFacilities_Branches_BranchId",
                        column: x => x.BranchId,
                        principalSchema: "dbo",
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_BranchFacilities_VenueFacilities_FacilityId",
                        column: x => x.FacilityId,
                        principalSchema: "v2",
                        principalTable: "VenueFacilities",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "OptionalServiceSelections",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TermsId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConsentRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConsentVersion = table.Column<int>(type: "int", nullable: false),
                    AcceptedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    StartsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UnitPriceRial = table.Column<long>(type: "bigint", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OptionalServiceSelections", x => x.Id);
                    table.CheckConstraint("CK_V2_ServiceSelection_Consent", "[ConsentVersion]>0 AND [UnitPriceRial]>=0 AND [Quantity]>0 AND [StartsUtc]>=[AcceptedUtc] AND [ConsentRequestId]<>'00000000-0000-0000-0000-000000000000'");
                    table.ForeignKey(
                        name: "FK_OptionalServiceSelections_AspNetUsers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_OptionalServiceSelections_OptionalServiceTerms_TermsId_ServiceId",
                        columns: x => new { x.TermsId, x.ServiceId },
                        principalSchema: "v2",
                        principalTable: "OptionalServiceTerms",
                        principalColumns: new[] { "Id", "ServiceId" });
                    table.ForeignKey(
                        name: "FK_OptionalServiceSelections_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalSchema: "dbo",
                        principalTable: "Purchases",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_BranchFacilities_FacilityId_BranchId",
                schema: "v2",
                table: "BranchFacilities",
                columns: new[] { "FacilityId", "BranchId" });

            migrationBuilder.CreateIndex(
                name: "IX_BranchGeoProfiles_AreaId_CityId",
                schema: "v2",
                table: "BranchGeoProfiles",
                columns: new[] { "AreaId", "CityId" });

            migrationBuilder.CreateIndex(
                name: "IX_BranchGeoProfiles_CityId_ProfileSlug",
                schema: "v2",
                table: "BranchGeoProfiles",
                columns: new[] { "CityId", "ProfileSlug" },
                unique: true,
                filter: "[ProfileSlug] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BranchMediaAssets_BranchId_Review_Position",
                schema: "v2",
                table: "BranchMediaAssets",
                columns: new[] { "BranchId", "Review", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_BranchMediaAssets_ReviewedById",
                schema: "v2",
                table: "BranchMediaAssets",
                column: "ReviewedById");

            migrationBuilder.CreateIndex(
                name: "IX_BranchMediaAssets_StorageKey",
                schema: "v2",
                table: "BranchMediaAssets",
                column: "StorageKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LocalAreas_CityId_Slug",
                schema: "v2",
                table: "LocalAreas",
                columns: new[] { "CityId", "Slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LocalAreas_ParentId_CityId",
                schema: "v2",
                table: "LocalAreas",
                columns: new[] { "ParentId", "CityId" });

            migrationBuilder.CreateIndex(
                name: "IX_OptionalServiceSelections_CustomerId",
                schema: "v2",
                table: "OptionalServiceSelections",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_OptionalServiceSelections_PurchaseId_ConsentRequestId_ServiceId",
                schema: "v2",
                table: "OptionalServiceSelections",
                columns: new[] { "PurchaseId", "ConsentRequestId", "ServiceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OptionalServiceSelections_ServiceId_StartsUtc",
                schema: "v2",
                table: "OptionalServiceSelections",
                columns: new[] { "ServiceId", "StartsUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OptionalServiceSelections_TermsId_ServiceId",
                schema: "v2",
                table: "OptionalServiceSelections",
                columns: new[] { "TermsId", "ServiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_OptionalServiceTerms_ServiceId_Revision",
                schema: "v2",
                table: "OptionalServiceTerms",
                columns: new[] { "ServiceId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_V2_ServiceTerms_Open",
                schema: "v2",
                table: "OptionalServiceTerms",
                column: "ServiceId",
                unique: true,
                filter: "[EffectiveUntilUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OptionalVenueServices_BranchId_Code",
                schema: "v2",
                table: "OptionalVenueServices",
                columns: new[] { "BranchId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RegionalManagerScopes_AreaId",
                schema: "v2",
                table: "RegionalManagerScopes",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_VenueFacilities_Key",
                schema: "v2",
                table: "VenueFacilities",
                column: "Key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BranchFacilities",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "BranchGeoProfiles",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "BranchMediaAssets",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "OptionalServiceSelections",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "RegionalManagerScopes",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "VenueFacilities",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "OptionalServiceTerms",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "LocalAreas",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "OptionalVenueServices",
                schema: "v2");
        }
    }
}
