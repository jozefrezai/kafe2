using Kafe2.Web;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using System.Reflection;
using System.Security.Cryptography;

// Invoke actual closed-product validation helper, not the disabled HTTP action or any identity writer.
var assembly=typeof(Ui13MarketerOperations).Assembly;
var evidenceType=assembly.GetType("Kafe2.Web.OwnerInvitationProfileEvidence",true)!;
var gateType=assembly.GetType("Kafe2.Web.CafeOwnerInvitations",true)!;
var issue=evidenceType.GetMethod("Issue",BindingFlags.NonPublic|BindingFlags.Static)!;
var check=gateType.GetMethod("ValidateIdentityContextAsync",BindingFlags.NonPublic|BindingFlags.Static)!;
var protector=new EphemeralDataProtectionProvider().CreateProtector("Kafe2.OwnerInvitation.ProfileAction.v1");
var a=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var b=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var branchA=Guid.NewGuid();var branchB=Guid.NewGuid();
var profileA=new CafeEnrollmentProfile(branchA,"synthetic A",null,null,null);
var profileB=new CafeEnrollmentProfile(branchB,"synthetic B",null,null,null);
string Proof(string token,Guid branch)=>(string)issue.Invoke(null,new object?[]{protector,token,branch})!;
var proofA=Proof(a,branchA);var proofB=Proof(b,branchB);
var count=0;
async Task Need(string label,string? token,string? proof,CafeEnrollmentProfile? current,int? expected)
{
    var reads=0;
    Task<CafeEnrollmentProfile?> Read(string? captured,CancellationToken ct)
    {
        if(captured!=token)throw new InvalidOperationException("Unexpected token replacement.");
        reads++;
        return Task.FromResult(current);
    }
    var result=await (Task<IResult?>)check.Invoke(null,new object?[]{protector,token,proof,
        (Func<string?,CancellationToken,Task<CafeEnrollmentProfile?>>)Read,CancellationToken.None})!;
    if(reads!=1||((result as IStatusCodeHttpResult)?.StatusCode)!=expected||(expected is null)!=(result is null))
        throw new InvalidOperationException(label);
    if(expected==409)
    {
        var body=(result as IValueHttpResult)?.Value??throw new InvalidOperationException("Missing conflict marker.");
        if((body.GetType().GetProperty("error")?.GetValue(body) as string)!="profile_context_changed")
            throw new InvalidOperationException("Invalid conflict marker.");
    }
    count++;Console.WriteLine("PASS "+label);
}
await Need("same current A",a,proofA,profileA,null);
await Need("same current B",b,proofB,profileB,null);
await Need("stale displayed A, current B",b,proofA,profileB,409);
await Need("same branch different session",b,proofA,profileA,409);
await Need("same token different branch",a,proofA,profileB,409);
await Need("missing evidence",a,null,profileA,409);
await Need("malformed proof",a,"bad+",profileA,409);
await Need("expired current invitation",a,proofA,null,401);
await Need("missing invitation",null,proofA,null,401);
Console.WriteLine($"TOTAL {count} pure actual guard controls");
