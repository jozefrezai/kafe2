using System.Data;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kafe2.Infrastructure.Persistence;

public enum CafeEnrollmentResult { Saved=1, Invalid, Forbidden, Conflict }
public sealed record CafeEnrollmentSession(string Token,Guid BranchId)
{
    public override string ToString()=>nameof(CafeEnrollmentSession);
}
public sealed record CafeEnrollmentProfile(Guid BranchId,string CafeName,string? OwnerName,string? ContactPhone,string? Description);

/// <summary>Isolated pre-verification profile enrollment, not an owner authorization or MFA bypass.</summary>
public sealed class CafeOwnerEnrollmentStore(KafeDbContext db,TimeProvider time,bool sharedJourney=false)
{
    private static readonly PasswordHasher<KafeUser> Hasher=new();
    private static readonly KafeUser Subject=new();
    private static readonly Lazy<string> Unknown=new(()=>Hasher.HashPassword(Subject,Convert.ToHexString(RandomNumberGenerator.GetBytes(32))));

    // Direct construction remains restricted to the local preview. The normal host
    // explicitly registers this store for pending invitations only.
    private bool NormalHost { get; init; }

    public static void RegisterInvitations(IServiceCollection services) =>
        services.AddScoped(p => new CafeOwnerEnrollmentStore(p.GetRequiredService<KafeDbContext>(), TimeProvider.System)
        {
            NormalHost = true
        });

