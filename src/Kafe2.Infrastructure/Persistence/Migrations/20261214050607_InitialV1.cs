using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kafe2.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialV1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AspNetRoles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    NormalizedName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    ConcurrencyStamp = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetRoles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUsers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    NormalizedUserName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    NormalizedEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    EmailConfirmed = table.Column<bool>(type: "bit", nullable: false),
                    PasswordHash = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SecurityStamp = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ConcurrencyStamp = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    PhoneNumber = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    PhoneNumberConfirmed = table.Column<bool>(type: "bit", nullable: false),
                    TwoFactorEnabled = table.Column<bool>(type: "bit", nullable: false),
                    LockoutEnd = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LockoutEnabled = table.Column<bool>(type: "bit", nullable: false),
                    AccessFailedCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUsers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Cities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    TimeZoneId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Cities", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InboxReceipts",
                columns: table => new
                {
                    Consumer = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false),
                    EventKey = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    ReceivedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InboxReceipts", x => new { x.Consumer, x.EventKey });
                });

            migrationBuilder.CreateTable(
                name: "OutboxEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventKey = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    ContractName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    ContractVersion = table.Column<int>(type: "int", nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    OccurredUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DispatchedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxEvents", x => x.Id);
                    table.CheckConstraint("CK_OutboxEvent_Contract", "[ContractVersion] > 0 AND ISJSON([PayloadJson]) = 1");
                });

            migrationBuilder.CreateTable(
                name: "Permissions",
                columns: table => new
                {
                    Key = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Permissions", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "ScheduledJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobKey = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false),
                    TargetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NextAttemptUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LeaseToken = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseExpiresUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduledJobs", x => x.Id);
                    table.CheckConstraint("CK_ScheduledJob_Lease", "([State] = 2 AND [LeaseToken] IS NOT NULL AND [LeaseExpiresUtc] IS NOT NULL) OR ([State] <> 2 AND [LeaseToken] IS NULL AND [LeaseExpiresUtc] IS NULL)");
                    table.CheckConstraint("CK_ScheduledJob_State", "[Attempts] >= 0 AND [State] BETWEEN 1 AND 4");
                });

            migrationBuilder.CreateTable(
                name: "AspNetRoleClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClaimType = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ClaimValue = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetRoleClaims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AspNetRoleClaims_AspNetRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClaimType = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ClaimValue = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserClaims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AspNetUserClaims_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserLogins",
                columns: table => new
                {
                    LoginProvider = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    ProviderKey = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    ProviderDisplayName = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserLogins", x => new { x.LoginProvider, x.ProviderKey });
                    table.ForeignKey(
                        name: "FK_AspNetUserLogins_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserRoles",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserRoles", x => new { x.UserId, x.RoleId });
                    table.ForeignKey(
                        name: "FK_AspNetUserRoles_AspNetRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AspNetUserRoles_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserTokens",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LoginProvider = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Value = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserTokens", x => new { x.UserId, x.LoginProvider, x.Name });
                    table.ForeignKey(
                        name: "FK_AspNetUserTokens_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Businesses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PublicName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecruitedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Type = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Businesses", x => x.Id);
                    table.CheckConstraint("CK_Business_Type", "[Type] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_Businesses_AspNetUsers_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Businesses_AspNetUsers_RecruitedById",
                        column: x => x.RecruitedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UserNotifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecipientId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventKey = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    TemplateKey = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    DueUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DeliveredUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserNotifications", x => x.Id);
                    table.CheckConstraint("CK_UserNotification_State", "[State] BETWEEN 1 AND 4 AND ([State] <> 2 OR [DeliveredUtc] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_UserNotifications_AspNetUsers_RecipientId",
                        column: x => x.RecipientId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RolePermissions",
                columns: table => new
                {
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PermissionKey = table.Column<string>(type: "nvarchar(96)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RolePermissions", x => new { x.RoleId, x.PermissionKey });
                    table.ForeignKey(
                        name: "FK_RolePermissions_AspNetRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RolePermissions_Permissions_PermissionKey",
                        column: x => x.PermissionKey,
                        principalTable: "Permissions",
                        principalColumn: "Key",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Branches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BusinessId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Address = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: false),
                    Latitude = table.Column<decimal>(type: "decimal(9,6)", precision: 9, scale: 6, nullable: true),
                    Longitude = table.Column<decimal>(type: "decimal(9,6)", precision: 9, scale: 6, nullable: true),
                    BusinessReview = table.Column<int>(type: "int", nullable: false),
                    OwnerAcceptance = table.Column<int>(type: "int", nullable: false),
                    MapReview = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Branches", x => x.Id);
                    table.CheckConstraint("CK_Branch_ApprovedMap", "[MapReview] <> 1 OR [Latitude] IS NOT NULL");
                    table.CheckConstraint("CK_Branch_Coordinates", "([Latitude] IS NULL AND [Longitude] IS NULL) OR ([Latitude] IS NOT NULL AND [Longitude] IS NOT NULL AND [Latitude] BETWEEN -90 AND 90 AND [Longitude] BETWEEN -180 AND 180)");
                    table.CheckConstraint("CK_Branch_Reviews", "[BusinessReview] BETWEEN 0 AND 3 AND [OwnerAcceptance] BETWEEN 0 AND 3 AND [MapReview] BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_Branches_Businesses_BusinessId",
                        column: x => x.BusinessId,
                        principalTable: "Businesses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Branches_Cities_CityId",
                        column: x => x.CityId,
                        principalTable: "Cities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AuditRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CorrelationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false),
                    TargetKind = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false),
                    TargetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReasonCode = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: true),
                    RecordedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AuditRecords_AspNetUsers_ActorId",
                        column: x => x.ActorId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AuditRecords_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BranchOffers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DraftedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DiscountBasisPoints = table.Column<int>(type: "int", nullable: false),
                    FirstLocalDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LastLocalDate = table.Column<DateOnly>(type: "date", nullable: false),
                    StartsAtLocal = table.Column<TimeOnly>(type: "time", nullable: false),
                    EndsAtLocal = table.Column<TimeOnly>(type: "time", nullable: false),
                    QuotaPerWindow = table.Column<int>(type: "int", nullable: false),
                    OwnerApproval = table.Column<int>(type: "int", nullable: false),
                    ManagerApproval = table.Column<int>(type: "int", nullable: false),
                    StoppedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchOffers", x => x.Id);
                    table.UniqueConstraint("AK_BranchOffers_BranchId_Id", x => new { x.BranchId, x.Id });
                    table.CheckConstraint("CK_BranchOffer_Rate", "[DiscountBasisPoints] BETWEEN 1 AND 10000 AND [QuotaPerWindow] > 0");
                    table.CheckConstraint("CK_BranchOffer_Review", "[OwnerApproval] BETWEEN 0 AND 3 AND [ManagerApproval] BETWEEN 0 AND 3 AND ([ManagerApproval] <> 1 OR [OwnerApproval] = 1)");
                    table.CheckConstraint("CK_BranchOffer_Window", "[FirstLocalDate] <= [LastLocalDate] AND [StartsAtLocal] <> [EndsAtLocal]");
                    table.ForeignKey(
                        name: "FK_BranchOffers_AspNetUsers_DraftedById",
                        column: x => x.DraftedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BranchOffers_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BranchVerifications",
                columns: table => new
                {
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerLegalName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    PostalCode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    NationalIdCiphertext = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    IbanCiphertext = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    VenueImageKey = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchVerifications", x => x.BranchId);
                    table.ForeignKey(
                        name: "FK_BranchVerifications_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CommissionSchedules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    EffectiveFromUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EffectiveUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommissionSchedules", x => x.Id);
                    table.UniqueConstraint("AK_CommissionSchedules_BranchId_Id", x => new { x.BranchId, x.Id });
                    table.CheckConstraint("CK_CommissionSchedule_Revision", "[Revision] > 0 AND ([EffectiveUntilUtc] IS NULL OR [EffectiveFromUtc] < [EffectiveUntilUtc])");
                    table.ForeignKey(
                        name: "FK_CommissionSchedules_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FavoriteBranches",
                columns: table => new
                {
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AddedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FavoriteBranches", x => new { x.CustomerId, x.BranchId });
                    table.ForeignKey(
                        name: "FK_FavoriteBranches_AspNetUsers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FavoriteBranches_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "IntegrationRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    ProviderKey = table.Column<string>(type: "nvarchar(72)", maxLength: 72, nullable: false),
                    EnvironmentName = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    Priority = table.Column<int>(type: "int", nullable: false),
                    SecretReference = table.Column<string>(type: "nvarchar(240)", maxLength: 240, nullable: true),
                    PublicSettingsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    EffectiveUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    LiveVerifiedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntegrationRevisions", x => x.Id);
                    table.CheckConstraint("CK_IntegrationRevision_LiveApproval", "[Enabled] = 0 OR [EnvironmentName] <> 'Live' OR [LiveVerifiedUtc] IS NOT NULL");
                    table.CheckConstraint("CK_IntegrationRevision_ScopeAndType", "([BranchId] IS NULL OR [CityId] IS NULL) AND [Kind] BETWEEN 1 AND 4 AND [Revision] > 0 AND [Priority] >= 0 AND ISJSON([PublicSettingsJson]) = 1");
                    table.ForeignKey(
                        name: "FK_IntegrationRevisions_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_IntegrationRevisions_Cities_CityId",
                        column: x => x.CityId,
                        principalTable: "Cities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LedgerAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LedgerAccounts", x => x.Id);
                    table.CheckConstraint("CK_LedgerAccount_Scope", "([Kind] IN (3,4) AND [CustomerId] IS NOT NULL AND [BranchId] IS NULL) OR ([Kind] = 5 AND [BranchId] IS NOT NULL AND [CustomerId] IS NULL) OR ([Kind] IN (1,2,6,7) AND [CustomerId] IS NULL AND [BranchId] IS NULL)");
                    table.ForeignKey(
                        name: "FK_LedgerAccounts_AspNetUsers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LedgerAccounts_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MenuCategories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MenuCategories", x => x.Id);
                    table.UniqueConstraint("AK_MenuCategories_BranchId_Id", x => new { x.BranchId, x.Id });
                    table.ForeignKey(
                        name: "FK_MenuCategories_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OperatingHours",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Weekday = table.Column<int>(type: "int", nullable: false),
                    OpensAt = table.Column<TimeOnly>(type: "time", nullable: false),
                    ClosesAt = table.Column<TimeOnly>(type: "time", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OperatingHours", x => x.Id);
                    table.CheckConstraint("CK_OperatingHours_Day", "[Weekday] BETWEEN 0 AND 6 AND [OpensAt] <> [ClosesAt]");
                    table.ForeignKey(
                        name: "FK_OperatingHours_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScopedRoleAssignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CityId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScopedRoleAssignments", x => x.Id);
                    table.CheckConstraint("CK_RoleAssignment_Scope", "[BranchId] IS NULL OR [CityId] IS NULL");
                    table.ForeignKey(
                        name: "FK_ScopedRoleAssignments_AspNetRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScopedRoleAssignments_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScopedRoleAssignments_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScopedRoleAssignments_Cities_CityId",
                        column: x => x.CityId,
                        principalTable: "Cities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SeatResources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Label = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Seats = table.Column<int>(type: "int", nullable: false),
                    OnlineSeats = table.Column<int>(type: "int", nullable: false),
                    DefaultVisitMinutes = table.Column<int>(type: "int", nullable: false),
                    CleanupMinutes = table.Column<int>(type: "int", nullable: false),
                    MinimumKind = table.Column<int>(type: "int", nullable: false),
                    MinimumRial = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeatResources", x => x.Id);
                    table.UniqueConstraint("AK_SeatResources_BranchId_Id", x => new { x.BranchId, x.Id });
                    table.CheckConstraint("CK_SeatResource_Capacity", "[Seats] > 0 AND [OnlineSeats] BETWEEN 0 AND [Seats]");
                    table.CheckConstraint("CK_SeatResource_Policy", "[DefaultVisitMinutes] > 0 AND [CleanupMinutes] >= 0 AND [MinimumRial] >= 0 AND [MinimumKind] BETWEEN 0 AND 2 AND ([MinimumKind] <> 0 OR [MinimumRial] = 0)");
                    table.ForeignKey(
                        name: "FK_SeatResources_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CommissionTiers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScheduleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MinimumRialInclusive = table.Column<long>(type: "bigint", nullable: false),
                    MaximumRialInclusive = table.Column<long>(type: "bigint", nullable: true),
                    RateBasisPoints = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommissionTiers", x => x.Id);
                    table.CheckConstraint("CK_CommissionTier_RateAndRange", "[RateBasisPoints] BETWEEN 0 AND 10000 AND [MinimumRialInclusive] >= 0 AND ([MaximumRialInclusive] IS NULL OR [MaximumRialInclusive] >= [MinimumRialInclusive])");
                    table.ForeignKey(
                        name: "FK_CommissionTiers_CommissionSchedules_ScheduleId",
                        column: x => x.ScheduleId,
                        principalTable: "CommissionSchedules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MenuItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(180)", maxLength: 180, nullable: false),
                    Ingredients = table.Column<string>(type: "nvarchar(1500)", maxLength: 1500, nullable: false),
                    PublicImageKey = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    PreparationMinutes = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MenuItems", x => x.Id);
                    table.UniqueConstraint("AK_MenuItems_BranchId_Id", x => new { x.BranchId, x.Id });
                    table.CheckConstraint("CK_MenuItem_KindAndPrep", "[Kind] IN (1, 2, 3) AND [PreparationMinutes] >= 0");
                    table.ForeignKey(
                        name: "FK_MenuItems_MenuCategories_BranchId_CategoryId",
                        columns: x => new { x.BranchId, x.CategoryId },
                        principalTable: "MenuCategories",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Bookings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SeatResourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PartySize = table.Column<int>(type: "int", nullable: false),
                    StartsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    VisitEndsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    BlocksUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    HoldExpiresUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    State = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Bookings", x => x.Id);
                    table.UniqueConstraint("AK_Bookings_BranchId_Id", x => new { x.BranchId, x.Id });
                    table.CheckConstraint("CK_Booking_PartyAndHold", "[PartySize] > 0 AND [State] BETWEEN 1 AND 7 AND ([State] <> 1 OR [HoldExpiresUtc] IS NOT NULL)");
                    table.CheckConstraint("CK_Booking_Window", "[StartsUtc] < [VisitEndsUtc] AND [VisitEndsUtc] <= [BlocksUntilUtc]");
                    table.ForeignKey(
                        name: "FK_Bookings_AspNetUsers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Bookings_SeatResources_BranchId_SeatResourceId",
                        columns: x => new { x.BranchId, x.SeatResourceId },
                        principalTable: "SeatResources",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BranchClosures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SeatResourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    StartsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BranchClosures", x => x.Id);
                    table.CheckConstraint("CK_BranchClosure_Window", "[StartsUtc] < [EndsUtc]");
                    table.ForeignKey(
                        name: "FK_BranchClosures_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BranchClosures_SeatResources_BranchId_SeatResourceId",
                        columns: x => new { x.BranchId, x.SeatResourceId },
                        principalTable: "SeatResources",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SeatOccupancies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SeatResourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    StartsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndsUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeatOccupancies", x => x.Id);
                    table.CheckConstraint("CK_SeatOccupancy_Window", "[StartsUtc] < [EndsUtc] AND [Kind] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_SeatOccupancies_SeatResources_BranchId_SeatResourceId",
                        columns: x => new { x.BranchId, x.SeatResourceId },
                        principalTable: "SeatResources",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MenuAddOns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    PriceRial = table.Column<long>(type: "bigint", nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MenuAddOns", x => x.Id);
                    table.CheckConstraint("CK_MenuAddOn_Rial", "[PriceRial] >= 0");
                    table.ForeignKey(
                        name: "FK_MenuAddOns_MenuItems_BranchId_ItemId",
                        columns: x => new { x.BranchId, x.ItemId },
                        principalTable: "MenuItems",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MenuServingWindows",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Weekday = table.Column<int>(type: "int", nullable: false),
                    FromLocal = table.Column<TimeOnly>(type: "time", nullable: false),
                    UntilLocal = table.Column<TimeOnly>(type: "time", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MenuServingWindows", x => x.Id);
                    table.CheckConstraint("CK_MenuServingWindow_LocalTime", "[Weekday] BETWEEN 0 AND 6 AND [FromLocal] <> [UntilLocal]");
                    table.ForeignKey(
                        name: "FK_MenuServingWindows_MenuItems_BranchId_ItemId",
                        columns: x => new { x.BranchId, x.ItemId },
                        principalTable: "MenuItems",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MenuVariants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SizeName = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    StockOnHand = table.Column<int>(type: "int", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MenuVariants", x => x.Id);
                    table.UniqueConstraint("AK_MenuVariants_BranchId_Id", x => new { x.BranchId, x.Id });
                    table.CheckConstraint("CK_MenuVariant_Stock", "[StockOnHand] IS NULL OR [StockOnHand] >= 0");
                    table.ForeignKey(
                        name: "FK_MenuVariants_MenuItems_BranchId_ItemId",
                        columns: x => new { x.BranchId, x.ItemId },
                        principalTable: "MenuItems",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BookingExtensions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BookingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    DecidedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookingExtensions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BookingExtensions_AspNetUsers_DecidedById",
                        column: x => x.DecidedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BookingExtensions_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BookingTransfers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BookingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecipientId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RecipientLookupHash = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    State = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookingTransfers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BookingTransfers_AspNetUsers_RecipientId",
                        column: x => x.RecipientId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BookingTransfers_AspNetUsers_RequestedById",
                        column: x => x.RequestedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BookingTransfers_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EntryCredentials",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BookingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    SecretDigest = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ExpiresUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    InvalidatedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EntryCredentials", x => x.Id);
                    table.UniqueConstraint("AK_EntryCredentials_BookingId_Id", x => new { x.BookingId, x.Id });
                    table.CheckConstraint("CK_EntryCredential_Kind", "[Kind] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_EntryCredentials_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Purchases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BookingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OfferId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CommissionScheduleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    NominalRial = table.Column<long>(type: "bigint", nullable: false),
                    PayableRial = table.Column<long>(type: "bigint", nullable: false),
                    DiscountBasisPoints = table.Column<int>(type: "int", nullable: false),
                    PolicySnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PurchasedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Purchases", x => x.Id);
                    table.CheckConstraint("CK_Purchase_Snapshot", "[Kind] IN (1, 2) AND [NominalRial] >= 0 AND [PayableRial] BETWEEN 0 AND [NominalRial] AND [DiscountBasisPoints] BETWEEN 0 AND 10000 AND ISJSON([PolicySnapshotJson]) = 1");
                    table.ForeignKey(
                        name: "FK_Purchases_AspNetUsers_PayerId",
                        column: x => x.PayerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Purchases_Bookings_BranchId_BookingId",
                        columns: x => new { x.BranchId, x.BookingId },
                        principalTable: "Bookings",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Purchases_BranchOffers_BranchId_OfferId",
                        columns: x => new { x.BranchId, x.OfferId },
                        principalTable: "BranchOffers",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Purchases_CommissionSchedules_BranchId_CommissionScheduleId",
                        columns: x => new { x.BranchId, x.CommissionScheduleId },
                        principalTable: "CommissionSchedules",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MenuBundleParts",
                columns: table => new
                {
                    BundleItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VariantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MenuBundleParts", x => new { x.BundleItemId, x.VariantId });
                    table.CheckConstraint("CK_MenuBundlePart_Quantity", "[Quantity] > 0");
                    table.ForeignKey(
                        name: "FK_MenuBundleParts_MenuItems_BranchId_BundleItemId",
                        columns: x => new { x.BranchId, x.BundleItemId },
                        principalTable: "MenuItems",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MenuBundleParts_MenuVariants_BranchId_VariantId",
                        columns: x => new { x.BranchId, x.VariantId },
                        principalTable: "MenuVariants",
                        principalColumns: new[] { "BranchId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MenuVariantPrices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VariantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PriceRial = table.Column<long>(type: "bigint", nullable: false),
                    EffectiveFromUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EffectiveUntilUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MenuVariantPrices", x => x.Id);
                    table.CheckConstraint("CK_MenuVariantPrice_Rial", "[PriceRial] >= 0");
                    table.CheckConstraint("CK_MenuVariantPrice_Window", "[EffectiveUntilUtc] IS NULL OR [EffectiveFromUtc] < [EffectiveUntilUtc]");
                    table.ForeignKey(
                        name: "FK_MenuVariantPrices_MenuVariants_VariantId",
                        column: x => x.VariantId,
                        principalTable: "MenuVariants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Visits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BookingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EntryCredentialId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ArrivedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Visits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Visits_EntryCredentials_BookingId_EntryCredentialId",
                        columns: x => new { x.BookingId, x.EntryCredentialId },
                        principalTable: "EntryCredentials",
                        principalColumns: new[] { "BookingId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LedgerDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AdjustsDocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EventKey = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LedgerDocuments", x => x.Id);
                    table.CheckConstraint("CK_LedgerDocument_Adjustment", "[AdjustsDocumentId] IS NULL OR [AdjustsDocumentId] <> [Id]");
                    table.ForeignKey(
                        name: "FK_LedgerDocuments_LedgerDocuments_AdjustsDocumentId",
                        column: x => x.AdjustsDocumentId,
                        principalTable: "LedgerDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LedgerDocuments_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalTable: "Purchases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PurchaseInvoices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    IssuedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NominalRial = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    IssuedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    AutoAcceptAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FinalizedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseInvoices", x => x.Id);
                    table.UniqueConstraint("AK_PurchaseInvoices_PurchaseId_Id", x => new { x.PurchaseId, x.Id });
                    table.CheckConstraint("CK_Invoice_Values", "[Revision] > 0 AND [NominalRial] >= 0 AND [State] BETWEEN 1 AND 4 AND [AutoAcceptAtUtc] >= [IssuedUtc] AND ([FinalizedAtUtc] IS NULL OR [FinalizedAtUtc] >= [IssuedUtc])");
                    table.ForeignKey(
                        name: "FK_PurchaseInvoices_AspNetUsers_IssuedById",
                        column: x => x.IssuedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseInvoices_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalTable: "Purchases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PurchaseLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MenuVariantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DescriptionSnapshot = table.Column<string>(type: "nvarchar(240)", maxLength: 240, nullable: false),
                    UnitRial = table.Column<long>(type: "bigint", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    OptionsSnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseLines", x => x.Id);
                    table.CheckConstraint("CK_PurchaseLine_Values", "[UnitRial] >= 0 AND [Quantity] > 0 AND ISJSON([OptionsSnapshotJson]) = 1");
                    table.ForeignKey(
                        name: "FK_PurchaseLines_MenuVariants_MenuVariantId",
                        column: x => x.MenuVariantId,
                        principalTable: "MenuVariants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseLines_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalTable: "Purchases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PurchasePayments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsOnsiteIncrease = table.Column<bool>(type: "bit", nullable: false),
                    NominalRial = table.Column<long>(type: "bigint", nullable: false),
                    DiscountBasisPoints = table.Column<int>(type: "int", nullable: false),
                    TotalRial = table.Column<long>(type: "bigint", nullable: false),
                    WalletRial = table.Column<long>(type: "bigint", nullable: false),
                    GatewayRial = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchasePayments", x => x.Id);
                    table.CheckConstraint("CK_Payment_Sources", "[TotalRial] >= 0 AND [NominalRial] >= [TotalRial] AND [WalletRial] BETWEEN 0 AND [TotalRial] AND [GatewayRial] = [TotalRial] - [WalletRial] AND [DiscountBasisPoints] BETWEEN 0 AND 10000 AND [State] BETWEEN 1 AND 6");
                    table.ForeignKey(
                        name: "FK_PurchasePayments_AspNetUsers_RequestedById",
                        column: x => x.RequestedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchasePayments_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalTable: "Purchases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SupportTickets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OpenedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Subject = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    PrivateMessage = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    OpenedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportTickets", x => x.Id);
                    table.CheckConstraint("CK_SupportTicket_State", "[State] BETWEEN 1 AND 4");
                    table.ForeignKey(
                        name: "FK_SupportTickets_AspNetUsers_OpenedById",
                        column: x => x.OpenedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupportTickets_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalTable: "Purchases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VisitRatings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubmittedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Stars = table.Column<int>(type: "int", nullable: false),
                    ManagerOnlyComment = table.Column<string>(type: "nvarchar(1800)", maxLength: 1800, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VisitRatings", x => x.Id);
                    table.CheckConstraint("CK_VisitRating_Stars", "[Stars] BETWEEN 1 AND 5");
                    table.ForeignKey(
                        name: "FK_VisitRatings_AspNetUsers_SubmittedById",
                        column: x => x.SubmittedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VisitRatings_Visits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "Visits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LedgerEntries",
                columns: table => new
                {
                    DocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LineNumber = table.Column<int>(type: "int", nullable: false),
                    AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Side = table.Column<int>(type: "int", nullable: false),
                    AmountRial = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LedgerEntries", x => new { x.DocumentId, x.LineNumber });
                    table.CheckConstraint("CK_LedgerEntry_AmountSide", "[LineNumber] > 0 AND [Side] IN (1, 2) AND [AmountRial] > 0");
                    table.ForeignKey(
                        name: "FK_LedgerEntries_LedgerAccounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "LedgerAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LedgerEntries_LedgerDocuments_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "LedgerDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SettlementRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ObligationDocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AmountRial = table.Column<long>(type: "bigint", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    BankReference = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    State = table.Column<int>(type: "int", nullable: false),
                    EligibleUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SentUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ConfirmedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SettlementRequests", x => x.Id);
                    table.CheckConstraint("CK_Settlement_Values", "[State] BETWEEN 1 AND 5 AND [AmountRial] > 0 AND ([State] <> 4 OR [ConfirmedUtc] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_SettlementRequests_LedgerDocuments_ObligationDocumentId",
                        column: x => x.ObligationDocumentId,
                        principalTable: "LedgerDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SettlementRequests_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalTable: "Purchases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PurchaseCases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PurchaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RequestedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DecidedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    PrivateReason = table.Column<string>(type: "nvarchar(1800)", maxLength: 1800, nullable: false),
                    OpenedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ResolvedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PurchaseCases", x => x.Id);
                    table.CheckConstraint("CK_PurchaseCase_Values", "[Kind] BETWEEN 1 AND 4 AND [State] BETWEEN 0 AND 3 AND ([Kind] <> 2 OR [InvoiceId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_PurchaseCases_AspNetUsers_DecidedById",
                        column: x => x.DecidedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCases_AspNetUsers_RequestedById",
                        column: x => x.RequestedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCases_PurchaseInvoices_PurchaseId_InvoiceId",
                        columns: x => new { x.PurchaseId, x.InvoiceId },
                        principalTable: "PurchaseInvoices",
                        principalColumns: new[] { "PurchaseId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PurchaseCases_Purchases_PurchaseId",
                        column: x => x.PurchaseId,
                        principalTable: "Purchases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GatewayAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProviderCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    RequestReference = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    ProviderReference = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    StartedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FundsReceivedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    State = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayAttempts", x => x.Id);
                    table.CheckConstraint("CK_GatewayAttempt_Received", "[State] BETWEEN 1 AND 6 AND ([FundsReceivedUtc] IS NULL OR [FundsReceivedUtc] >= [StartedUtc])");
                    table.ForeignKey(
                        name: "FK_GatewayAttempts_PurchasePayments_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PurchasePayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentRefunds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BeneficiaryWalletId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventKey = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    AmountRial = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentRefunds", x => x.Id);
                    table.CheckConstraint("CK_PaymentRefund_Amount", "[Source] IN (1, 2) AND [AmountRial] > 0");
                    table.ForeignKey(
                        name: "FK_PaymentRefunds_LedgerAccounts_BeneficiaryWalletId",
                        column: x => x.BeneficiaryWalletId,
                        principalTable: "LedgerAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentRefunds_LedgerDocuments_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "LedgerDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentRefunds_PurchasePayments_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PurchasePayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WalletHolds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WalletAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AmountRial = table.Column<long>(type: "bigint", nullable: false),
                    ExpiresUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ResolutionDocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WalletHolds", x => x.Id);
                    table.CheckConstraint("CK_WalletHold_Amount", "[AmountRial] > 0");
                    table.ForeignKey(
                        name: "FK_WalletHolds_LedgerAccounts_WalletAccountId",
                        column: x => x.WalletAccountId,
                        principalTable: "LedgerAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WalletHolds_LedgerDocuments_ResolutionDocumentId",
                        column: x => x.ResolutionDocumentId,
                        principalTable: "LedgerDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WalletHolds_PurchasePayments_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PurchasePayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AspNetRoleClaims_RoleId",
                table: "AspNetRoleClaims",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "RoleNameIndex",
                table: "AspNetRoles",
                column: "NormalizedName",
                unique: true,
                filter: "[NormalizedName] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserClaims_UserId",
                table: "AspNetUserClaims",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserLogins_UserId",
                table: "AspNetUserLogins",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserRoles_RoleId",
                table: "AspNetUserRoles",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "EmailIndex",
                table: "AspNetUsers",
                column: "NormalizedEmail");

            migrationBuilder.CreateIndex(
                name: "UserNameIndex",
                table: "AspNetUsers",
                column: "NormalizedUserName",
                unique: true,
                filter: "[NormalizedUserName] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AuditRecords_ActorId",
                table: "AuditRecords",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditRecords_BranchId_RecordedUtc",
                table: "AuditRecords",
                columns: new[] { "BranchId", "RecordedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditRecords_CorrelationId",
                table: "AuditRecords",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_BookingExtensions_BookingId",
                table: "BookingExtensions",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_BookingExtensions_DecidedById",
                table: "BookingExtensions",
                column: "DecidedById");

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_BranchId_SeatResourceId_StartsUtc_BlocksUntilUtc",
                table: "Bookings",
                columns: new[] { "BranchId", "SeatResourceId", "StartsUtc", "BlocksUntilUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_CustomerId",
                table: "Bookings",
                column: "CustomerId",
                unique: true,
                filter: "[State] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_BookingTransfers_BookingId",
                table: "BookingTransfers",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_BookingTransfers_RecipientId",
                table: "BookingTransfers",
                column: "RecipientId");

            migrationBuilder.CreateIndex(
                name: "IX_BookingTransfers_RequestedById",
                table: "BookingTransfers",
                column: "RequestedById");

            migrationBuilder.CreateIndex(
                name: "IX_BranchClosures_BranchId_SeatResourceId_StartsUtc",
                table: "BranchClosures",
                columns: new[] { "BranchId", "SeatResourceId", "StartsUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Branches_BusinessId",
                table: "Branches",
                column: "BusinessId");

            migrationBuilder.CreateIndex(
                name: "IX_Branches_CityId",
                table: "Branches",
                column: "CityId");

            migrationBuilder.CreateIndex(
                name: "IX_BranchOffers_BranchId_FirstLocalDate_LastLocalDate",
                table: "BranchOffers",
                columns: new[] { "BranchId", "FirstLocalDate", "LastLocalDate" });

            migrationBuilder.CreateIndex(
                name: "IX_BranchOffers_DraftedById",
                table: "BranchOffers",
                column: "DraftedById");

            migrationBuilder.CreateIndex(
                name: "IX_Businesses_OwnerId",
                table: "Businesses",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Businesses_RecruitedById",
                table: "Businesses",
                column: "RecruitedById");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionSchedules_BranchId_EffectiveFromUtc",
                table: "CommissionSchedules",
                columns: new[] { "BranchId", "EffectiveFromUtc" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommissionSchedules_BranchId_Revision",
                table: "CommissionSchedules",
                columns: new[] { "BranchId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommissionTiers_ScheduleId",
                table: "CommissionTiers",
                column: "ScheduleId",
                unique: true,
                filter: "[MaximumRialInclusive] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionTiers_ScheduleId_MinimumRialInclusive",
                table: "CommissionTiers",
                columns: new[] { "ScheduleId", "MinimumRialInclusive" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EntryCredentials_BookingId_Kind",
                table: "EntryCredentials",
                columns: new[] { "BookingId", "Kind" },
                unique: true,
                filter: "[InvalidatedUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FavoriteBranches_BranchId",
                table: "FavoriteBranches",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayAttempts_PaymentId",
                table: "GatewayAttempts",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayAttempts_ProviderCode_ProviderReference",
                table: "GatewayAttempts",
                columns: new[] { "ProviderCode", "ProviderReference" },
                unique: true,
                filter: "[ProviderReference] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayAttempts_ProviderCode_RequestReference",
                table: "GatewayAttempts",
                columns: new[] { "ProviderCode", "RequestReference" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IntegrationRevisions_BranchId",
                table: "IntegrationRevisions",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_IntegrationRevisions_CityId",
                table: "IntegrationRevisions",
                column: "CityId");

            migrationBuilder.CreateIndex(
                name: "IX_IntegrationRevisions_Kind_ProviderKey_EnvironmentName_BranchId_Revision",
                table: "IntegrationRevisions",
                columns: new[] { "Kind", "ProviderKey", "EnvironmentName", "BranchId", "Revision" },
                unique: true,
                filter: "[BranchId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IntegrationRevisions_Kind_ProviderKey_EnvironmentName_CityId_Revision",
                table: "IntegrationRevisions",
                columns: new[] { "Kind", "ProviderKey", "EnvironmentName", "CityId", "Revision" },
                unique: true,
                filter: "[CityId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IntegrationRevisions_Kind_ProviderKey_EnvironmentName_Revision",
                table: "IntegrationRevisions",
                columns: new[] { "Kind", "ProviderKey", "EnvironmentName", "Revision" },
                unique: true,
                filter: "[BranchId] IS NULL AND [CityId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LedgerAccounts_BranchId_Kind",
                table: "LedgerAccounts",
                columns: new[] { "BranchId", "Kind" },
                unique: true,
                filter: "[BranchId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LedgerAccounts_CustomerId_Kind",
                table: "LedgerAccounts",
                columns: new[] { "CustomerId", "Kind" },
                unique: true,
                filter: "[CustomerId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LedgerAccounts_Kind",
                table: "LedgerAccounts",
                column: "Kind",
                unique: true,
                filter: "[CustomerId] IS NULL AND [BranchId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LedgerDocuments_AdjustsDocumentId",
                table: "LedgerDocuments",
                column: "AdjustsDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_LedgerDocuments_EventKey",
                table: "LedgerDocuments",
                column: "EventKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LedgerDocuments_PurchaseId",
                table: "LedgerDocuments",
                column: "PurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_LedgerEntries_AccountId",
                table: "LedgerEntries",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_MenuAddOns_BranchId_ItemId",
                table: "MenuAddOns",
                columns: new[] { "BranchId", "ItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_MenuAddOns_ItemId_Name",
                table: "MenuAddOns",
                columns: new[] { "ItemId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MenuBundleParts_BranchId_BundleItemId",
                table: "MenuBundleParts",
                columns: new[] { "BranchId", "BundleItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_MenuBundleParts_BranchId_VariantId",
                table: "MenuBundleParts",
                columns: new[] { "BranchId", "VariantId" });

            migrationBuilder.CreateIndex(
                name: "IX_MenuCategories_BranchId_Name",
                table: "MenuCategories",
                columns: new[] { "BranchId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MenuItems_BranchId_CategoryId",
                table: "MenuItems",
                columns: new[] { "BranchId", "CategoryId" });

            migrationBuilder.CreateIndex(
                name: "IX_MenuServingWindows_BranchId_ItemId",
                table: "MenuServingWindows",
                columns: new[] { "BranchId", "ItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_MenuServingWindows_ItemId_Weekday_FromLocal",
                table: "MenuServingWindows",
                columns: new[] { "ItemId", "Weekday", "FromLocal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MenuVariantPrices_VariantId",
                table: "MenuVariantPrices",
                column: "VariantId",
                unique: true,
                filter: "[EffectiveUntilUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_MenuVariantPrices_VariantId_EffectiveFromUtc",
                table: "MenuVariantPrices",
                columns: new[] { "VariantId", "EffectiveFromUtc" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MenuVariants_BranchId_ItemId",
                table: "MenuVariants",
                columns: new[] { "BranchId", "ItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_MenuVariants_ItemId_SizeName",
                table: "MenuVariants",
                columns: new[] { "ItemId", "SizeName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OperatingHours_BranchId_Weekday_OpensAt",
                table: "OperatingHours",
                columns: new[] { "BranchId", "Weekday", "OpensAt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxEvents_DispatchedUtc_OccurredUtc",
                table: "OutboxEvents",
                columns: new[] { "DispatchedUtc", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboxEvents_EventKey",
                table: "OutboxEvents",
                column: "EventKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRefunds_BeneficiaryWalletId",
                table: "PaymentRefunds",
                column: "BeneficiaryWalletId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRefunds_DocumentId",
                table: "PaymentRefunds",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRefunds_PaymentId_Source_EventKey",
                table: "PaymentRefunds",
                columns: new[] { "PaymentId", "Source", "EventKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCases_DecidedById",
                table: "PurchaseCases",
                column: "DecidedById");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCases_PurchaseId_InvoiceId",
                table: "PurchaseCases",
                columns: new[] { "PurchaseId", "InvoiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCases_PurchaseId_Kind_State",
                table: "PurchaseCases",
                columns: new[] { "PurchaseId", "Kind", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseCases_RequestedById",
                table: "PurchaseCases",
                column: "RequestedById");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_IssuedById",
                table: "PurchaseInvoices",
                column: "IssuedById");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_PurchaseId",
                table: "PurchaseInvoices",
                column: "PurchaseId",
                unique: true,
                filter: "[FinalizedAtUtc] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_PurchaseId_Revision",
                table: "PurchaseInvoices",
                columns: new[] { "PurchaseId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseLines_MenuVariantId",
                table: "PurchaseLines",
                column: "MenuVariantId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseLines_PurchaseId",
                table: "PurchaseLines",
                column: "PurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchasePayments_PurchaseId",
                table: "PurchasePayments",
                column: "PurchaseId",
                unique: true,
                filter: "[IsOnsiteIncrease] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PurchasePayments_PurchaseId_RequestKey",
                table: "PurchasePayments",
                columns: new[] { "PurchaseId", "RequestKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchasePayments_RequestedById",
                table: "PurchasePayments",
                column: "RequestedById");

            migrationBuilder.CreateIndex(
                name: "IX_Purchases_BookingId",
                table: "Purchases",
                column: "BookingId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Purchases_BranchId_BookingId",
                table: "Purchases",
                columns: new[] { "BranchId", "BookingId" });

            migrationBuilder.CreateIndex(
                name: "IX_Purchases_BranchId_CommissionScheduleId",
                table: "Purchases",
                columns: new[] { "BranchId", "CommissionScheduleId" });

            migrationBuilder.CreateIndex(
                name: "IX_Purchases_BranchId_OfferId",
                table: "Purchases",
                columns: new[] { "BranchId", "OfferId" });

            migrationBuilder.CreateIndex(
                name: "IX_Purchases_PayerId",
                table: "Purchases",
                column: "PayerId");

            migrationBuilder.CreateIndex(
                name: "IX_RolePermissions_PermissionKey",
                table: "RolePermissions",
                column: "PermissionKey");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduledJobs_JobKey",
                table: "ScheduledJobs",
                column: "JobKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduledJobs_State_NextAttemptUtc",
                table: "ScheduledJobs",
                columns: new[] { "State", "NextAttemptUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ScopedRoleAssignments_BranchId",
                table: "ScopedRoleAssignments",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_ScopedRoleAssignments_CityId",
                table: "ScopedRoleAssignments",
                column: "CityId");

            migrationBuilder.CreateIndex(
                name: "IX_ScopedRoleAssignments_RoleId",
                table: "ScopedRoleAssignments",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_ScopedRoleAssignments_UserId_RoleId",
                table: "ScopedRoleAssignments",
                columns: new[] { "UserId", "RoleId" },
                unique: true,
                filter: "[BranchId] IS NULL AND [CityId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ScopedRoleAssignments_UserId_RoleId_BranchId",
                table: "ScopedRoleAssignments",
                columns: new[] { "UserId", "RoleId", "BranchId" },
                unique: true,
                filter: "[BranchId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ScopedRoleAssignments_UserId_RoleId_CityId",
                table: "ScopedRoleAssignments",
                columns: new[] { "UserId", "RoleId", "CityId" },
                unique: true,
                filter: "[CityId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SeatOccupancies_BranchId_SeatResourceId_StartsUtc_EndsUtc",
                table: "SeatOccupancies",
                columns: new[] { "BranchId", "SeatResourceId", "StartsUtc", "EndsUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SeatResources_BranchId_Label",
                table: "SeatResources",
                columns: new[] { "BranchId", "Label" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SettlementRequests_IdempotencyKey",
                table: "SettlementRequests",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SettlementRequests_ObligationDocumentId",
                table: "SettlementRequests",
                column: "ObligationDocumentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SettlementRequests_PurchaseId",
                table: "SettlementRequests",
                column: "PurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_SettlementRequests_State_EligibleUtc",
                table: "SettlementRequests",
                columns: new[] { "State", "EligibleUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SupportTickets_OpenedById_OpenedUtc",
                table: "SupportTickets",
                columns: new[] { "OpenedById", "OpenedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SupportTickets_PurchaseId",
                table: "SupportTickets",
                column: "PurchaseId");

            migrationBuilder.CreateIndex(
                name: "IX_UserNotifications_RecipientId_EventKey_TemplateKey",
                table: "UserNotifications",
                columns: new[] { "RecipientId", "EventKey", "TemplateKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserNotifications_State_DueUtc",
                table: "UserNotifications",
                columns: new[] { "State", "DueUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_VisitRatings_SubmittedById",
                table: "VisitRatings",
                column: "SubmittedById");

            migrationBuilder.CreateIndex(
                name: "IX_VisitRatings_VisitId",
                table: "VisitRatings",
                column: "VisitId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Visits_BookingId",
                table: "Visits",
                column: "BookingId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Visits_BookingId_EntryCredentialId",
                table: "Visits",
                columns: new[] { "BookingId", "EntryCredentialId" });

            migrationBuilder.CreateIndex(
                name: "IX_Visits_EntryCredentialId",
                table: "Visits",
                column: "EntryCredentialId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WalletHolds_PaymentId",
                table: "WalletHolds",
                column: "PaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WalletHolds_ResolutionDocumentId",
                table: "WalletHolds",
                column: "ResolutionDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_WalletHolds_WalletAccountId_ExpiresUtc",
                table: "WalletHolds",
                columns: new[] { "WalletAccountId", "ExpiresUtc" },
                filter: "[ResolutionDocumentId] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AspNetRoleClaims");

            migrationBuilder.DropTable(
                name: "AspNetUserClaims");

            migrationBuilder.DropTable(
                name: "AspNetUserLogins");

            migrationBuilder.DropTable(
                name: "AspNetUserRoles");

            migrationBuilder.DropTable(
                name: "AspNetUserTokens");

            migrationBuilder.DropTable(
                name: "AuditRecords");

            migrationBuilder.DropTable(
                name: "BookingExtensions");

            migrationBuilder.DropTable(
                name: "BookingTransfers");

            migrationBuilder.DropTable(
                name: "BranchClosures");

            migrationBuilder.DropTable(
                name: "BranchVerifications");

            migrationBuilder.DropTable(
                name: "CommissionTiers");

            migrationBuilder.DropTable(
                name: "FavoriteBranches");

            migrationBuilder.DropTable(
                name: "GatewayAttempts");

            migrationBuilder.DropTable(
                name: "InboxReceipts");

            migrationBuilder.DropTable(
                name: "IntegrationRevisions");

            migrationBuilder.DropTable(
                name: "LedgerEntries");

            migrationBuilder.DropTable(
                name: "MenuAddOns");

            migrationBuilder.DropTable(
                name: "MenuBundleParts");

            migrationBuilder.DropTable(
                name: "MenuServingWindows");

            migrationBuilder.DropTable(
                name: "MenuVariantPrices");

            migrationBuilder.DropTable(
                name: "OperatingHours");

            migrationBuilder.DropTable(
                name: "OutboxEvents");

            migrationBuilder.DropTable(
                name: "PaymentRefunds");

            migrationBuilder.DropTable(
                name: "PurchaseCases");

            migrationBuilder.DropTable(
                name: "PurchaseLines");

            migrationBuilder.DropTable(
                name: "RolePermissions");

            migrationBuilder.DropTable(
                name: "ScheduledJobs");

            migrationBuilder.DropTable(
                name: "ScopedRoleAssignments");

            migrationBuilder.DropTable(
                name: "SeatOccupancies");

            migrationBuilder.DropTable(
                name: "SettlementRequests");

            migrationBuilder.DropTable(
                name: "SupportTickets");

            migrationBuilder.DropTable(
                name: "UserNotifications");

            migrationBuilder.DropTable(
                name: "VisitRatings");

            migrationBuilder.DropTable(
                name: "WalletHolds");

            migrationBuilder.DropTable(
                name: "PurchaseInvoices");

            migrationBuilder.DropTable(
                name: "MenuVariants");

            migrationBuilder.DropTable(
                name: "Permissions");

            migrationBuilder.DropTable(
                name: "AspNetRoles");

            migrationBuilder.DropTable(
                name: "Visits");

            migrationBuilder.DropTable(
                name: "LedgerAccounts");

            migrationBuilder.DropTable(
                name: "LedgerDocuments");

            migrationBuilder.DropTable(
                name: "PurchasePayments");

            migrationBuilder.DropTable(
                name: "MenuItems");

            migrationBuilder.DropTable(
                name: "EntryCredentials");

            migrationBuilder.DropTable(
                name: "Purchases");

            migrationBuilder.DropTable(
                name: "MenuCategories");

            migrationBuilder.DropTable(
                name: "Bookings");

            migrationBuilder.DropTable(
                name: "BranchOffers");

            migrationBuilder.DropTable(
                name: "CommissionSchedules");

            migrationBuilder.DropTable(
                name: "SeatResources");

            migrationBuilder.DropTable(
                name: "Branches");

            migrationBuilder.DropTable(
                name: "Businesses");

            migrationBuilder.DropTable(
                name: "Cities");

            migrationBuilder.DropTable(
                name: "AspNetUsers");
        }
    }
}
