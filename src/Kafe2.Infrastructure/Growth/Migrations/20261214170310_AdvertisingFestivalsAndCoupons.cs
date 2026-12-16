using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Growth.Migrations
{
    /// <inheritdoc />
    public partial class AdvertisingFestivalsAndCoupons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AdvertisingPlacements",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(56)", unicode: false, maxLength: 56, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdvertisingPlacements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AdvertisingPlacements_Cities_CityId",
                        column: x => x.CityId,
                        principalSchema: "dbo",
                        principalTable: "Cities",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "FestivalCampaigns",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Slug = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    StartsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    MinimumOrderRial = table.Column<long>(type: "bigint", nullable: false),
                    CommissionReductionBasisPoints = table.Column<int>(type: "int", nullable: false),
                    BudgetRial = table.Column<long>(type: "bigint", nullable: false),
                    UsedRial = table.Column<long>(type: "bigint", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FestivalCampaigns", x => x.Id);
                    table.UniqueConstraint("AK_FestivalCampaigns_Id_CityId", x => new { x.Id, x.CityId });
                    table.CheckConstraint("CK_V2_Festival_Terms", "[EndsUtc]>[StartsUtc] AND [MinimumOrderRial]>=0 AND [CommissionReductionBasisPoints] BETWEEN 0 AND 10000 AND [BudgetRial]>=0 AND [UsedRial]>=0 AND [UsedRial]<=[BudgetRial]");
                    table.ForeignKey(
                        name: "FK_FestivalCampaigns_Cities_CityId",
                        column: x => x.CityId,
                        principalSchema: "dbo",
                        principalTable: "Cities",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "AdvertisingTariffs",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlacementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Billing = table.Column<int>(type: "int", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    UnitPriceRial = table.Column<long>(type: "bigint", nullable: false),
                    AttributionMinutes = table.Column<int>(type: "int", nullable: false),
                    EffectiveFromUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EffectiveUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdvertisingTariffs", x => x.Id);
                    table.CheckConstraint("CK_V2_AdTariff_Terms", "[Revision]>0 AND [Billing] BETWEEN 1 AND 4 AND [UnitPriceRial]>0 AND [AttributionMinutes]>0 AND ([EffectiveUntilUtc] IS NULL OR [EffectiveUntilUtc]>[EffectiveFromUtc])");
                    table.ForeignKey(
                        name: "FK_AdvertisingTariffs_AdvertisingPlacements_PlacementId",
                        column: x => x.PlacementId,
                        principalSchema: "v2",
                        principalTable: "AdvertisingPlacements",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "CouponCampaigns",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FestivalId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Code = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    StartsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FixedDiscountRial = table.Column<long>(type: "bigint", nullable: true),
                    DiscountBasisPoints = table.Column<int>(type: "int", nullable: true),
                    PlatformFundingBasisPoints = table.Column<int>(type: "int", nullable: false),
                    BranchFundingBasisPoints = table.Column<int>(type: "int", nullable: false),
                    MinimumOrderRial = table.Column<long>(type: "bigint", nullable: false),
                    TotalLimit = table.Column<int>(type: "int", nullable: false),
                    PerCustomerLimit = table.Column<int>(type: "int", nullable: false),
                    ReservedCount = table.Column<int>(type: "int", nullable: false),
                    UsedCount = table.Column<int>(type: "int", nullable: false),
                    BudgetRial = table.Column<long>(type: "bigint", nullable: false),
                    HeldBudgetRial = table.Column<long>(type: "bigint", nullable: false),
                    SpentRial = table.Column<long>(type: "bigint", nullable: false),
                    Stackable = table.Column<bool>(type: "bit", nullable: false),
                    FirstPurchaseOnly = table.Column<bool>(type: "bit", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CouponCampaigns", x => x.Id);
                    table.CheckConstraint("CK_V2_Coupon_Budget", "[BudgetRial]>0 AND [HeldBudgetRial]>=0 AND [SpentRial]>=0 AND CONVERT(decimal(38,0),[HeldBudgetRial])+[SpentRial]<=[BudgetRial] AND [PlatformFundingBasisPoints] BETWEEN 0 AND 10000 AND [BranchFundingBasisPoints] BETWEEN 0 AND 10000 AND [PlatformFundingBasisPoints]+[BranchFundingBasisPoints]=10000");
                    table.CheckConstraint("CK_V2_Coupon_Capacity", "[EndsUtc]>[StartsUtc] AND [MinimumOrderRial]>=0 AND [TotalLimit]>0 AND [PerCustomerLimit] BETWEEN 1 AND [TotalLimit] AND [ReservedCount]>=0 AND [UsedCount]>=0 AND CONVERT(bigint,[ReservedCount])+[UsedCount]<=[TotalLimit]");
                    table.CheckConstraint("CK_V2_Coupon_Mode", "([FixedDiscountRial] IS NOT NULL AND [FixedDiscountRial]>0 AND [DiscountBasisPoints] IS NULL) OR ([FixedDiscountRial] IS NULL AND [DiscountBasisPoints] IS NOT NULL AND [DiscountBasisPoints] BETWEEN 1 AND 10000)");
                    table.ForeignKey(
                        name: "FK_CouponCampaigns_Branches_BranchId",
                        column: x => x.BranchId,
                        principalSchema: "dbo",
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_CouponCampaigns_Cities_CityId",
                        column: x => x.CityId,
                        principalSchema: "dbo",
                        principalTable: "Cities",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_CouponCampaigns_FestivalCampaigns_FestivalId_CityId",
                        columns: x => new { x.FestivalId, x.CityId },
                        principalSchema: "v2",
                        principalTable: "FestivalCampaigns",
                        principalColumns: new[] { "Id", "CityId" });
                });

            migrationBuilder.CreateTable(
                name: "FestivalMemberships",
                schema: "v2",
                columns: table => new
                {
                    FestivalId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    RequestedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DecidedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DecidedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FestivalMemberships", x => new { x.FestivalId, x.BranchId });
                    table.CheckConstraint("CK_V2_FestivalMembership_Decision", "([Status]=1 AND [DecidedUtc] IS NULL AND [DecidedById] IS NULL) OR ([Status] BETWEEN 2 AND 4 AND [DecidedUtc] IS NOT NULL AND [DecidedById] IS NOT NULL AND [DecidedUtc]>=[RequestedUtc])");
                    table.ForeignKey(
                        name: "FK_FestivalMemberships_AspNetUsers_DecidedById",
                        column: x => x.DecidedById,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_FestivalMemberships_Branches_BranchId",
                        column: x => x.BranchId,
                        principalSchema: "dbo",
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_FestivalMemberships_FestivalCampaigns_FestivalId",
                        column: x => x.FestivalId,
                        principalSchema: "v2",
                        principalTable: "FestivalCampaigns",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "AdvertisingFlights",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TariffId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    BudgetRial = table.Column<long>(type: "bigint", nullable: false),
                    SpentRial = table.Column<long>(type: "bigint", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdvertisingFlights", x => x.Id);
                    table.CheckConstraint("CK_V2_AdFlight_Budget", "[EndsUtc]>[StartsUtc] AND [BudgetRial]>0 AND [SpentRial]>=0 AND [SpentRial]<=[BudgetRial]");
                    table.ForeignKey(
                        name: "FK_AdvertisingFlights_AdvertisingTariffs_TariffId",
                        column: x => x.TariffId,
                        principalSchema: "v2",
                        principalTable: "AdvertisingTariffs",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_AdvertisingFlights_Branches_BranchId",
                        column: x => x.BranchId,
                        principalSchema: "dbo",
                        principalTable: "Branches",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "CouponReservations",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CouponId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    DiscountRial = table.Column<long>(type: "bigint", nullable: false),
                    PlatformFundingRial = table.Column<long>(type: "bigint", nullable: false),
                    BranchFundingRial = table.Column<long>(type: "bigint", nullable: false),
                    HeldUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CouponReservations", x => x.Id);
                    table.CheckConstraint("CK_V2_CouponReservation_Funding", "[DiscountRial]>0 AND [PlatformFundingRial]>=0 AND [BranchFundingRial]>=0 AND CONVERT(decimal(38,0),[PlatformFundingRial])+[BranchFundingRial]=[DiscountRial]");
                    table.CheckConstraint("CK_V2_CouponReservation_State", "[ExpiresUtc]>[HeldUtc] AND (([State]=1 AND [CompletedUtc] IS NULL) OR ([State] IN(2,3) AND [CompletedUtc] IS NOT NULL AND [CompletedUtc]>=[HeldUtc])) AND ([State]<>2 OR [PurchaseId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_CouponReservations_AspNetUsers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_CouponReservations_CouponCampaigns_CouponId",
                        column: x => x.CouponId,
                        principalSchema: "v2",
                        principalTable: "CouponCampaigns",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_CouponReservations_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalSchema: "dbo",
                        principalTable: "Purchases",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "AdvertisingEvents",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FlightId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EventKey = table.Column<string>(type: "varchar(130)", unicode: false, maxLength: 130, nullable: false),
                    Validation = table.Column<int>(type: "int", nullable: false),
                    ValidationReason = table.Column<string>(type: "varchar(120)", unicode: false, maxLength: 120, nullable: true),
                    BillableRial = table.Column<long>(type: "bigint", nullable: false),
                    SeenUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdvertisingEvents", x => x.Id);
                    table.CheckConstraint("CK_V2_AdEvent_Validation", "[Validation] BETWEEN 1 AND 3 AND [BillableRial]>=0 AND ([Validation]=2 OR [BillableRial]=0) AND ([Validation]<>3 OR [ValidationReason] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_AdvertisingEvents_AdvertisingFlights_FlightId",
                        column: x => x.FlightId,
                        principalSchema: "v2",
                        principalTable: "AdvertisingFlights",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_AdvertisingEvents_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalSchema: "dbo",
                        principalTable: "Purchases",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AdvertisingEvents_FlightId_EventKey",
                schema: "v2",
                table: "AdvertisingEvents",
                columns: new[] { "FlightId", "EventKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AdvertisingEvents_FlightId_SeenUtc_Validation",
                schema: "v2",
                table: "AdvertisingEvents",
                columns: new[] { "FlightId", "SeenUtc", "Validation" });

            migrationBuilder.CreateIndex(
                name: "IX_AdvertisingEvents_PurchaseId",
                schema: "v2",
                table: "AdvertisingEvents",
                column: "PurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_AdvertisingFlights_BranchId_StartsUtc_EndsUtc",
                schema: "v2",
                table: "AdvertisingFlights",
                columns: new[] { "BranchId", "StartsUtc", "EndsUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AdvertisingFlights_TariffId",
                schema: "v2",
                table: "AdvertisingFlights",
                column: "TariffId");

            migrationBuilder.CreateIndex(
                name: "IX_AdvertisingPlacements_CityId_Code",
                schema: "v2",
                table: "AdvertisingPlacements",
                columns: new[] { "CityId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AdvertisingTariffs_PlacementId_Billing_Revision",
                schema: "v2",
                table: "AdvertisingTariffs",
                columns: new[] { "PlacementId", "Billing", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_V2_AdTariff_Open",
                schema: "v2",
                table: "AdvertisingTariffs",
                columns: new[] { "PlacementId", "Billing" },
                unique: true,
                filter: "[EffectiveUntilUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CouponCampaigns_BranchId",
                schema: "v2",
                table: "CouponCampaigns",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_CouponCampaigns_CityId_Code",
                schema: "v2",
                table: "CouponCampaigns",
                columns: new[] { "CityId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CouponCampaigns_CityId_StartsUtc_EndsUtc",
                schema: "v2",
                table: "CouponCampaigns",
                columns: new[] { "CityId", "StartsUtc", "EndsUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CouponCampaigns_FestivalId_CityId",
                schema: "v2",
                table: "CouponCampaigns",
                columns: new[] { "FestivalId", "CityId" });

            migrationBuilder.CreateIndex(
                name: "IX_CouponReservations_CouponId_CustomerId_State_ExpiresUtc",
                schema: "v2",
                table: "CouponReservations",
                columns: new[] { "CouponId", "CustomerId", "State", "ExpiresUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CouponReservations_CouponId_PurchaseId",
                schema: "v2",
                table: "CouponReservations",
                columns: new[] { "CouponId", "PurchaseId" },
                unique: true,
                filter: "[PurchaseId] IS NOT NULL AND [State] IN(1,2)");

            migrationBuilder.CreateIndex(
                name: "IX_CouponReservations_CouponId_RequestId",
                schema: "v2",
                table: "CouponReservations",
                columns: new[] { "CouponId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CouponReservations_CustomerId",
                schema: "v2",
                table: "CouponReservations",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CouponReservations_PurchaseId",
                schema: "v2",
                table: "CouponReservations",
                column: "PurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_FestivalCampaigns_CityId_Slug",
                schema: "v2",
                table: "FestivalCampaigns",
                columns: new[] { "CityId", "Slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FestivalCampaigns_CityId_StartsUtc_EndsUtc",
                schema: "v2",
                table: "FestivalCampaigns",
                columns: new[] { "CityId", "StartsUtc", "EndsUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_FestivalMemberships_BranchId",
                schema: "v2",
                table: "FestivalMemberships",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_FestivalMemberships_DecidedById",
                schema: "v2",
                table: "FestivalMemberships",
                column: "DecidedById");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AdvertisingEvents",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "CouponReservations",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "FestivalMemberships",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "AdvertisingFlights",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "CouponCampaigns",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "AdvertisingTariffs",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "FestivalCampaigns",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "AdvertisingPlacements",
                schema: "v2");
        }
    }
}
