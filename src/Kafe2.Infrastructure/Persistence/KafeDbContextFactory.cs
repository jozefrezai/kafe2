using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Kafe2.Infrastructure.Persistence;

public sealed class KafeDbContextFactory : IDesignTimeDbContextFactory<KafeDbContext>
{
    // A local SQL Server connection is never opened when generating a migration or script.
    // Commands that apply migrations require a deliberately supplied local test target.
    public KafeDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("KAFE2_DESIGN_SQL");
        return new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer(string.IsNullOrWhiteSpace(connection)
                ? "Server=.;Database=Kafe2_Test;Integrated Security=true;Connect Timeout=3"
                : connection)
            .Options);
    }
}
