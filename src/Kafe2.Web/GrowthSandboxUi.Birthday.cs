using System.Data;
using System.Security.Cryptography;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record BirthdayInput(string Action,int? Month,int? Day,bool Consent);
    internal static async Task<IResult> Birthday(KafeDbContext core,Guid customer,BirthdayInput input,CancellationToken ct)
    {
        if(input.Action is not ("show" or "save" or "clear"))return Results.BadRequest();
        await using var db=Open(core);
        var feature=await db.FeatureActivations.AsNoTracking().AnyAsync(f=>f.Feature==GrowthFeature.BirthdayGift&&f.Enabled,ct);
        if(!feature&&input.Action=="save")return Results.Conflict();
        var protector=GetSupportProvider(db.Database.GetDbConnection().Database).CreateProtector("Kafe2.Growth.BirthdayMonthDay.v1",customer.ToString("N"));
        if(input.Action=="show")
        {
            var encrypted=await db.Database.SqlQuery<byte[]>($"""
                SELECT ProtectedMonthDay AS [Value] FROM v2.CustomerBirthdayConsent WHERE CustomerId={customer}
                """).SingleOrDefaultAsync(ct);
            if(encrypted is null)return Results.Ok(new {preview=true,feature,active=false});
            try{
                var value=protector.Unprotect(encrypted);
                if(value.Length!=2||!ValidBirthday(value[0],value[1]))return Results.Conflict();
                return Results.Ok(new {preview=true,feature,active=true,month=value[0],day=value[1]});
            }catch(CryptographicException){return Results.Conflict();}
        }
        if(input.Action=="save"&&(!input.Consent||!ValidBirthday(input.Month??0,input.Day??0)))return Results.BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var owner=await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.AspNetUsers WITH(UPDLOCK,HOLDLOCK) WHERE Id={customer}
            """).SingleOrDefaultAsync(ct);
        if(owner!=customer)return Results.Unauthorized();
        if(input.Action=="clear")
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM v2.CustomerBirthdayConsent WHERE CustomerId={customer}",ct);
            await tx.CommitAsync(ct);return Results.Ok(new {preview=true,active=false});
        }
        var time=TimeProvider.System.GetUtcNow();
        var bytes=protector.Protect([(byte)input.Month!.Value,(byte)input.Day!.Value]);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
           UPDATE v2.CustomerBirthdayConsent SET ProtectedMonthDay={bytes},ConsentRevision=1,SavedUtc={time} WHERE CustomerId={customer};
           IF @@ROWCOUNT=0 INSERT v2.CustomerBirthdayConsent(CustomerId,ProtectedMonthDay,ConsentRevision,SavedUtc)
               VALUES({customer},{bytes},1,{time});
           """,ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new {preview=true,active=true,rewardIssued=false});
    }
    private static bool ValidBirthday(int month,int day)=>month is >=1 and <=12&&day>=1&&day<=(month<=6?31:30);
}

