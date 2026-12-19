using System.Security.Cryptography;
using Kafe2.Application.Fulfillment;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web.Api;

internal static class Phase10WebAcceptance
{
    internal static void Register(IServiceCollection services,string connection)
    {
        var clock=TimeProvider.System;
        var protection=new EphemeralDataProtectionProvider();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IDataProtectionProvider>(protection);
        services.AddDbContext<KafeRestaurantWebDbContext>(o=>o.UseSqlServer(connection));
        services.AddScoped<OrganizationSessions>(p=>new(p.GetRequiredService<KafeDbContext>(),clock,protection,new PasswordHasher<KafeUser>()));
        services.AddSingleton(new VisitCredentialHasher(RandomNumberGenerator.GetBytes(32)));
        services.AddSingleton(new PreviewVisitCodeDeriver(RandomNumberGenerator.GetBytes(32)));
        services.AddSingleton<RestaurantPrivateV1.PreviewTransferKey>();
        services.AddScoped<WebLocationConsentWriter>(p=>new(p.GetRequiredService<KafeRestaurantWebDbContext>(),clock,2));
        services.AddScoped<RestaurantWaitInvitationInbox>(p=>new(p.GetRequiredService<KafeRestaurantWebDbContext>(),clock));
        services.AddScoped<RestaurantWaitInvitationCheckout>(p=>new(p.GetRequiredService<KafeDbContext>(),clock));
    }
}
