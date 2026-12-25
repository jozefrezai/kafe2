using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

namespace Kafe2.Web;

// Deliberate release gate, not a configurable production shortcut.
// Change only after exact-SHA disposable SQL + normal HTTP/role acceptance;
// the current draft must continue to fail closed without sending SMS or
// enabling marketer write routes.
internal static class PendingOwnerOnboardingGate
{
    private static bool Accepted => false;
    internal static bool IsEnabled(IServiceProviderIsService services) => Accepted &&
        services.IsService(typeof(KafeDbContext)) && services.IsService(typeof(OrganizationSessions)) &&
        services.IsService(typeof(CustomerOtpCodes)) && services.IsService(typeof(IDataProtectionProvider)) &&
        services.IsService(typeof(IPasswordHasher<KafeUser>));
}
