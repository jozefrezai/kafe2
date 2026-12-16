using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class LocalDbFactAttribute : FactAttribute
{
    public LocalDbFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("KAFE2_TEST_DATABASE") is null)
            Skip = "Requires a uniquely named LocalDB fixture and applied InitialV1 migration.";
    }
}

public sealed class Phase01LocalDbTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 6, 0, 0, TimeSpan.Zero);
    private static KafeDbContext NewContext()
    {
        var name = Environment.GetEnvironmentVariable("KAFE2_TEST_DATABASE");
        if (name is null || !System.Text.RegularExpressions.Regex.IsMatch(name, "^Kafe2_Test_Phase01_[a-f0-9]{12}$"))
            throw new InvalidOperationException("Only a dedicated test database is allowed.");
        var cs = new SqlConnectionStringBuilder
        {
            DataSource = @"(localdb)\MSSQLLocalDB", InitialCatalog = name, IntegratedSecurity = true, ConnectTimeout = 10
        };
        return new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs.ConnectionString).Options);
    }

    [LocalDbFact]
    public async Task RejectsDuplicatesAndSerializesLastTableAndWalletBalance()
    {
        await using var seed = NewContext();
        var owner = new KafeUser { Id = Guid.NewGuid(), UserName = "synthetic-owner" };
        var secondOwner = new KafeUser { Id = Guid.NewGuid(), UserName = "synthetic-second-owner" };
        var a = new KafeUser { Id = Guid.NewGuid(), UserName = "synthetic-a" };
        var b = new KafeUser { Id = Guid.NewGuid(), UserName = "synthetic-b" };
        var city = new City { Id = Guid.NewGuid(), Name = "Synthetic" };
        var business = new Business { Id = Guid.NewGuid(), OwnerId = owner.Id, Type = VenueType.Cafe };
        var branch = new Branch { Id = Guid.NewGuid(), BusinessId = business.Id, CityId = city.Id };
        var seat = new SeatResource { Id = Guid.NewGuid(), BranchId = branch.Id, Label = "A1", Seats = 2, OnlineSeats = 2, DefaultVisitMinutes = 60 };
        var siblingBranch = new Branch { Id = Guid.NewGuid(), BusinessId = business.Id, CityId = city.Id };
        var secondBusiness = new Business { Id = Guid.NewGuid(), OwnerId = secondOwner.Id, Type = VenueType.Cafe };
        var otherBranch = new Branch { Id = Guid.NewGuid(), BusinessId = secondBusiness.Id, CityId = city.Id };
        var offer = new BranchOffer { Id = Guid.NewGuid(), BranchId = branch.Id, DraftedById = owner.Id, DiscountBasisPoints = 1000,
            FirstLocalDate = new DateOnly(2026, 12, 14), LastLocalDate = new DateOnly(2026, 12, 15),
            StartsAtLocal = new TimeOnly(8, 0), EndsAtLocal = new TimeOnly(13, 0), QuotaPerWindow = 1 };
        var commission = new CommissionSchedule { Id = Guid.NewGuid(), BranchId = branch.Id, Revision = 1, EffectiveFromUtc = Now };
        seed.AddRange(owner, secondOwner, a, b, city, business, secondBusiness, branch, siblingBranch, otherBranch, seat, offer, commission);
        await seed.SaveChangesAsync();

        var marketer = new KafeUser { Id = Guid.NewGuid(), UserName = "synthetic-marketer" };
        var limitedManager = new KafeUser { Id = Guid.NewGuid(), UserName = "synthetic-local-manager" };
        var readRole = new IdentityRole<Guid> { Id = Guid.NewGuid(), Name = "ScopedBranchReader" };
        var approvalRole = new IdentityRole<Guid> { Id = Guid.NewGuid(), Name = "ScopedBranchApprover" };
        seed.AddRange(marketer, limitedManager, readRole, approvalRole,
            new Permission { Key = "Branch.Read" }, new Permission { Key = "Branch.Approve" },
            new RolePermission { RoleId = readRole.Id, PermissionKey = "Branch.Read" },
            new RolePermission { RoleId = approvalRole.Id, PermissionKey = "Branch.Approve" },
            new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = marketer.Id, RoleId = readRole.Id, BranchId = branch.Id },
            new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = limitedManager.Id, RoleId = approvalRole.Id, BranchId = otherBranch.Id });
        await seed.SaveChangesAsync();
        var access = new BranchAccessReader(seed);
        Assert.True(await access.CanOwnerReadAsync(owner.Id, branch.Id));
        Assert.True(await access.CanOwnerReadAsync(owner.Id, siblingBranch.Id));
        Assert.False(await access.CanOwnerReadAsync(secondOwner.Id, branch.Id));
        Assert.True(await access.HasScopedPermissionAsync(marketer.Id, branch.Id, "Branch.Read"));
        Assert.False(await access.HasScopedPermissionAsync(marketer.Id, siblingBranch.Id, "Branch.Read"));
        Assert.False(await access.HasScopedPermissionAsync(marketer.Id, branch.Id, "Branch.Approve"));
        Assert.True(await access.HasScopedPermissionAsync(limitedManager.Id, otherBranch.Id, "Branch.Approve"));
        Assert.False(await access.HasScopedPermissionAsync(limitedManager.Id, branch.Id, "Branch.Approve"));

        var publicReader = new PublicBranchReader(seed);
        Assert.Null(await publicReader.FindAsync(branch.Id));
        branch.BusinessReview = ReviewState.Accepted;
        branch.OwnerAcceptance = ReviewState.Accepted;
        branch.MapReview = ReviewState.Accepted;
        branch.Latitude = 28.912m;
        branch.Longitude = 50.843m;
        await seed.SaveChangesAsync();
        Assert.Equal(branch.Id, (await publicReader.FindAsync(branch.Id))!.Id);
        Assert.DoesNotContain(typeof(PublicBranch).GetProperties(), p =>
            p.Name.Contains("Owner", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("National", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("Iban", StringComparison.OrdinalIgnoreCase));

        Booking Hold(Guid customer) => new()
        {
            Id = Guid.NewGuid(), BranchId = branch.Id, SeatResourceId = seat.Id, CustomerId = customer,
            PartySize = 2, StartsUtc = Now.AddMinutes(45), VisitEndsUtc = Now.AddMinutes(105),
            BlocksUntilUtc = Now.AddMinutes(115), HoldExpiresUtc = Now.AddMinutes(10), State = BookingState.Held
        };
        var h1 = Hold(a.Id);
        var h2 = Hold(b.Id);
        await using var left = NewContext();
        await using var right = NewContext();
        var holdResult = await Task.WhenAll(new CapacityAndWalletWriter(left).TryCreateHoldAsync(h1),
            new CapacityAndWalletWriter(right).TryCreateHoldAsync(h2));
        Assert.Single(holdResult, x => x);
        var winner = holdResult[0] ? h1 : h2;
        Assert.Equal(1, await seed.Bookings.CountAsync(x => x.SeatResourceId == seat.Id));

        var purchase = new Purchase { Id = Guid.NewGuid(), BookingId = winner.Id, BranchId = branch.Id, OfferId = offer.Id,
            CommissionScheduleId = commission.Id, PayerId = winner.CustomerId, Kind = PurchaseKind.PrepaidCredit,
            NominalRial = 1600, PayableRial = 1400, DiscountBasisPoints = 1000, PurchasedUtc = Now };
        var wallet = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = winner.CustomerId };
        var bank = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.Bank };
        var document = new LedgerDocument { Id = Guid.NewGuid(), EventKey = Guid.NewGuid().ToString(), CreatedUtc = Now };
        PurchasePayment Payment() => new() { Id = Guid.NewGuid(), PurchaseId = purchase.Id, RequestedById = winner.CustomerId,
            RequestKey = Guid.NewGuid(), IsOnsiteIncrease = true, NominalRial = 800, TotalRial = 700, WalletRial = 700, State = PaymentState.Created };
        var pay1 = Payment();
        var pay2 = Payment();
        var credential = new EntryCredential { Id = Guid.NewGuid(), BookingId = winner.Id, Kind = EntryCredentialKind.Qr,
            SecretDigest = "synthetic-not-a-real-secret", ExpiresUtc = Now.AddHours(1) };
        var visit = new Visit { Id = Guid.NewGuid(), BookingId = winner.Id, EntryCredentialId = credential.Id, ArrivedUtc = Now.AddHours(1) };
        var rating = new VisitRating { Id = Guid.NewGuid(), VisitId = visit.Id, SubmittedById = winner.CustomerId, Stars = 5 };
        var attempt = new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = pay1.Id, ProviderCode = "test",
            RequestReference = Guid.NewGuid().ToString(), ProviderReference = "test-duplicate", StartedUtc = Now, State = PaymentState.Created };
        seed.AddRange(purchase, wallet, bank, document, pay1, pay2, credential, visit, rating, attempt,
            new LedgerEntry { DocumentId = document.Id, LineNumber = 1, AccountId = bank.Id, Side = EntrySide.Debit, AmountRial = 1000 },
            new LedgerEntry { DocumentId = document.Id, LineNumber = 2, AccountId = wallet.Id, Side = EntrySide.Credit, AmountRial = 1000 });
        await seed.SaveChangesAsync();

        WalletHold Reserve(Guid payment) => new() { Id = Guid.NewGuid(), PaymentId = payment, WalletAccountId = wallet.Id,
            AmountRial = 700, ExpiresUtc = Now.AddMinutes(10) };
        var walletResult = await Task.WhenAll(new CapacityAndWalletWriter(left).TryReserveWalletAsync(Reserve(pay1.Id)),
            new CapacityAndWalletWriter(right).TryReserveWalletAsync(Reserve(pay2.Id)));
        Assert.Single(walletResult, x => x);
        Assert.Equal(700, await seed.Set<WalletHold>().Where(x => x.WalletAccountId == wallet.Id).SumAsync(x => x.AmountRial));

        async Task Reject<T>(T entity, int[] numbers) where T : class
        {
            await using var db = NewContext();
            db.Add(entity);
            var err = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Contains(((SqlException)err.InnerException!).Number, numbers);
        }
        await Reject(new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = pay2.Id, ProviderCode = attempt.ProviderCode,
            RequestReference = Guid.NewGuid().ToString(), ProviderReference = attempt.ProviderReference, StartedUtc = Now, State = PaymentState.Created }, [2601, 2627]);
        await Reject(new Visit { Id = Guid.NewGuid(), BookingId = winner.Id, EntryCredentialId = credential.Id, ArrivedUtc = Now }, [2601, 2627]);
        await Reject(new VisitRating { Id = Guid.NewGuid(), VisitId = visit.Id, SubmittedById = winner.CustomerId, Stars = 5 }, [2601, 2627]);
        await Reject(new SeatResource { Id = Guid.NewGuid(), BranchId = branch.Id, Label = "Bad", Seats = -1, DefaultVisitMinutes = 60 }, [547]);
        await Reject(new CommissionTier { Id = Guid.NewGuid(), ScheduleId = commission.Id, RateBasisPoints = 10001 }, [547]);
        await Reject(new SeatResource { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), Label = "Orphan", Seats = 1, DefaultVisitMinutes = 60 }, [547]);
        await Reject(new SeatOccupancy { Id = Guid.NewGuid(), BranchId = otherBranch.Id, SeatResourceId = seat.Id,
            Kind = OccupancyKind.WalkIn, StartsUtc = Now, EndsUtc = Now.AddMinutes(30) }, [547]);
    }
}


