using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kafe2.Infrastructure.RestaurantWeb.Migrations;

[DbContext(typeof(KafeRestaurantWebDbContext))]
[Migration("20261215073000_RestaurantHallLayout")]
public sealed class RestaurantHallLayout : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.EnsureSchema("v3");
        m.Sql("""
            CREATE TABLE v3.RestaurantHalls(
                Id uniqueidentifier NOT NULL,
                BranchId uniqueidentifier NOT NULL,
                Name nvarchar(120) NOT NULL,
                CONSTRAINT PK_V3_RestaurantHalls PRIMARY KEY(Id),
                CONSTRAINT UQ_V3_RestaurantHalls_Branch UNIQUE(BranchId,Id),
                CONSTRAINT UQ_V3_RestaurantHalls_Name UNIQUE(BranchId,Name),
                CONSTRAINT FK_V3_RestaurantHalls_Branch FOREIGN KEY(BranchId) REFERENCES dbo.Branches(Id),
                CONSTRAINT CK_V3_RestaurantHalls_Name CHECK(LEN(TRIM(Name))>0)
            );
            CREATE TABLE v3.RestaurantFloors(
                Id uniqueidentifier NOT NULL,
                HallId uniqueidentifier NOT NULL,
                LevelNumber smallint NOT NULL,
                Name nvarchar(120) NOT NULL,
                CONSTRAINT PK_V3_RestaurantFloors PRIMARY KEY(Id),
                CONSTRAINT UQ_V3_RestaurantFloors_Hall UNIQUE(HallId,Id),
                CONSTRAINT UQ_V3_RestaurantFloors_Level UNIQUE(HallId,LevelNumber),
                CONSTRAINT FK_V3_RestaurantFloors_Hall FOREIGN KEY(HallId) REFERENCES v3.RestaurantHalls(Id),
                CONSTRAINT CK_V3_RestaurantFloors_Name CHECK(LEN(TRIM(Name))>0)
            );
            CREATE TABLE v3.RestaurantPlanVersions(
                Id uniqueidentifier NOT NULL,
                BranchId uniqueidentifier NOT NULL,
                HallId uniqueidentifier NOT NULL,
                Revision int NOT NULL,
                State tinyint NOT NULL,
                CreatedUtc datetimeoffset NOT NULL,
                PublishedUtc datetimeoffset NULL,
                ReplacesVersionId uniqueidentifier NULL,
                RowVersion rowversion NOT NULL,
                CONSTRAINT PK_V3_RestaurantPlanVersions PRIMARY KEY(Id),
                CONSTRAINT UQ_V3_RestaurantPlanVersions_Hall UNIQUE(HallId,Id),
                CONSTRAINT UQ_V3_RestaurantPlanVersions_Scope UNIQUE(BranchId,HallId,Id),
                CONSTRAINT UQ_V3_RestaurantPlanVersions_Revision UNIQUE(HallId,Revision),
                CONSTRAINT FK_V3_RestaurantPlanVersions_Hall FOREIGN KEY(BranchId,HallId) REFERENCES v3.RestaurantHalls(BranchId,Id),
                CONSTRAINT FK_V3_RestaurantPlanVersions_Revision FOREIGN KEY(HallId,ReplacesVersionId) REFERENCES v3.RestaurantPlanVersions(HallId,Id),
                CONSTRAINT CK_V3_RestaurantPlanVersions_State CHECK(Revision>0 AND State IN(1,2,3) AND
                    ((State=1 AND PublishedUtc IS NULL) OR (State IN(2,3) AND PublishedUtc IS NOT NULL AND PublishedUtc>=CreatedUtc))
                    AND (ReplacesVersionId IS NULL OR ReplacesVersionId<>Id))
            );
            CREATE UNIQUE INDEX UX_V3_RestaurantPlanVersions_Live ON v3.RestaurantPlanVersions(HallId) WHERE State=2;
            CREATE TABLE v3.RestaurantPlanFloors(
                BranchId uniqueidentifier NOT NULL,
                HallId uniqueidentifier NOT NULL,
                PlanVersionId uniqueidentifier NOT NULL,
                FloorId uniqueidentifier NOT NULL,
                WidthMm int NOT NULL,
                HeightMm int NOT NULL,
                CONSTRAINT PK_V3_RestaurantPlanFloors PRIMARY KEY(PlanVersionId,FloorId),
                CONSTRAINT UQ_V3_RestaurantPlanFloors_Scope UNIQUE(BranchId,PlanVersionId,FloorId),
                CONSTRAINT FK_V3_RestaurantPlanFloors_Version FOREIGN KEY(BranchId,HallId,PlanVersionId) REFERENCES v3.RestaurantPlanVersions(BranchId,HallId,Id),
                CONSTRAINT FK_V3_RestaurantPlanFloors_Floor FOREIGN KEY(HallId,FloorId) REFERENCES v3.RestaurantFloors(HallId,Id),
                CONSTRAINT CK_V3_RestaurantPlanFloors_Dimensions CHECK(WidthMm BETWEEN 500 AND 1000000 AND HeightMm BETWEEN 500 AND 1000000)
            );
            CREATE TABLE v3.RestaurantSeatPlacements(
                BranchId uniqueidentifier NOT NULL,
                PlanVersionId uniqueidentifier NOT NULL,
                FloorId uniqueidentifier NOT NULL,
                SeatId uniqueidentifier NOT NULL,
                Xmm int NOT NULL,
                Ymm int NOT NULL,
                RotationDegrees smallint NOT NULL,
                CONSTRAINT PK_V3_RestaurantSeatPlacements PRIMARY KEY(PlanVersionId,SeatId),
                CONSTRAINT FK_V3_RestaurantSeatPlacements_Floor FOREIGN KEY(BranchId,PlanVersionId,FloorId) REFERENCES v3.RestaurantPlanFloors(BranchId,PlanVersionId,FloorId),
                CONSTRAINT FK_V3_RestaurantSeatPlacements_Seat FOREIGN KEY(BranchId,SeatId) REFERENCES dbo.SeatResources(BranchId,Id),
                CONSTRAINT CK_V3_RestaurantSeatPlacements_Geometry CHECK(Xmm>=0 AND Ymm>=0 AND RotationDegrees BETWEEN 0 AND 359)
            );
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_RestaurantHalls_OnlyRestaurant ON v3.RestaurantHalls AFTER INSERT,UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.Branches b ON b.Id=i.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE z.Type<>2)
                    THROW 51280, 'Restaurant layout is only available to restaurant branches.', 1;
            END
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_RestaurantSeatPlacements_Bounds ON v3.RestaurantSeatPlacements AFTER INSERT,UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM inserted i JOIN v3.RestaurantPlanFloors f ON f.BranchId=i.BranchId AND f.PlanVersionId=i.PlanVersionId AND f.FloorId=i.FloorId
                          WHERE i.Xmm>=f.WidthMm OR i.Ymm>=f.HeightMm)
                    THROW 51281, 'Seat coordinates must fit inside the versioned floor.', 1;
            END
            """);
        m.Sql("""
            CREATE TRIGGER v3.TR_RestaurantPlanFloors_Bounds ON v3.RestaurantPlanFloors AFTER UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM inserted i JOIN v3.RestaurantSeatPlacements p ON p.BranchId=i.BranchId AND p.PlanVersionId=i.PlanVersionId AND p.FloorId=i.FloorId
                          WHERE p.Xmm>=i.WidthMm OR p.Ymm>=i.HeightMm)
                    THROW 51282, 'Floor outline cannot cut off an existing seat.', 1;
            END
            """);
    }
    protected override void Down(MigrationBuilder m) => m.Sql("""
        DROP TABLE v3.RestaurantSeatPlacements;
        DROP TABLE v3.RestaurantPlanFloors;
        DROP TABLE v3.RestaurantPlanVersions;
        DROP TABLE v3.RestaurantFloors;
        DROP TABLE v3.RestaurantHalls;
        """);
}
