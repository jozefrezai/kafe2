using System.Text;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class SupportProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var target=Open();
        await using var v1=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        var customer=new KafeUser {Id=Guid.NewGuid()};var outsider=new KafeUser {Id=Guid.NewGuid()};var manager=new KafeUser {Id=Guid.NewGuid()};
        var role=new IdentityRole<Guid> {Id=Guid.NewGuid()};
        if(!await v1.Set<Permission>().AnyAsync(x=>x.Key=="Support.Reply"))v1.Add(new Permission {Key="Support.Reply"});
        v1.AddRange(customer,outsider,manager,role,new RolePermission {RoleId=role.Id,PermissionKey="Support.Reply"},
            new ScopedRoleAssignment {Id=Guid.NewGuid(),RoleId=role.Id,UserId=manager.Id});
        await v1.SaveChangesAsync();
        var provider=new EphemeralDataProtectionProvider();
        var clock=TimeProvider.System;
        var enabled=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.SupportChat);
        await using(var b=Open())
            Equal(SyntheticSupportOutcome.Disabled,(await new SyntheticSupportWriter(b,provider,clock).OpenAsync(customer.Id,"Synthetic inquiry")).Outcome);
        enabled.Enabled=true;enabled.Revision++;enabled.ChangedUtc=clock.GetUtcNow();enabled.ChangedByUserId=manager.Id;
        await target.SaveChangesAsync();

        Guid thread;
        await using(var starter=Open())
        {
            var result=await new SyntheticSupportWriter(starter,provider,clock).OpenAsync(customer.Id,"Synthetic inquiry");
            Equal(SyntheticSupportOutcome.Created,result.Outcome);
            thread=result.Id!.Value;
        }
        const string body="Synthetic private support message.";
        await using(var notVetted=Open())
            Equal(SyntheticSupportOutcome.Invalid,(await new SyntheticSupportWriter(notVetted,provider,clock).AppendAsync(customer.Id,thread,body,
                new VettedSupportAttachment(Guid.NewGuid(),"image/png",1250,false))).Outcome);
        await using(var alien=Open())
            Equal(SyntheticSupportOutcome.Forbidden,(await new SyntheticSupportWriter(alien,provider,clock).ReadAsync(outsider.Id,thread)).Outcome);
        Guid message;
        await using(var append=Open())
        {
            var result=await new SyntheticSupportWriter(append,provider,clock).AppendAsync(customer.Id,thread,body,
                new VettedSupportAttachment(Guid.NewGuid(),"image/png",1250,true));
            Equal(SyntheticSupportOutcome.Recorded,result.Outcome);
            message=result.Id!.Value;
        }
        var opaque=(await target.Set<GrowthSupportMessage>().AsNoTracking().SingleAsync(x=>x.Id==message)).ProtectedBody;
        if(Encoding.UTF8.GetString(opaque).Contains(body,StringComparison.Ordinal))throw new InvalidOperationException("Plaintext payload stored");
        await using(var read=Open())
        {
            var result=await new SyntheticSupportWriter(read,provider,clock).ReadAsync(manager.Id,thread);
            Equal(SyntheticSupportOutcome.Found,result.Outcome);
            Equal(body,result.Messages!.Single().Text);
            Equal(1,result.Messages!.Single().AttachmentCount);
        }
        await using(var close=Open())
            Equal(SyntheticSupportOutcome.Closed,(await new SyntheticSupportWriter(close,provider,clock).CloseAsync(manager.Id,thread)).Outcome);
        await using(var otherRating=Open())
            Equal(SyntheticSupportOutcome.Forbidden,(await new SyntheticSupportWriter(otherRating,provider,clock).RateAsync(outsider.Id,thread,4)).Outcome);
        await using(var customerRating=Open())
            Equal(SyntheticSupportOutcome.Recorded,(await new SyntheticSupportWriter(customerRating,provider,clock).RateAsync(customer.Id,thread,5)).Outcome);
        await using(var replay=Open())
            Equal(SyntheticSupportOutcome.Replayed,(await new SyntheticSupportWriter(replay,provider,clock).RateAsync(customer.Id,thread,5)).Outcome);
        enabled.Enabled=false;enabled.Revision++;enabled.ChangedUtc=clock.GetUtcNow();await target.SaveChangesAsync();
        Console.WriteLine("PASS: encrypted chat remained private; unvetted attachment rejected, permitted staff read, owner-only rating and replay verified.");
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

