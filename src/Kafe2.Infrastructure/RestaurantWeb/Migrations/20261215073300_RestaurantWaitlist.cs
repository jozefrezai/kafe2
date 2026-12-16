using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261215073300_RestaurantWaitlist")]
public sealed class RestaurantWaitlist : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.Sql("""
            CREATE TABLE v3.RestaurantWaitEntries(
                Id uniqueidentifier NOT NULL,
                BranchId uniqueidentifier NOT NULL,
                CustomerId uniqueidentifier NOT NULL,
                RequestKey uniqueidentifier NOT NULL,
                PartySize smallint NOT NULL,
                RegisteredUtc datetimeoffset NOT NULL,
                Priority bigint IDENTITY(1,1) NOT NULL,
                WindowStartUtc datetimeoffset NOT NULL,
                WindowEndUtc datetimeoffset NOT NULL,
                State tinyint NOT NULL,
                IsOpen bit NOT NULL,
                ClosedUtc datetimeoffset NULL,
                RowVersion rowversion NOT NULL,
                CONSTRAINT PK_V3_RestaurantWaitEntries PRIMARY KEY(Id),
                CONSTRAINT UQ_V3_WaitEntries_Branch UNIQUE(BranchId,Id),
                CONSTRAINT UQ_V3_WaitEntries_Request UNIQUE(BranchId,CustomerId,RequestKey),
                CONSTRAINT FK_V3_WaitEntries_Branch FOREIGN KEY(BranchId) REFERENCES dbo.Branches(Id),
                CONSTRAINT FK_V3_WaitEntries_Customer FOREIGN KEY(CustomerId) REFERENCES dbo.AspNetUsers(Id),
                CONSTRAINT CK_V3_WaitEntries_Window CHECK(PartySize BETWEEN 1 AND 100 AND RegisteredUtc<=WindowStartUtc
                    AND WindowStartUtc<WindowEndUtc AND DATEPART(TZOFFSET,WindowStartUtc)=0 AND DATEPART(TZOFFSET,WindowEndUtc)=0
                    AND DATEPART(TZOFFSET,RegisteredUtc)=0),
                CONSTRAINT CK_V3_WaitEntries_States CHECK(
                    (IsOpen=1 AND State IN(1,2) AND ClosedUtc IS NULL) OR
                    (IsOpen=0 AND State IN(3,4,5) AND ClosedUtc IS NOT NULL AND ClosedUtc>=RegisteredUtc AND DATEPART(TZOFFSET,ClosedUtc)=0))
            );
            CREATE UNIQUE INDEX UX_V3_WaitEntries_OneOpenCustomer ON v3.RestaurantWaitEntries(BranchId,CustomerId) WHERE IsOpen=1;
            CREATE INDEX IX_V3_WaitEntries_Ready ON v3.RestaurantWaitEntries(BranchId,State,RegisteredUtc,Priority)
                INCLUDE(WindowStartUtc,WindowEndUtc,PartySize);
            CREATE TABLE v3.RestaurantWaitInvitations(
                Id uniqueidentifier NOT NULL,
                BranchId uniqueidentifier NOT NULL,
                WaitEntryId uniqueidentifier NOT NULL,
                SeatId uniqueidentifier NOT NULL,
                SourceHoldBookingId uniqueidentifier NOT NULL,
                OfferedUtc datetimeoffset NOT NULL,
                ExpiresUtc datetimeoffset NOT NULL,
                State tinyint NOT NULL,
                IsActive bit NOT NULL,
                ClosedUtc datetimeoffset NULL,
                FinalBookingId uniqueidentifier NULL,
                RowVersion rowversion NOT NULL,
                CONSTRAINT PK_V3_WaitInvitations PRIMARY KEY(Id),
                CONSTRAINT UQ_V3_WaitInvitations_Hold UNIQUE(SourceHoldBookingId),
                CONSTRAINT FK_V3_WaitInvitations_Entry FOREIGN KEY(BranchId,WaitEntryId) REFERENCES v3.RestaurantWaitEntries(BranchId,Id),
                CONSTRAINT FK_V3_WaitInvitations_Seat FOREIGN KEY(BranchId,SeatId) REFERENCES dbo.SeatResources(BranchId,Id),
                CONSTRAINT FK_V3_WaitInvitations_Hold FOREIGN KEY(BranchId,SourceHoldBookingId) REFERENCES dbo.Bookings(BranchId,Id),
                CONSTRAINT FK_V3_WaitInvitations_Final FOREIGN KEY(BranchId,FinalBookingId) REFERENCES dbo.Bookings(BranchId,Id),
                CONSTRAINT CK_V3_WaitInvitations_Time CHECK(OfferedUtc<ExpiresUtc AND DATEPART(TZOFFSET,OfferedUtc)=0
                    AND DATEPART(TZOFFSET,ExpiresUtc)=0),
                CONSTRAINT CK_V3_WaitInvitations_States CHECK(
                    (State=1 AND IsActive=1 AND ClosedUtc IS NULL AND FinalBookingId IS NULL) OR
                    (State=2 AND IsActive=0 AND ClosedUtc IS NOT NULL AND ClosedUtc>=OfferedUtc AND ClosedUtc<ExpiresUtc AND FinalBookingId=SourceHoldBookingId) OR
                    (State IN(3,4,5) AND IsActive=0 AND ClosedUtc IS NOT NULL AND ClosedUtc>=OfferedUtc AND FinalBookingId IS NULL)),
                CONSTRAINT CK_V3_WaitInvitations_FinalPresent CHECK(State<>2 OR FinalBookingId IS NOT NULL),
                CONSTRAINT CK_V3_WaitInvitations_ClosedUtc CHECK(ClosedUtc IS NULL OR DATEPART(TZOFFSET,ClosedUtc)=0)
            );
            CREATE UNIQUE INDEX UX_V3_WaitInvitations_ActiveSeat ON v3.RestaurantWaitInvitations(SeatId) WHERE IsActive=1;
            CREATE UNIQUE INDEX UX_V3_WaitInvitations_ActiveEntry ON v3.RestaurantWaitInvitations(WaitEntryId) WHERE IsActive=1;
            CREATE INDEX IX_V3_WaitInvitations_Due ON v3.RestaurantWaitInvitations(ExpiresUtc,Id) WHERE IsActive=1;
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_WaitEntries_OnlyRestaurant ON v3.RestaurantWaitEntries AFTER INSERT,UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.Branches b ON b.Id=i.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type<>2)
                    THROW 51283, 'Waitlist is only available to restaurant branches.', 1;
            END
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_WaitInvitations_MatchCoreHold ON v3.RestaurantWaitInvitations AFTER INSERT,UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(
                    SELECT 1 FROM inserted i
                    JOIN v3.RestaurantWaitEntries e ON e.Id=i.WaitEntryId AND e.BranchId=i.BranchId
                    JOIN dbo.Bookings b ON b.Id=i.SourceHoldBookingId AND b.BranchId=i.BranchId
                    WHERE (i.IsActive=1 OR i.State=2)
                      AND (b.SeatResourceId<>i.SeatId OR b.CustomerId<>e.CustomerId OR b.PartySize<>e.PartySize
                       OR b.StartsUtc<e.WindowStartUtc OR b.StartsUtc>=e.WindowEndUtc OR i.OfferedUtc<e.RegisteredUtc
                       OR (i.IsActive=1 AND (e.IsOpen<>1 OR b.State<>1 OR b.HoldExpiresUtc IS NULL OR i.ExpiresUtc>b.HoldExpiresUtc))
                       OR (i.State=2 AND b.State<>2)))
                    THROW 51284, 'Invitation must reference the matching V1 hold; acceptance must link the same confirmed V1 booking.', 1;
            END
            """);
    }

    protected override void Down(MigrationBuilder m) => m.Sql("""
        DROP TABLE v3.RestaurantWaitInvitations;
        DROP TABLE v3.RestaurantWaitEntries;
        """);
}
