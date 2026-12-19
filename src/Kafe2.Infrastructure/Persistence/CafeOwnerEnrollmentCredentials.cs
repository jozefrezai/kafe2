using Microsoft.AspNetCore.Identity;

namespace Kafe2.Infrastructure.Persistence;

// The enrollment store must enforce ownership, expiry, attempt limits and atomic consumption.
// This deliberately cannot create an organization bearer or mark a phone/factor as verified.
internal static class CafeOwnerEnrollmentCredentials
{
    internal static string? NormalizeLogin(string? name)
    {
        if(name is not {Length:>=4 and <=48} || !char.IsAsciiLetter(name[0]) ||
            !name.All(c=>char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            return null;
        return name.ToUpperInvariant();
    }

    internal static bool ValidSecret(string? password) =>
        password is {Length:>=12 and <=128} &&
        !password.Any(c=>char.IsControl(c) || char.IsSurrogate(c)) &&
        !string.IsNullOrWhiteSpace(password) && password.Any(c=>!char.IsWhiteSpace(c));

    internal static string? Hash(KafeUser user,IPasswordHasher<KafeUser> hasher,string? password) =>
        ValidSecret(password)?hasher.HashPassword(user,password!):null;
}