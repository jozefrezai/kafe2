using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CafeOwnerEnrollmentCredentialsTests
{
    [Fact]
    public void NormalizesLoginAndRejectsWhitespaceLookalikesAndShortNames()
    {
        Assert.Equal("CAFE.OWNER-1",CafeOwnerEnrollmentCredentials.NormalizeLogin("Cafe.Owner-1"));
        Assert.Null(CafeOwnerEnrollmentCredentials.NormalizeLogin(" cafe"));
        Assert.Null(CafeOwnerEnrollmentCredentials.NormalizeLogin("café.owner"));
        Assert.Null(CafeOwnerEnrollmentCredentials.NormalizeLogin("abc"));
    }

    [Fact]
    public void IssuedPasswordIsHashedAndVerifiesOnlyTheCorrectSecret()
    {
        var user=new KafeUser{Id=Guid.NewGuid()};
        var hasher=new PasswordHasher<KafeUser>();
        const string temporary="fixture enrollment password";
        Assert.Null(CafeOwnerEnrollmentCredentials.Hash(user,hasher,"weak"));
        var hash=CafeOwnerEnrollmentCredentials.Hash(user,hasher,temporary);
        Assert.NotNull(hash);
        Assert.DoesNotContain(temporary,hash);
        Assert.Equal(PasswordVerificationResult.Failed,hasher.VerifyHashedPassword(user,hash,"wrong fixture password"));
        Assert.Equal(PasswordVerificationResult.Success,hasher.VerifyHashedPassword(user,hash,temporary));
    }
}