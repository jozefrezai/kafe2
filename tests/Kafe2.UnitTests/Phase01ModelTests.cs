using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class Phase01ModelTests
{
    [Theory]
    [InlineData(ReviewState.Accepted, ReviewState.Accepted, ReviewState.Accepted, true)]
    [InlineData(ReviewState.Pending, ReviewState.Accepted, ReviewState.Accepted, false)]
    [InlineData(ReviewState.Accepted, ReviewState.Pending, ReviewState.Accepted, false)]
    [InlineData(ReviewState.Accepted, ReviewState.Accepted, ReviewState.Pending, false)]
    public void PublicationRequiresAllIndependentApprovals(
        ReviewState business, ReviewState owner, ReviewState map, bool expected) =>
        Assert.Equal(expected, new Branch { BusinessReview = business, OwnerAcceptance = owner, MapReview = map }.IsPublished);

    [Fact]
    public void SqlServerSchemaContainsCapacityAndActiveHoldGuards()
    {
        var options = new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer("Server=localhost;Database=Kafe2_SchemaOnly;Integrated Security=true")
            .Options;
        using var db = new KafeDbContext(options);
        var sql = db.Database.GenerateCreateScript(); // SQL generation only; does not open a connection.
        Assert.Contains("CK_SeatResource_Capacity", sql);
        Assert.Contains("CK_Booking_Window", sql);
        Assert.Contains("WHERE [State] = 1", sql);
        Assert.Contains("FOREIGN KEY ([BranchId], [SeatResourceId]) REFERENCES [SeatResources] ([BranchId], [Id])", sql);
        Assert.Contains("rowversion", sql, StringComparison.OrdinalIgnoreCase);
    }
}
