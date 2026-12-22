using System.Security.Cryptography;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

// This is an offline proof of credential handling on the exact staged assembly, not account
// provisioning. No DB, sender or real password; ephemeral provider is never shared with a host.
if(args is not ["--offline"]||Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(x=>x.StartsWith("KAFE2_",StringComparison.OrdinalIgnoreCase)||x.StartsWith("ConnectionStrings__",StringComparison.OrdinalIgnoreCase)))return 2;
var stageProvider=new EphemeralDataProtectionProvider();var unrelatedProvider=new EphemeralDataProtectionProvider();
var hasher=new PasswordHasher<KafeUser>();int count=0;
void Check(bool ok,string label){if(!ok)throw new InvalidOperationException(label);count++;Console.WriteLine("PASS "+label);}
void MustFail(Action action,string label){try{action();}catch(CryptographicException){Check(true,label);return;}throw new InvalidOperationException(label);}
var ids=new[]{Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid()};var names=new[]{"Admin","b","owner-test"};var used=new HashSet<string>(StringComparer.Ordinal);var ciphertexts=new HashSet<string>(StringComparer.Ordinal);
for(int i=0;i<ids.Length;i++){
    var id=ids[i];var login=names[i];var user=new KafeUser{Id=id,UserName=login,NormalizedUserName=login.ToUpperInvariant(),TwoFactorEnabled=true,SecurityStamp=Guid.NewGuid().ToString("N")};
    var password=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));var secret=RandomNumberGenerator.GetBytes(32);
    try{
        Check(used.Add(password),"synthetic unique random credential "+i);
        var hash=hasher.HashPassword(user,password);Check(!hash.Contains(password,StringComparison.Ordinal)&&hasher.VerifyHashedPassword(user,hash,password)!=PasswordVerificationResult.Failed,"password hash verification "+i);
        Check(hasher.VerifyHashedPassword(user,hash,Convert.ToHexString(RandomNumberGenerator.GetBytes(24)))==PasswordVerificationResult.Failed,"wrong password rejected "+i);
        var protectedSecret=OrganizationSessions.ProtectProvisionedSecret(stageProvider,id,secret);
        Check(ciphertexts.Add(Convert.ToHexString(protectedSecret))&&!protectedSecret.AsSpan().SequenceEqual(secret),"protected TOTP distinct and not plaintext "+i);
        var plaintext=stageProvider.CreateProtector("KAFE2","organization-totp","v1",id.ToString("N")).Unprotect(protectedSecret);
        try{Check(CryptographicOperations.FixedTimeEquals(secret,plaintext),"same host key & user can unprotect "+i);}finally{CryptographicOperations.ZeroMemory(plaintext);}
        var other=ids[(i+1)%ids.Length];MustFail(()=>stageProvider.CreateProtector("KAFE2","organization-totp","v1",other.ToString("N")).Unprotect(protectedSecret),"wrong account cannot unprotect "+i);
        MustFail(()=>unrelatedProvider.CreateProtector("KAFE2","organization-totp","v1",id.ToString("N")).Unprotect(protectedSecret),"unrelated host key cannot unprotect "+i);
    }finally{CryptographicOperations.ZeroMemory(secret);}
}
try{OrganizationSessions.ProtectProvisionedSecret(stageProvider,Guid.Empty,new byte[32]);throw new InvalidOperationException("empty ID accepted");}catch(ArgumentException){Check(true,"reject invalid user identity");}
try{OrganizationSessions.ProtectProvisionedSecret(stageProvider,Guid.NewGuid(),new byte[19]);throw new InvalidOperationException("short TOTP accepted");}catch(ArgumentException){Check(true,"reject short TOTP seed");}
// Only synthetic test keys in a disposable local directory; do not copy this ring to any host.
var directory=Path.Combine(Path.GetTempPath(),"Kafe2-Synthetic-KeyRing-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
var restartSecret=RandomNumberGenerator.GetBytes(32);var restartId=Guid.NewGuid();
try{
    var first=DataProtectionProvider.Create(new DirectoryInfo(directory),b=>b.SetApplicationName("Kafe2.Stage.SyntheticProof"));
    var protectedBeforeRestart=OrganizationSessions.ProtectProvisionedSecret(first,restartId,restartSecret);
    var restarted=DataProtectionProvider.Create(new DirectoryInfo(directory),b=>b.SetApplicationName("Kafe2.Stage.SyntheticProof"));
    var unprotected=restarted.CreateProtector("KAFE2","organization-totp","v1",restartId.ToString("N")).Unprotect(protectedBeforeRestart);
    try{Check(CryptographicOperations.FixedTimeEquals(restartSecret,unprotected),"new provider with persistent isolated test keys keeps TOTP after restart");}finally{CryptographicOperations.ZeroMemory(unprotected);}
    var otherApp=DataProtectionProvider.Create(new DirectoryInfo(directory),b=>b.SetApplicationName("Kafe2.Unrelated.SyntheticProof"));
    MustFail(()=>otherApp.CreateProtector("KAFE2","organization-totp","v1",restartId.ToString("N")).Unprotect(protectedBeforeRestart),"different application discriminator cannot decrypt stage factor");
    MustFail(()=>unrelatedProvider.CreateProtector("KAFE2","organization-totp","v1",restartId.ToString("N")).Unprotect(protectedBeforeRestart),"ephemeral restart keys cannot decrypt persisted factor");
}finally{CryptographicOperations.ZeroMemory(restartSecret);Directory.Delete(directory,true);}
Console.WriteLine($"PASS {count}/{count} offline credential proof cases; no accounts provisioned, passwords or TOTP seeds displayed, SQL or SMS.");return 0;
