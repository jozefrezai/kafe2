using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.AspNetCore.Http;
using System.Text.Json;

namespace Kafe2.Web;

/// <summary>Initial-stage only. A prior authenticated session observation may
/// bind a subsequent initial-stage mutation to the exact same possessed typed bearer.
/// Not a login credential, not an authorization grant, not an actual stage activation.</summary>
internal static class InitialOrganizationSessionActionEvidence
{
    internal static readonly Guid Deployment=Guid.Parse("b0b6897f-0d71-4ffe-a33f-c9f9915ab29c");
    internal static readonly TimeSpan Lifetime=TimeSpan.FromMinutes(5);
    internal enum Action : byte { Signout=1, RevokeOthers=2 }

    private const byte Version=1;
    // version + role + action + deployment + exact typed digest + issued/until/session/lease UTC ticks
    private const int Size=3+16+32+8*4, MaxText=512;
    private static bool Supported(OrganizationPortalRole role,Action action)=>
        (role is OrganizationPortalRole.Manager or OrganizationPortalRole.Marketer or OrganizationPortalRole.Owner) &&
        (action is Action.Signout or Action.RevokeOthers);
    private static IDataProtector Protector(IDataProtectionProvider provider,OrganizationPortalRole role,Action action)=>
        provider.CreateProtector("KAFE2","initial-organization-session-action","v1",Deployment.ToString("N"),
            ((int)role).ToString(CultureInfo.InvariantCulture),((byte)action).ToString(CultureInfo.InvariantCulture));
    private static bool Utc(DateTimeOffset t)=>t.Offset==TimeSpan.Zero;
    private static bool Bound(DateTimeOffset issued,DateTimeOffset until,DateTimeOffset session,DateTimeOffset lease)=>
        Utc(issued)&&Utc(until)&&Utc(session)&&Utc(lease)&&issued<until&&until<=session&&until<=lease&&until-issued<=Lifetime;

