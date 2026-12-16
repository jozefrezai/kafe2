using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261215095000_RestaurantQuietSlotEvidence")]
public sealed class RestaurantQuietSlotEvidence : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE v3.RestaurantQuietSlotObservations(
          BranchId uniqueidentifier NOT NULL REFERENCES dbo.Branches(Id),
          LocalDate date NOT NULL, LocalStart time(0) NOT NULL, IsHoliday bit NOT NULL,
          AvailableSeatMinutes int NOT NULL,OccupiedSeatMinutes int NOT NULL,SearchRequests int NOT NULL,
          NetSalesRial bigint NOT NULL,PriorOfferOrders int NULL,Weather int NULL,
          CONSTRAINT PK_V3_QuietObservation PRIMARY KEY(BranchId,LocalDate,LocalStart),
          CONSTRAINT CK_V3_QuietObservation_Bounds CHECK(AvailableSeatMinutes>0 AND OccupiedSeatMinutes BETWEEN 0 AND AvailableSeatMinutes
            AND SearchRequests>=0 AND NetSalesRial>=0 AND (PriorOfferOrders IS NULL OR PriorOfferOrders>=0)
            AND (Weather IS NULL OR Weather BETWEEN 1 AND 3))
        );
        CREATE TABLE v3.RestaurantQuietDraftLinks(
          BranchId uniqueidentifier NOT NULL REFERENCES dbo.Branches(Id),
          RequestId uniqueidentifier NOT NULL,ActorId uniqueidentifier NOT NULL REFERENCES dbo.AspNetUsers(Id),
          OfferId uniqueidentifier NOT NULL REFERENCES dbo.BranchOffers(Id),
          LocalDate date NOT NULL,LocalStart time(0) NOT NULL,LocalEnd time(0) NOT NULL,
          BasisPoints int NOT NULL,Quota int NOT NULL,SampleCount int NOT NULL,
          CreatedUtc datetimeoffset NOT NULL,
          CONSTRAINT PK_V3_QuietDraftLinks PRIMARY KEY(BranchId,RequestId),
          CONSTRAINT UQ_V3_QuietDraftOffer UNIQUE(OfferId),
          CONSTRAINT CK_V3_QuietDraftProof CHECK(SampleCount>=4 AND LocalStart<LocalEnd
             AND BasisPoints BETWEEN 1 AND 9999 AND Quota>0 AND DATEPART(TZOFFSET,CreatedUtc)=0)
        );
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        DROP TABLE v3.RestaurantQuietDraftLinks;
        DROP TABLE v3.RestaurantQuietSlotObservations;
        """);
}
