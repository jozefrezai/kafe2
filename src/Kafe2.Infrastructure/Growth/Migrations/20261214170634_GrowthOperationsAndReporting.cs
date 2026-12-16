using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Growth.Migrations
{
    /// <inheritdoc />
    public partial class GrowthOperationsAndReporting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ChannelConsents",
                schema: "v2",
                columns: table => new
                {
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<int>(type: "int", nullable: false),
                    PolicyRevision = table.Column<int>(type: "int", nullable: false),
                    GrantedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RevokedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChannelConsents", x => new { x.CustomerId, x.Channel });
                    table.CheckConstraint("CK_V2_Consent_Terms", "[Channel] BETWEEN 1 AND 4 AND [PolicyRevision]>0 AND ([RevokedUtc] IS NULL OR [RevokedUtc]>=[GrantedUtc])");
                    table.ForeignKey(
                        name: "FK_ChannelConsents_AspNetUsers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "CustomerGrowthPreferences",
                schema: "v2",
                columns: table => new
                {
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SavedAreaId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RadiusMeters = table.Column<int>(type: "int", nullable: true),
                    QuietFrom = table.Column<TimeOnly>(type: "time", nullable: true),
                    QuietUntil = table.Column<TimeOnly>(type: "time", nullable: true),
                    TimeZoneId = table.Column<string>(type: "varchar(80)", unicode: false, maxLength: 80, nullable: true),
                    DailyNoticeLimit = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerGrowthPreferences", x => x.CustomerId);
                    table.CheckConstraint("CK_V2_GrowthPrefs_Quiet", "([QuietFrom] IS NULL AND [QuietUntil] IS NULL) OR ([QuietFrom] IS NOT NULL AND [QuietUntil] IS NOT NULL AND [QuietFrom]<>[QuietUntil] AND [TimeZoneId] IS NOT NULL)");
                    table.CheckConstraint("CK_V2_GrowthPrefs_Radius", "([RadiusMeters] IS NULL OR ([SavedAreaId] IS NOT NULL AND [RadiusMeters] BETWEEN 100 AND 100000)) AND [DailyNoticeLimit] BETWEEN 0 AND 100");
                    table.ForeignKey(
                        name: "FK_CustomerGrowthPreferences_AspNetUsers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_CustomerGrowthPreferences_LocalAreas_SavedAreaId",
                        column: x => x.SavedAreaId,
                        principalSchema: "v2",
                        principalTable: "LocalAreas",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "GrowthContentRevisions",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ScopeKey = table.Column<string>(type: "varchar(36)", unicode: false, maxLength: 36, nullable: false),
                    ContentKey = table.Column<string>(type: "varchar(90)", unicode: false, maxLength: 90, nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    IsTheme = table.Column<bool>(type: "bit", nullable: false),
                    Published = table.Column<bool>(type: "bit", nullable: false),
                    SavedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SavedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrowthContentRevisions", x => x.Id);
                    table.CheckConstraint("CK_V2_GrowthContent_Payload", "[Revision]>0 AND ISJSON([PayloadJson])=1 AND LEN([PayloadJson])<=200000 AND (([CityId] IS NULL AND [ScopeKey]='global') OR ([CityId] IS NOT NULL AND LOWER(CONVERT(varchar(36),[CityId]))=[ScopeKey]))");
                    table.ForeignKey(
                        name: "FK_GrowthContentRevisions_AspNetUsers_SavedById",
                        column: x => x.SavedById,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_GrowthContentRevisions_Cities_CityId",
                        column: x => x.CityId,
                        principalSchema: "dbo",
                        principalTable: "Cities",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "GrowthMessageTemplates",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<int>(type: "int", nullable: false),
                    TemplateKey = table.Column<string>(type: "varchar(80)", unicode: false, maxLength: 80, nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    BodyTemplate = table.Column<string>(type: "nvarchar(max)", maxLength: 5000, nullable: false),
                    Published = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrowthMessageTemplates", x => x.Id);
                    table.UniqueConstraint("AK_GrowthMessageTemplates_Id_Channel", x => new { x.Id, x.Channel });
                    table.CheckConstraint("CK_V2_MessageTemplate_Revision", "[Revision]>0 AND [Channel] BETWEEN 1 AND 4 AND LEN([BodyTemplate])>0");
                });

            migrationBuilder.CreateTable(
                name: "GrowthRiskObservations",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SignalKey = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false),
                    RuleKey = table.Column<string>(type: "varchar(60)", unicode: false, maxLength: 60, nullable: false),
                    Severity = table.Column<int>(type: "int", nullable: false),
                    RecordedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReviewedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReviewedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrowthRiskObservations", x => x.Id);
                    table.CheckConstraint("CK_V2_Risk_Review", "[Severity] BETWEEN 1 AND 5 AND ([PurchaseId] IS NOT NULL OR [BranchId] IS NOT NULL) AND (([ReviewedById] IS NULL AND [ReviewedUtc] IS NULL) OR ([ReviewedById] IS NOT NULL AND [ReviewedUtc] IS NOT NULL AND [ReviewedUtc]>=[RecordedUtc]))");
                    table.ForeignKey(
                        name: "FK_GrowthRiskObservations_AspNetUsers_ReviewedById",
                        column: x => x.ReviewedById,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_GrowthRiskObservations_Branches_BranchId",
                        column: x => x.BranchId,
                        principalSchema: "dbo",
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_GrowthRiskObservations_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalSchema: "dbo",
                        principalTable: "Purchases",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "GrowthScheduledReports",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ManagerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AreaId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReportKey = table.Column<string>(type: "varchar(70)", unicode: false, maxLength: 70, nullable: false),
                    TimeZoneId = table.Column<string>(type: "varchar(80)", unicode: false, maxLength: 80, nullable: false),
                    ScheduleRule = table.Column<string>(type: "varchar(240)", unicode: false, maxLength: 240, nullable: false),
                    Channel = table.Column<int>(type: "int", nullable: false),
                    NextRunUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Enabled = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrowthScheduledReports", x => x.Id);
                    table.CheckConstraint("CK_V2_Report_Queued", "[Channel] BETWEEN 1 AND 4 AND ([Enabled]=0 OR [NextRunUtc] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_GrowthScheduledReports_AspNetUsers_ManagerId",
                        column: x => x.ManagerId,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_GrowthScheduledReports_LocalAreas_AreaId",
                        column: x => x.AreaId,
                        principalSchema: "v2",
                        principalTable: "LocalAreas",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "GrowthSupportThreads",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    OpenedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ClosedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrowthSupportThreads", x => x.Id);
                    table.UniqueConstraint("AK_GrowthSupportThreads_Id_CustomerId", x => new { x.Id, x.CustomerId });
                    table.CheckConstraint("CK_V2_GrowthThread_Dates", "[ClosedUtc] IS NULL OR [ClosedUtc]>=[OpenedUtc]");
                    table.ForeignKey(
                        name: "FK_GrowthSupportThreads_AspNetUsers_CustomerId",
                        column: x => x.CustomerId,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "NoticeSubscriptions",
                schema: "v2",
                columns: table => new
                {
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<int>(type: "int", nullable: false),
                    Topic = table.Column<string>(type: "varchar(65)", unicode: false, maxLength: 65, nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    MinGapMinutes = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NoticeSubscriptions", x => new { x.CustomerId, x.Channel, x.Topic });
                    table.CheckConstraint("CK_V2_Subscription_Frequency", "[MinGapMinutes] BETWEEN 0 AND 525600 AND LEN([Topic])>0");
                    table.ForeignKey(
                        name: "FK_NoticeSubscriptions_ChannelConsents_CustomerId_Channel",
                        columns: x => new { x.CustomerId, x.Channel },
                        principalSchema: "v2",
                        principalTable: "ChannelConsents",
                        principalColumns: new[] { "CustomerId", "Channel" });
                });

            migrationBuilder.CreateTable(
                name: "GrowthDeliveries",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TemplateId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<int>(type: "int", nullable: false),
                    EventKey = table.Column<string>(type: "varchar(130)", unicode: false, maxLength: 130, nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    DueUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SentUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CostRial = table.Column<long>(type: "bigint", nullable: false),
                    ProviderReceiptDigest = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrowthDeliveries", x => x.Id);
                    table.CheckConstraint("CK_V2_Delivery_State", "[Attempts]>=0 AND [CostRial]>=0 AND (([State]=2 AND [SentUtc] IS NOT NULL) OR ([State] IN(1,3,4) AND [SentUtc] IS NULL AND [CostRial]=0))");
                    table.ForeignKey(
                        name: "FK_GrowthDeliveries_ChannelConsents_CustomerId_Channel",
                        columns: x => new { x.CustomerId, x.Channel },
                        principalSchema: "v2",
                        principalTable: "ChannelConsents",
                        principalColumns: new[] { "CustomerId", "Channel" });
                    table.ForeignKey(
                        name: "FK_GrowthDeliveries_GrowthMessageTemplates_TemplateId_Channel",
                        columns: x => new { x.TemplateId, x.Channel },
                        principalSchema: "v2",
                        principalTable: "GrowthMessageTemplates",
                        principalColumns: new[] { "Id", "Channel" });
                });

            migrationBuilder.CreateTable(
                name: "GrowthSupportMessages",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ThreadId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AuthorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProtectedBody = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrowthSupportMessages", x => x.Id);
                    table.CheckConstraint("CK_V2_GrowthMessage_Size", "DATALENGTH([ProtectedBody]) BETWEEN 16 AND 24000");
                    table.ForeignKey(
                        name: "FK_GrowthSupportMessages_AspNetUsers_AuthorId",
                        column: x => x.AuthorId,
                        principalSchema: "dbo",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_GrowthSupportMessages_GrowthSupportThreads_ThreadId",
                        column: x => x.ThreadId,
                        principalSchema: "v2",
                        principalTable: "GrowthSupportThreads",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "GrowthSupportReviews",
                schema: "v2",
                columns: table => new
                {
                    ThreadId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Stars = table.Column<int>(type: "int", nullable: false),
                    SubmittedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrowthSupportReviews", x => x.ThreadId);
                    table.CheckConstraint("CK_V2_GrowthReview_Range", "[Stars] BETWEEN 1 AND 5");
                    table.ForeignKey(
                        name: "FK_GrowthSupportReviews_GrowthSupportThreads_ThreadId_CustomerId",
                        columns: x => new { x.ThreadId, x.CustomerId },
                        principalSchema: "v2",
                        principalTable: "GrowthSupportThreads",
                        principalColumns: new[] { "Id", "CustomerId" });
                });

            migrationBuilder.CreateTable(
                name: "GrowthSupportAttachments",
                schema: "v2",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PrivateStorageKey = table.Column<string>(type: "varchar(120)", unicode: false, maxLength: 120, nullable: false),
                    MediaType = table.Column<string>(type: "varchar(70)", unicode: false, maxLength: 70, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Approved = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrowthSupportAttachments", x => x.Id);
                    table.CheckConstraint("CK_V2_GrowthAttachment_Size", "[SizeBytes] BETWEEN 1 AND 20000000");
                    table.ForeignKey(
                        name: "FK_GrowthSupportAttachments_GrowthSupportMessages_MessageId",
                        column: x => x.MessageId,
                        principalSchema: "v2",
                        principalTable: "GrowthSupportMessages",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerGrowthPreferences_SavedAreaId",
                schema: "v2",
                table: "CustomerGrowthPreferences",
                column: "SavedAreaId");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthContentRevisions_CityId",
                schema: "v2",
                table: "GrowthContentRevisions",
                column: "CityId");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthContentRevisions_SavedById",
                schema: "v2",
                table: "GrowthContentRevisions",
                column: "SavedById");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthContentRevisions_ScopeKey_ContentKey_IsTheme_Revision",
                schema: "v2",
                table: "GrowthContentRevisions",
                columns: new[] { "ScopeKey", "ContentKey", "IsTheme", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_V2_GrowthContent_Published",
                schema: "v2",
                table: "GrowthContentRevisions",
                columns: new[] { "ScopeKey", "ContentKey", "IsTheme" },
                unique: true,
                filter: "[Published]=1");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthDeliveries_CustomerId_Channel_EventKey",
                schema: "v2",
                table: "GrowthDeliveries",
                columns: new[] { "CustomerId", "Channel", "EventKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GrowthDeliveries_State_DueUtc",
                schema: "v2",
                table: "GrowthDeliveries",
                columns: new[] { "State", "DueUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_GrowthDeliveries_TemplateId_Channel",
                schema: "v2",
                table: "GrowthDeliveries",
                columns: new[] { "TemplateId", "Channel" });

            migrationBuilder.CreateIndex(
                name: "IX_GrowthMessageTemplates_Channel_TemplateKey_Revision",
                schema: "v2",
                table: "GrowthMessageTemplates",
                columns: new[] { "Channel", "TemplateKey", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_V2_MessageTemplate_Published",
                schema: "v2",
                table: "GrowthMessageTemplates",
                columns: new[] { "Channel", "TemplateKey" },
                unique: true,
                filter: "[Published]=1");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthRiskObservations_BranchId",
                schema: "v2",
                table: "GrowthRiskObservations",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthRiskObservations_PurchaseId",
                schema: "v2",
                table: "GrowthRiskObservations",
                column: "PurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthRiskObservations_ReviewedById",
                schema: "v2",
                table: "GrowthRiskObservations",
                column: "ReviewedById");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthRiskObservations_ReviewedUtc_RecordedUtc",
                schema: "v2",
                table: "GrowthRiskObservations",
                columns: new[] { "ReviewedUtc", "RecordedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_GrowthRiskObservations_RuleKey_SignalKey",
                schema: "v2",
                table: "GrowthRiskObservations",
                columns: new[] { "RuleKey", "SignalKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GrowthScheduledReports_AreaId",
                schema: "v2",
                table: "GrowthScheduledReports",
                column: "AreaId");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthScheduledReports_Enabled_NextRunUtc",
                schema: "v2",
                table: "GrowthScheduledReports",
                columns: new[] { "Enabled", "NextRunUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_GrowthScheduledReports_ManagerId",
                schema: "v2",
                table: "GrowthScheduledReports",
                column: "ManagerId");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthSupportAttachments_MessageId",
                schema: "v2",
                table: "GrowthSupportAttachments",
                column: "MessageId");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthSupportAttachments_PrivateStorageKey",
                schema: "v2",
                table: "GrowthSupportAttachments",
                column: "PrivateStorageKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GrowthSupportMessages_AuthorId",
                schema: "v2",
                table: "GrowthSupportMessages",
                column: "AuthorId");

            migrationBuilder.CreateIndex(
                name: "IX_GrowthSupportMessages_ThreadId_CreatedUtc",
                schema: "v2",
                table: "GrowthSupportMessages",
                columns: new[] { "ThreadId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_GrowthSupportReviews_ThreadId_CustomerId",
                schema: "v2",
                table: "GrowthSupportReviews",
                columns: new[] { "ThreadId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_GrowthSupportThreads_CustomerId_OpenedUtc",
                schema: "v2",
                table: "GrowthSupportThreads",
                columns: new[] { "CustomerId", "OpenedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustomerGrowthPreferences",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "GrowthContentRevisions",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "GrowthDeliveries",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "GrowthRiskObservations",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "GrowthScheduledReports",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "GrowthSupportAttachments",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "GrowthSupportReviews",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "NoticeSubscriptions",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "GrowthMessageTemplates",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "GrowthSupportMessages",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "ChannelConsents",
                schema: "v2");

            migrationBuilder.DropTable(
                name: "GrowthSupportThreads",
                schema: "v2");
        }
    }
}