    /// <summary>Call only after a real current role-authenticated session observation.
    /// No raw bearer, hash, actor ID, password or MFA value may be returned separately.</summary>
    internal static string? Seal(IDataProtectionProvider provider,string? bearer,OrganizationPortalRole role,Action action,
        DateTimeOffset sessionExpiresUtc,DateTimeOffset stageLeaseExpiresUtc,DateTimeOffset now)
    {
        if(!Supported(role,action)||!Utc(now)||!Utc(sessionExpiresUtc)||!Utc(stageLeaseExpiresUtc)||
            sessionExpiresUtc<=now||stageLeaseExpiresUtc<=now||
            !OrganizationSessions.TryPortalBearerDigest(bearer,role,out var digest))return null;
        var until=now+(new[]{Lifetime,sessionExpiresUtc-now,stageLeaseExpiresUtc-now}.Min());
        if(!Bound(now,until,sessionExpiresUtc,stageLeaseExpiresUtc))return null;
        var raw=new byte[Size];
        byte[]? hash=null;
        try{
            raw[0]=Version;raw[1]=(byte)role;raw[2]=(byte)action;
            if(!Deployment.TryWriteBytes(raw.AsSpan(3,16)))return null;
            hash=Convert.FromHexString(digest!);if(hash.Length!=32)return null;
            hash.CopyTo(raw,19);
            Write(raw,51,now);Write(raw,59,until);Write(raw,67,sessionExpiresUtc);Write(raw,75,stageLeaseExpiresUtc);
            var result=WebEncoders.Base64UrlEncode(Protector(provider,role,action).Protect(raw));
            return result.Length<=MaxText?result:null;
        }catch(Exception e) when(e is CryptographicException or FormatException or ArgumentException or InvalidOperationException){return null;}
        finally{CryptographicOperations.ZeroMemory(raw);if(hash is not null)CryptographicOperations.ZeroMemory(hash);}
    }
    // Actual initial-only POST body: one exact unescaped property and one opaque
    // canonical-text value. Bounded streaming read; no model-binding aliases or duplicates.
    internal static async Task<string?> ReadRequestAsync(HttpRequest request,CancellationToken ct)
    {
        const int maxBody=1024;
        if(request.Query.Count!=0||request.ContentLength is >maxBody or <0||request.Headers.ContainsKey("Content-Encoding")||
            !System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(request.ContentType,out var media)||
            !string.Equals(media.MediaType,"application/json",StringComparison.OrdinalIgnoreCase)||media.Parameters.Count>1||
            media.Parameters.Any(p=>!string.Equals(p.Name,"charset",StringComparison.OrdinalIgnoreCase)||
                !(string.Equals(p.Value,"utf-8",StringComparison.OrdinalIgnoreCase)||string.Equals(p.Value,"\"utf-8\"",StringComparison.OrdinalIgnoreCase))))return null;
        var buffer=new byte[maxBody+1];var used=0;
        try{
            while(used<buffer.Length){
                var count=await request.Body.ReadAsync(buffer.AsMemory(used),ct);
                if(count==0)break;
                used+=count;
            }
            if(used==0||used>maxBody)return null;
            return ParseRequest(buffer.AsSpan(0,used));
        }catch(Exception e) when(e is IOException or BadHttpRequestException or JsonException or InvalidOperationException){return null;}
        finally{CryptographicOperations.ZeroMemory(buffer);}
    }
    internal static string? ParseRequest(ReadOnlySpan<byte> raw)
    {
        if(raw.IsEmpty||raw.Length>1024)return null;
        try{
            var json=new Utf8JsonReader(raw,new JsonReaderOptions{MaxDepth=2});
            if(!json.Read()||json.TokenType!=JsonTokenType.StartObject||
                !json.Read()||json.TokenType!=JsonTokenType.PropertyName||json.ValueIsEscaped||!json.ValueTextEquals("actionEvidence"u8)||
                !json.Read()||json.TokenType!=JsonTokenType.String||json.ValueIsEscaped)return null;
            var evidence=json.GetString();
            if(evidence is not {Length:>0 and <=MaxText}||!evidence.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_')||
                evidence.Length%4==1||!json.Read()||json.TokenType!=JsonTokenType.EndObject||json.Read())return null;
            return evidence;
        }catch(JsonException){return null;}
    }
    internal static async Task<Permit?> ReadAndVerifyAsync(HttpRequest request,IDataProtectionProvider provider,
        string? capturedRequestBearer,OrganizationPortalRole role,Action action,DateTimeOffset stageLeaseExpiresUtc,
        TimeProvider clock,CancellationToken ct)
    {
        // Malformed/wrong-role/legacy cookie is denied before even reading input or DP.
        if(!OrganizationSessions.IsPortalBearer(capturedRequestBearer,role))return null;
        var evidence=await ReadRequestAsync(request,ct);
        return Permit.Verify(provider,evidence,capturedRequestBearer,role,action,stageLeaseExpiresUtc,clock.GetUtcNow());
    }
    // Shared exact HTTP proof/dispatch seam. A mismatch never calls mutation or
    // cookie deletion. The application callback receives only a verified permit.
    internal static async Task<IResult> ExecuteAsync(HttpContext http,IDataProtectionProvider provider,
        string? capturedRequestBearer,OrganizationPortalRole role,Action action,DateTimeOffset stageLeaseExpiresUtc,
        TimeProvider clock,Func<Permit,CancellationToken,Task<int?>> mutation,System.Action? signoutSucceeded,CancellationToken ct)
    {
        if((action==Action.Signout)!=(signoutSucceeded is not null))return Results.Conflict();
        var permit=await ReadAndVerifyAsync(http.Request,provider,capturedRequestBearer,role,action,stageLeaseExpiresUtc,clock,ct);
        if(permit is null)return Results.Conflict();
        var changed=await mutation(permit,ct);
        if(changed is null or <0||action==Action.Signout&&changed>1)return Results.Conflict();
        if(action==Action.Signout){signoutSucceeded!();return Results.NoContent();}
        return Results.Ok(new{revoked=changed.Value});
    }