    private bool Available()
    {
        if (NormalHost) return db.Database.IsSqlServer() &&
            Environment.GetEnvironmentVariable("KAFE2_WEB_SANDBOX") is null;
        if(!OperatingSystem.IsWindows()||db.Database.GetDbConnection() is not SqlConnection c)return false;
        var cfg=new SqlConnectionStringBuilder(c.ConnectionString);
        return cfg.IntegratedSecurity && cfg.AttachDBFilename.Length==0 &&
            string.Equals(cfg.DataSource,@"(localdb)\MSSQLLocalDB",StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(cfg.InitialCatalog,@"\AKafe2_Demo_[a-f0-9]{12}\z",RegexOptions.CultureInvariant) &&
            string.Equals(cfg.InitialCatalog,Environment.GetEnvironmentVariable("KAFE2_WEB_SANDBOX"),StringComparison.Ordinal);
    }

    // An explicitly enabled loopback demo may turn the invitation into ownership of
    // one synthetic branch. The normal host never provisions or accepts this identity.
    private bool BranchDemo => sharedJourney && !NormalHost && Available() &&
        Environment.GetEnvironmentVariable("KAFE2_UI13_SHARED_JOURNEY") == "1";

    public async Task<(Guid UserId, Guid CityId, Guid BranchId)?> ReadDemoOwnerAsync(
        string? token, CancellationToken ct=default)
    {
        var key=Digest(token);
        if (!BranchDemo || key is null) return null;
        var now=time.GetUtcNow().ToUniversalTime();
        var rows=await db.Database.SqlQuery<DemoOwnerRow>($"""
            SELECT z.OwnerId AS UserId,b.CityId,b.Id AS BranchId
            FROM dbo.CafeOwnerEnrollmentDrafts e
            JOIN dbo.Branches b ON b.Id=e.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId
            JOIN dbo.AspNetUsers u ON u.Id=z.OwnerId AND u.Id=b.Id
            WHERE e.SessionDigest={key} AND e.SessionExpiresUtc>{now} AND e.PasswordChangedUtc IS NOT NULL
              AND z.Type=1 AND z.RecruitedById=e.IssuedById AND u.NormalizedUserName LIKE 'DEMO-ENROLLED-%'
            """).ToListAsync(ct);
        var row=rows.SingleOrDefault();
        return row is null ? null : (row.UserId,row.CityId,row.BranchId);
    }

    private sealed class DemoOwnerRow
    {
        public Guid UserId {get;set;}
        public Guid CityId {get;set;}
        public Guid BranchId {get;set;}
    }

    public async Task<bool> HasUsableAccountAsync(Guid marketer,Guid branch,CancellationToken ct=default)
    {
        if(!Available()||marketer==Guid.Empty||branch==Guid.Empty)return false;
        var now=time.GetUtcNow().ToUniversalTime();
        return (await db.Database.SqlQuery<int>($"""
            IF OBJECT_ID(N'dbo.CafeOwnerEnrollmentDrafts',N'U') IS NULL
                BEGIN SELECT 0 AS [Value]; RETURN; END;
            SELECT CASE WHEN EXISTS(
                SELECT 1 FROM dbo.CafeOwnerEnrollmentDrafts e
                JOIN dbo.Branches b ON b.Id=e.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId
                WHERE e.BranchId={branch} AND e.IssuedById={marketer} AND z.RecruitedById={marketer}
                  AND b.OwnerAcceptance=0 AND z.Type=1 AND (e.PasswordChangedUtc IS NOT NULL OR e.ExpiresUtc>={now})
            ) THEN 1 ELSE 0 END AS [Value];
            """).ToListAsync(ct)).Single()==1;
    }

    public async Task<CafeEnrollmentResult> IssueAsync(Guid marketer,Guid branch,string? login,string? temporary,CancellationToken ct=default)
    {
        if(!Available()||marketer==Guid.Empty||branch==Guid.Empty)return CafeEnrollmentResult.Forbidden;
        var username=CafeOwnerEnrollmentCredentials.NormalizeLogin(login);
        if(username is null||!CafeOwnerEnrollmentCredentials.ValidSecret(temporary))return CafeEnrollmentResult.Invalid;
        var hash=CafeOwnerEnrollmentCredentials.Hash(Subject,Hasher,temporary)!;
        var now=time.GetUtcNow().ToUniversalTime();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        try{
            if(!await OrganizationUsernameNamespace.TryAcquireAsync(db,ct))return CafeEnrollmentResult.Forbidden;
            var result=await db.Database.SqlQuery<int>($"""
                SET NOCOUNT ON;
                IF NOT EXISTS(SELECT 1 FROM dbo.Branches b WITH(UPDLOCK,HOLDLOCK) JOIN dbo.Businesses z ON z.Id=b.BusinessId
                    WHERE b.Id={branch} AND b.OwnerAcceptance=0 AND z.Type=1 AND z.RecruitedById={marketer}
                    AND EXISTS(SELECT 1 FROM dbo.ScopedRoleAssignments a JOIN dbo.RolePermissions p ON p.RoleId=a.RoleId
                        WHERE a.UserId={marketer} AND a.BranchId IS NULL AND (a.CityId IS NULL OR a.CityId=b.CityId)
                        AND p.PermissionKey COLLATE Latin1_General_100_BIN2=N'Branch.RegisterMarketer'
                        AND DATALENGTH(p.PermissionKey)=DATALENGTH(N'Branch.RegisterMarketer')))
                    BEGIN SELECT 3 AS [Value]; RETURN; END;
                IF EXISTS(SELECT 1 FROM dbo.AspNetUsers WHERE NormalizedUserName={username}) OR
                    EXISTS(SELECT 1 FROM dbo.CafeOwnerEnrollmentDrafts WHERE BranchId={branch} OR NormalizedLogin={username}
                        OR CONVERT(nvarchar(256),NormalizedLogin) COLLATE DATABASE_DEFAULT={username})
                    BEGIN SELECT 4 AS [Value]; RETURN; END;
                INSERT dbo.CafeOwnerEnrollmentDrafts(BranchId,IssuedById,NormalizedLogin,PasswordVerifier,CreatedUtc,ExpiresUtc)
                    VALUES({branch},{marketer},{username},{hash},{now},{now.AddHours(48)});
                SELECT 1 AS [Value];
                """).ToListAsync(ct);
            await tx.CommitAsync(ct);
            return (CafeEnrollmentResult)result.Single();
        }catch(SqlException e) when(e.Number is 1205 or 2601 or 2627){return CafeEnrollmentResult.Conflict;}
    }

    public async Task<CafeEnrollmentSession?> SignInAsync(string? login,string? password,CancellationToken ct=default)
    {
        var username=CafeOwnerEnrollmentCredentials.NormalizeLogin(login);
        if(!Available()||username is null||!CafeOwnerEnrollmentCredentials.ValidSecret(password))return null;
        var now=time.GetUtcNow().ToUniversalTime();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var branchDemo=BranchDemo;
        var rows=await db.Database.SqlQuery<LoginRow>($"""
            SELECT e.BranchId,e.PasswordVerifier,e.PasswordChangedUtc AS ActivatedUtc,e.ExpiresUtc,e.RetryAfterUtc,e.FailureCount
            FROM dbo.CafeOwnerEnrollmentDrafts e WITH(UPDLOCK,HOLDLOCK)
            JOIN dbo.Branches b ON b.Id=e.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId
            WHERE e.NormalizedLogin={username} AND (b.OwnerAcceptance=0 OR ({branchDemo} = 1 AND z.OwnerId=b.Id)) AND z.Type=1 AND z.RecruitedById=e.IssuedById
            """).ToListAsync(ct);
        var row=rows.SingleOrDefault();
        var available=row is not null && !(row.RetryAfterUtc>now) &&
            (row.ActivatedUtc is not null || now<=row.ExpiresUtc);
        var matches=Hasher.VerifyHashedPassword(Subject,available?row!.PasswordVerifier:Unknown.Value,password!)
            !=PasswordVerificationResult.Failed;
        if(!available)return null;
        var target=row!;
        if(!matches){
            byte count=target.FailureCount;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.CafeOwnerEnrollmentDrafts
                SET FailureCount={(count>=4?0:count+1)},RetryAfterUtc={(count>=4?(DateTimeOffset?)now.AddMinutes(15):null)}
                WHERE BranchId={target.BranchId};
                """,ct);
            await tx.CommitAsync(ct);
            return null;
        }
        if (branchDemo)
        {
            var business=await (from b in db.Branches join z in db.Businesses on b.BusinessId equals z.Id
                where b.Id==target.BranchId select z).SingleAsync(ct);
            var identity="DEMO-ENROLLED-"+target.BranchId.ToString("N").ToUpperInvariant();
            if (business.OwnerId!=target.BranchId)
            {
                db.Users.Add(new KafeUser { Id=target.BranchId, UserName=identity, NormalizedUserName=identity,
                    SecurityStamp=Guid.NewGuid().ToString("N"), PhoneNumber="+12025550199", PhoneNumberConfirmed=true });
                business.OwnerId=target.BranchId;
                await db.SaveChangesAsync(ct);
            }
            else if (!await db.Users.AnyAsync(u=>u.Id==target.BranchId && u.NormalizedUserName==identity,ct))
                return null;
            db.ChangeTracker.Clear();
        }
        var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var digest=Digest(token)!;
        // Legacy column name: stores activation time; the issued password is not changed.
        var activated=target.ActivatedUtc??now;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CafeOwnerEnrollmentDrafts SET PasswordChangedUtc={activated},
                SessionDigest={digest},SessionExpiresUtc={now.AddMinutes(30)},FailureCount=0,RetryAfterUtc=NULL
            WHERE BranchId={target.BranchId};
            """,ct);
        await tx.CommitAsync(ct);
        return new(token,target.BranchId);
    }

    public async Task<CafeEnrollmentProfile?> ReadAsync(string? token,CancellationToken ct=default)
    {
        var key=Digest(token);
        if(!Available()||key is null)return null;
        var now=time.GetUtcNow().ToUniversalTime();
        var branchDemo=BranchDemo;
        return (await db.Database.SqlQuery<CafeEnrollmentProfile>($"""
            SELECT e.BranchId,b.Name AS CafeName,e.OwnerName,e.ContactPhone,e.Description
            FROM dbo.CafeOwnerEnrollmentDrafts e
            JOIN dbo.Branches b ON b.Id=e.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId
            WHERE e.SessionDigest={key} AND e.SessionExpiresUtc>{now} AND e.PasswordChangedUtc IS NOT NULL
              AND (b.OwnerAcceptance=0 OR ({branchDemo} = 1 AND z.OwnerId=b.Id)) AND z.Type=1 AND z.RecruitedById=e.IssuedById
            """).ToListAsync(ct)).SingleOrDefault();
    }

    public async Task<bool> SaveAsync(string? token,string? ownerName,string? contactPhone,string? description,CancellationToken ct=default)
    {
        var key=Digest(token);
        var name=ownerName?.Trim();
        var phone=NormalizePhone(contactPhone);
        var about=description?.Trim()??"";
        if(!Available()||key is null||name is not {Length:>=2 and <=160}||name.Any(char.IsControl)||
            phone is null||about.Length>800||about.Any(c=>char.IsControl(c)&&c is not ('\n' or '\r' or '\t')))return false;
        var now=time.GetUtcNow().ToUniversalTime();
        var branchDemo=BranchDemo;
        return (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE e SET OwnerName={name},ContactPhone={phone},Description={about},ProfileSavedUtc={now}
            FROM dbo.CafeOwnerEnrollmentDrafts e JOIN dbo.Branches b ON b.Id=e.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId
            WHERE e.SessionDigest={key} AND e.SessionExpiresUtc>{now} AND e.PasswordChangedUtc IS NOT NULL
              AND (b.OwnerAcceptance=0 OR ({branchDemo} = 1 AND z.OwnerId=b.Id)) AND z.Type=1 AND z.RecruitedById=e.IssuedById;
            """,ct))==1;
    }

    public async Task<bool> LogoutAsync(string? token,CancellationToken ct=default)
    {
        var key=Digest(token);
        return Available()&&key is not null&&(await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CafeOwnerEnrollmentDrafts SET SessionDigest=NULL,SessionExpiresUtc=NULL WHERE SessionDigest={key};
            """,ct))==1;
    }

    private static byte[]? Digest(string? token)=>token is {Length:64}&&token.All(char.IsAsciiHexDigit)
        ?SHA256.HashData(Convert.FromHexString(token)):null;
    private static string? NormalizePhone(string? raw)
    {
        if(raw?.Trim() is not {Length:>=9 and <=16} text)return null;
        var normalized=new string(text.Select(c=>c is >= '\u06f0' and <= '\u06f9'?(char)('0'+c-'\u06f0'):
            c is >= '\u0660' and <= '\u0669'?(char)('0'+c-'\u0660'):c).ToArray());
        var digits=normalized.StartsWith('+')?normalized[1..]:normalized;
        return digits.Length is >=9 and <=15 && digits.All(char.IsAsciiDigit)?normalized:null;
    }

    private sealed class LoginRow
    {
        public Guid BranchId {get;set;}
        public string PasswordVerifier {get;set;}="";
        public DateTimeOffset? ActivatedUtc {get;set;}
        public DateTimeOffset ExpiresUtc {get;set;}
        public DateTimeOffset? RetryAfterUtc {get;set;}
        public byte FailureCount {get;set;}
    }
}
