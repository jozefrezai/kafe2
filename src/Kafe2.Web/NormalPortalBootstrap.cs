using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

internal static class NormalPortalBootstrap
{
    // This connection is only for the normal portals and invitations.
    // Never inherit preview settings, the legacy Identity data store or an OTP sender.
    internal static bool Register(WebApplicationBuilder builder,string? verifiedStageConnection=null,IsolatedStageDataProtection? stageDataProtection=null)
    {
        if (!string.Equals(builder.Configuration["NormalPortal:Enabled"], "true", StringComparison.OrdinalIgnoreCase))
            return false;
        if((verifiedStageConnection is null)!=(stageDataProtection is null))return false;
        var connection = verifiedStageConnection ?? builder.Configuration.GetConnectionString("NormalPortal");
        if (string.IsNullOrWhiteSpace(connection)) return false;

        SqlConnectionStringBuilder sql;
        try { sql = new SqlConnectionStringBuilder(connection); }
        catch (ArgumentException) { return false; }
        if (string.IsNullOrWhiteSpace(sql.DataSource) || string.IsNullOrWhiteSpace(sql.InitialCatalog) ||
            sql.AttachDBFilename.Length != 0 || sql.TrustServerCertificate || sql.PersistSecurityInfo ||
            sql.Encrypt == SqlConnectionEncryptOption.Optional)
            return false;

        builder.Services.AddDbContext<KafeDbContext>(options => options.UseSqlServer(sql.ConnectionString));
        if(stageDataProtection is null)builder.Services.AddDataProtection();
        else builder.Services.AddSingleton<IDataProtectionProvider>(stageDataProtection.Provider);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<IPasswordHasher<KafeUser>, PasswordHasher<KafeUser>>();
        builder.Services.AddScoped<OrganizationSessions>();
        // Configuration alone cannot opt into SMS. No live transport is registered.
        builder.Services.AddSingleton(new CustomerSettings(builder.Configuration.GetSection("NormalPortal:Customer")));
        return true;
    }

    private sealed record CustomerSettings(IConfiguration Section);

    internal static void RegisterOfflineCustomer(IServiceCollection services, OfflineSmsHandler handler)
    {
        var registration = services.LastOrDefault(s => s.ServiceType == typeof(CustomerSettings));
        if (registration?.ImplementationInstance is not CustomerSettings settings) return;
        var config = settings.Section;
        if (!string.Equals(config["Enabled"], "true", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(config["Sms:Enabled"], "true", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(config["Sms:Provider"], "Kavenegar", StringComparison.OrdinalIgnoreCase) ||
            services.Any(s => s.ServiceType == typeof(ICustomerCodeSender))) return;

        var apiKey = config["Sms:ApiKey"];
        var template = config["Sms:Template"];
        if (!KavenegarCodeSender.IsValidConfiguration(apiKey, template) ||
            !string.Equals(apiKey, handler.SyntheticApiKey, StringComparison.Ordinal)) return;
        var proof = ReadKey(config["OtpProofKeyBase64"]);
        var identity = ReadKey(config["IdentityKeyBase64"]);
        if (proof is null || identity is null || proof.AsSpan().SequenceEqual(identity)) return;

        services.AddKeyedSingleton<HttpClient>(typeof(OfflineSmsHandler), (_, _) => new HttpClient(handler, false));
        services.AddSingleton<ICustomerCodeSender>(p => new KavenegarCodeSender(
            p.GetRequiredKeyedService<HttpClient>(typeof(OfflineSmsHandler)), apiKey, template, enabled: true));
        services.AddScoped(p => new CustomerOtpCodes(p.GetRequiredService<KafeDbContext>(),
            p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ICustomerCodeSender>(), proof));
        services.AddScoped(p => new CustomerSessions(p.GetRequiredService<KafeDbContext>(),
            p.GetRequiredService<TimeProvider>(), p.GetRequiredService<CustomerOtpCodes>(), identity));
    }

    // Distinct terminal-only candidate. No call in Program, no live configuration switch.
    internal static void RegisterOfflineCustomer(IServiceCollection services, FreeSmsOfflineHandler handler)
    {
        var registration = services.LastOrDefault(s => s.ServiceType == typeof(CustomerSettings));
        if (registration?.ImplementationInstance is not CustomerSettings settings) return;
        var config = settings.Section;
        if (!string.Equals(config["Enabled"], "true", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(config["Sms:Enabled"], "true", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(config["Sms:Provider"], "FreeSms", StringComparison.OrdinalIgnoreCase) ||
            services.Any(s => s.ServiceType == typeof(ICustomerCodeSender))) return;

        var apiKey = config["Sms:ApiKey"];
        var pattern = config["Sms:Pattern"];
        var variable = config["Sms:CodeVariable"];
        if (!FreeSmsCodeSender.IsValidConfiguration(apiKey, pattern, variable) ||
            !string.Equals(apiKey, handler.SyntheticApiKey, StringComparison.Ordinal)) return;
        var proof = ReadKey(config["OtpProofKeyBase64"]);
        var identity = ReadKey(config["IdentityKeyBase64"]);
        if (proof is null || identity is null || proof.AsSpan().SequenceEqual(identity)) return;

        services.AddSingleton<ICustomerCodeSender>(_ => new FreeSmsCodeSender(handler, apiKey, pattern, variable, enabled: true));
        services.AddScoped(p => new CustomerOtpCodes(p.GetRequiredService<KafeDbContext>(),
            p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ICustomerCodeSender>(), proof));
        services.AddScoped(p => new CustomerSessions(p.GetRequiredService<KafeDbContext>(),
            p.GetRequiredService<TimeProvider>(), p.GetRequiredService<CustomerOtpCodes>(), identity));
    }

    private static byte[]? ReadKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            var key = Convert.FromBase64String(value);
            return key.Length >= 32 ? key : null;
        }
        catch (FormatException) { return null; }
    }
}

// The only implementation is a terminal in-memory handler in the isolated test host.
// No registered instance in the application, no live fallback or configuration switch.
public abstract class OfflineSmsHandler : HttpMessageHandler
{
    public abstract string SyntheticApiKey { get; }
    public void Register(IServiceCollection services) => NormalPortalBootstrap.RegisterOfflineCustomer(services, this);
}

// The normal app has no instance of this terminal-only sink. Register is for an isolated
// test host, not configuration-driven activation of any SMS provider or customer route.
public abstract class FreeSmsOfflineHandler : FreeSmsOfflineTransport
{
    public void Register(IServiceCollection services) => NormalPortalBootstrap.RegisterOfflineCustomer(services, this);
}