    private static void Write(byte[] raw,int offset,DateTimeOffset value)=>
        BinaryPrimitives.WriteInt64BigEndian(raw.AsSpan(offset,8),value.UtcDateTime.Ticks);
    private static DateTimeOffset Read(byte[] raw,int offset)=>
        new(BinaryPrimitives.ReadInt64BigEndian(raw.AsSpan(offset,8)),TimeSpan.Zero);

    // This immutable permit contains only deadlines, never a bearer, digest or account ID.
    // It can be created only by the nested verifier. Still requires the actual role-authenticated
    // transaction before revoke-others. Signout uses the same captured request bearer.
    internal sealed class Permit
    {
        private Permit(OrganizationPortalRole role,Action action,DateTimeOffset issued,DateTimeOffset until,DateTimeOffset session,DateTimeOffset lease)
        {Role=role;ExpectedAction=action;IssuedUtc=issued;ExpiresUtc=until;SessionExpiresUtc=session;StageLeaseExpiresUtc=lease;}
        internal OrganizationPortalRole Role{get;}
        internal Action ExpectedAction{get;}
        internal DateTimeOffset IssuedUtc{get;}
        internal DateTimeOffset ExpiresUtc{get;}
        internal DateTimeOffset SessionExpiresUtc{get;}
        internal DateTimeOffset StageLeaseExpiresUtc{get;}
        internal bool IsFreshForCurrentSession(OrganizationPortalRole expectedRole,Action expectedAction,DateTimeOffset now,DateTimeOffset actualSessionExpiry,DateTimeOffset actualStageLease)=>
            Role==expectedRole&&ExpectedAction==expectedAction&&Utc(now)&&Utc(actualSessionExpiry)&&Utc(actualStageLease)&&Bound(IssuedUtc,ExpiresUtc,SessionExpiresUtc,StageLeaseExpiresUtc)&&
            actualSessionExpiry==SessionExpiresUtc&&actualStageLease==StageLeaseExpiresUtc&&now>=IssuedUtc&&now<ExpiresUtc;

        internal static Permit? Verify(IDataProtectionProvider provider,string? evidence,string? capturedRequestBearer,
            OrganizationPortalRole expectedRole,Action expectedAction,DateTimeOffset actualStageLeaseExpiresUtc,DateTimeOffset now)
        {
            if(!Supported(expectedRole,expectedAction)||!Utc(now)||!Utc(actualStageLeaseExpiresUtc)||actualStageLeaseExpiresUtc<=now||
                evidence is not {Length:>0 and <=MaxText}||!evidence.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_')||
                !OrganizationSessions.TryPortalBearerDigest(capturedRequestBearer,expectedRole,out var digest))return null;
            byte[]? raw=null,hash=null;
            try{
                var cipher=WebEncoders.Base64UrlDecode(evidence);
                if(WebEncoders.Base64UrlEncode(cipher)!=evidence)return null;
                raw=Protector(provider,expectedRole,expectedAction).Unprotect(cipher);
                if(raw.Length!=Size||raw[0]!=Version||raw[1]!=(byte)expectedRole||raw[2]!=(byte)expectedAction||
                    new Guid(raw.AsSpan(3,16))!=Deployment)return null;
                hash=Convert.FromHexString(digest!);
                if(hash.Length!=32||!CryptographicOperations.FixedTimeEquals(raw.AsSpan(19,32),hash))return null;
                var issued=Read(raw,51);var until=Read(raw,59);var session=Read(raw,67);var lease=Read(raw,75);
                var permit=new Permit(expectedRole,expectedAction,issued,until,session,lease);
                return permit.IsFreshForCurrentSession(expectedRole,expectedAction,now,session,actualStageLeaseExpiresUtc)?permit:null;
            }catch(Exception e) when(e is CryptographicException or FormatException or ArgumentException or InvalidOperationException){return null;}
            finally{if(raw is not null)CryptographicOperations.ZeroMemory(raw);if(hash is not null)CryptographicOperations.ZeroMemory(hash);}
        }
    }
}
