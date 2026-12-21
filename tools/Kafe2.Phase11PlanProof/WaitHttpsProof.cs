using System.Globalization;
using System.Security.Cryptography;
using Kafe2.Application.Auth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.EntityFrameworkCore;

internal static class WaitHttpsProof
{
    internal static async Task<(string Token, Guid Customer, string FromLocal, string ToLocal, DateTimeOffset FromUtc, DateTimeOffset ToUtc)>
        Issue(KafeRestaurantWebDbContext fixture, Guid branch, TimeProvider clock, int subscriber = 183)
    {
        if (subscriber is <100 or >199) throw new ArgumentOutOfRangeException(nameof(subscriber));
        var fictionalPhone = "+12025550"+subscriber.ToString(CultureInfo.InvariantCulture);
        var options = new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(fixture.Database.GetConnectionString()).Options;
        var delivery = new LocalDelivery(fictionalPhone);
        var otpKey = RandomNumberGenerator.GetBytes(32);
        var identityKey = RandomNumberGenerator.GetBytes(32);
        await using var issuing = new KafeDbContext(options);
        var proof = await new CustomerOtpCodes(issuing, clock, delivery, otpKey).IssueAsync(fictionalPhone);
        if (proof.Outcome != CustomerCodeSendOutcome.Sent || proof.ChallengeId != delivery.Id || delivery.Code is not {Length:6})
            throw new InvalidOperationException("Synthetic waitlist OTP was not issued.");
        await using var signing = new KafeDbContext(options);
        var issue = await new CustomerSessions(signing,clock,new(signing,clock,delivery,otpKey),identityKey)
            .SignInAsync(delivery.Id, fictionalPhone, delivery.Code);
        if (issue is not {Outcome:CustomerSessionOutcome.Issued, BearerToken:not null})
            throw new InvalidOperationException("Synthetic waitlist customer could not sign in.");
        var customer = await CustomerSessions.AuthenticateStoredAsync(issuing,clock,issue.BearerToken)
            ?? throw new InvalidOperationException("Missing central customer.");
        var eligibility = await new RestaurantWaitEntryEligibility(fixture,clock).ReadAsync(branch)
            ?? throw new InvalidOperationException("Missing wait fixture eligibility.");
        var zone = TimeZoneInfo.FindSystemTimeZoneById(eligibility.TimeZoneId);
        var from = DateTimeOffset.FromUnixTimeSeconds((clock.GetUtcNow().ToUnixTimeSeconds()/60+120)*60);
        var to = from.AddMinutes(15);
        string Local(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc,zone).ToString("yyyy-MM-dd'T'HH:mm",CultureInfo.InvariantCulture);
        return (issue.BearerToken, customer.CustomerId, Local(from), Local(to), from, to);
    }

    private sealed class LocalDelivery(string only) : ICustomerCodeSender
    {
        public Guid Id {get;private set;}
        public string? Code {get;private set;}
        public Task SendAsync(Guid deliveryId,string destination,string code,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(destination!=only || Code is not null)throw new InvalidOperationException("Dummy sender contained to its single fixture.");
            Id=deliveryId;
            Code=code;
            return Task.CompletedTask;
        }
    }
}