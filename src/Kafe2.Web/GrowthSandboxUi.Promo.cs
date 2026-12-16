using System.Data;
using System.Text.RegularExpressions;
using Kafe2.Application.Growth;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record PromoInput(string Action,Guid? Id,string? Code,Guid? Branch,DateTimeOffset? From,
        DateTimeOffset? Until,long? FixedRial,int? PercentBasis,long MinimumRial,long BudgetRial,int SiteBasis,
        int UseLimit,int CustomerLimit,long SampleRial,bool? Active);
    internal static async Task<IResult> Promo(KafeDbContext core,Guid actor,string role,Guid homeCity,PromoInput input,CancellationToken ct)
    {
        if(role!="Manager")return Results.StatusCode(403);
        if(input.Action is not ("list" or "preview" or "create" or "toggle"))return Results.BadRequest();
        await using var db=Open(core);
        bool allowed=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
               WHERE s.UserId={actor} AND p.PermissionKey='Campaigns.Configure' AND s.BranchId IS NULL
                 AND (s.CityId IS NULL OR s.CityId={homeCity})) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct)==1;
        if(!allowed)return Results.StatusCode(403);
        var now=TimeProvider.System.GetUtcNow();
        var campaigns=db.Set<CouponCampaign>();
        if(input.Action=="list")
        {
            var rows=await campaigns.AsNoTracking().Where(x=>x.CityId==homeCity)
                .OrderByDescending(x=>x.StartsUtc).Select(x=>new {x.Id,x.Code,x.StartsUtc,x.EndsUtc,x.BudgetRial,
                    x.SpentRial,x.HeldBudgetRial,x.UsedCount,x.TotalLimit,x.Enabled}).Take(75).ToListAsync(ct);
            return Results.Ok(new {preview=true,campaigns=rows});
        }
        if(input.Action=="toggle")
        {
            if(input.Id is not { } id||id==Guid.Empty||input.Active is null)return Results.BadRequest();
            await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
            var locked=await db.Database.SqlQuery<Guid>($"""
                SELECT Id AS [Value] FROM v2.CouponCampaigns WITH (UPDLOCK,HOLDLOCK) WHERE Id={id} AND CityId={homeCity}
                """).SingleOrDefaultAsync(ct);
            if(locked!=id)return Results.NotFound();
            var current=await campaigns.SingleAsync(x=>x.Id==id,ct);
            if(input.Active.Value&&current.EndsUtc<=now)return Results.Conflict();
            current.Enabled=input.Active.Value;
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            return Results.Ok(new {preview=true,active=current.Enabled,cancelledPriorReservations=false});
        }
        var code=input.Code?.Trim().ToUpperInvariant()??"";
        if(!Regex.IsMatch(code,@"\A[A-Z0-9][A-Z0-9-]{2,31}\z",RegexOptions.CultureInvariant)||
            input.Branch==Guid.Empty||input.Id.HasValue||input.From is not { } rawStart||input.Until is not { } rawEnd||
            rawEnd<=rawStart||rawEnd-rawStart>TimeSpan.FromDays(365)||rawEnd<=now||input.SiteBasis is <0 or >10_000||
            input.BudgetRial is <1 or >100_000_000_000L||input.MinimumRial is <0 or >10_000_000_000L||
            input.UseLimit is <1 or >100_000||input.CustomerLimit<1||input.CustomerLimit>input.UseLimit||
            !((input.FixedRial is >0&&input.FixedRial<=input.BudgetRial&&input.PercentBasis==null)||
                (input.FixedRial==null&&input.PercentBasis is >=1 and <=10_000)))return Results.BadRequest();
        var start=rawStart.ToUniversalTime();var end=rawEnd.ToUniversalTime();
        if(input.Branch is { } scoped&&!await core.Branches.AsNoTracking().AnyAsync(b=>b.Id==scoped&&b.CityId==homeCity,ct))
            return Results.NotFound();
        if(input.Action=="preview")
        {
            if(input.SampleRial is <1 or >10_000_000_000L)return Results.BadRequest();
            var cost=GrowthPromotionPolicy.QuoteCoupon(new(true,homeCity,input.Branch,start,end,false,false,
                input.MinimumRial,input.FixedRial,input.PercentBasis,input.SiteBasis),
                new(homeCity,input.Branch??new Guid("00000000-0000-0000-0000-000000000001"),start,input.SampleRial,0,false,false,true,
                    input.UseLimit,input.CustomerLimit,input.BudgetRial));
            return Results.Ok(new {preview=true,quote=cost.Outcome.ToString(),customer=cost.CustomerRial,discount=cost.DiscountRial,
                site=cost.SiteRial,branch=cost.BranchRial});
        }
        await using(var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct))
        {
            var resource="kafe2:growth:promo:"+homeCity.ToString("N")+":"+code;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @r int;
                EXEC @r=sys.sp_getapplock @Resource={resource},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
                IF @r<0 THROW 51495,'Coupon draft lock unavailable',1;
                """,ct);
            if(await campaigns.AsNoTracking().AnyAsync(c=>c.CityId==homeCity&&c.Code==code,ct))return Results.Conflict();
            var c=new CouponCampaign {Id=Guid.NewGuid(),CityId=homeCity,BranchId=input.Branch,Code=code,StartsUtc=start,EndsUtc=end,
                FixedDiscountRial=input.FixedRial,DiscountBasisPoints=input.PercentBasis,MinimumOrderRial=input.MinimumRial,
                BudgetRial=input.BudgetRial,PlatformFundingBasisPoints=input.SiteBasis,BranchFundingBasisPoints=10_000-input.SiteBasis,
                TotalLimit=input.UseLimit,PerCustomerLimit=input.CustomerLimit,Enabled=false};
            campaigns.Add(c);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            return Results.Ok(new {preview=true,id=c.Id,c.Enabled});
        }
    }
}

