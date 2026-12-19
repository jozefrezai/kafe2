using Kafe2.Infrastructure.Identity;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kafe2.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddKafe2Infrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Kafe2")
            ?? configuration["KAFE2_SQLSERVER_CONNECTION"];

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "اتصال SQL Server تنظیم نشده است. مقدار ConnectionStrings:Kafe2 یا KAFE2_SQLSERVER_CONNECTION را تنظیم کنید.");
        }

        services.AddDbContext<Kafe2DbContext>(options => options.UseSqlServer(connectionString));
        services.AddIdentity<ApplicationUser, ApplicationRole>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireNonAlphanumeric = true;
            })
            .AddEntityFrameworkStores<Kafe2DbContext>()
            .AddDefaultTokenProviders();

        services.AddScoped<DevelopmentDataSeeder>();
        return services;
    }
}
