using Kafe2.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Kafe2.Infrastructure.Persistence;

public sealed class Kafe2DbContextFactory : IDesignTimeDbContextFactory<Kafe2DbContext>
{
    public Kafe2DbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("KAFE2_SQLSERVER_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "برای migration، متغیر محیطی KAFE2_SQLSERVER_CONNECTION را در shell خود تنظیم کنید؛ مقدار آن را در مخزن ننویسید.");
        }

        var options = new DbContextOptionsBuilder<Kafe2DbContext>()
            .UseSqlServer(connectionString)
            .Options;

        return new Kafe2DbContext(options);
    }
}
