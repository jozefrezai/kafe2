using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class BranchAdmissionLocalDbTests
{
    [LocalDbFact]
    public async Task MapMarkerAloneCannotPublishAndOnlyScopedManagerCanAdmitVerifiedBranch()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var branch = await seed.Branches.FindAsync(data.Branch);
        var business = await seed.Businesses.FindAsync(branch!.BusinessId);
        var owner = await seed.Users.FindAsync(data.Owner);
        var marketer = new KafeUser { Id=Guid.NewGuid() };
        var manager = new KafeUser { Id=Guid.NewGuid() };
        var mapRole = new IdentityRole<Guid> { Id=Guid.NewGuid() };
        var admitRole = new IdentityRole<Guid> { Id=Guid.NewGuid() };
        business!.RecruitedById=marketer.Id;
        branch.Latitude=28.9m; branch.Longitude=50.8m;
        owner!.PhoneNumber="+15550100008"; owner.PhoneNumberConfirmed=true;
        seed.AddRange(marketer, manager, mapRole, admitRole,
            new Permission { Key="Branch.MapMarketer" }, new Permission { Key="Branch.Admission" },
            new RolePermission { RoleId=mapRole.Id, PermissionKey="Branch.MapMarketer" },
            new RolePermission { RoleId=admitRole.Id, PermissionKey="Branch.Admission" },
            new ScopedRoleAssignment { Id=Guid.NewGuid(), UserId=marketer.Id, RoleId=mapRole.Id, BranchId=branch.Id },
            new ScopedRoleAssignment { Id=Guid.NewGuid(), UserId=manager.Id, RoleId=admitRole.Id, BranchId=branch.Id });
        await seed.SaveChangesAsync();
        var clock=new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
        async Task<BranchDecisionOutcome> Decide(Guid actor, BranchDecisionKind step)
        {
            await using var db=Phase02SqlFixture.Context();
            return await new BranchAdmission(db,clock).DecideAsync(actor,branch.Id,step);
        }
        await using var query=Phase02SqlFixture.Context();
        Assert.Equal(BranchDecisionOutcome.Changed, await Decide(marketer.Id, BranchDecisionKind.ApproveMap));
        Assert.Null(await new PublicBranchReader(query).FindAsync(branch.Id));
        Assert.Equal(BranchDecisionOutcome.Forbidden, await Decide(marketer.Id, BranchDecisionKind.ApproveBusiness));
        Assert.Equal(BranchDecisionOutcome.PrerequisiteMissing, await Decide(manager.Id, BranchDecisionKind.ApproveBusiness));
        Assert.Equal(BranchDecisionOutcome.Changed, await Decide(owner.Id, BranchDecisionKind.AcceptAsOwner));
        Assert.Equal(BranchDecisionOutcome.PrerequisiteMissing, await Decide(manager.Id, BranchDecisionKind.ApproveBusiness));
        await using var verification=Phase02SqlFixture.Context();
        await new BranchVerificationWriter(verification,new EphemeralDataProtectionProvider()).StoreAsync(owner.Id,branch.Id,
            "Synthetic Name", "0000000000", "0000000000", "IR000000000000000000000000", "synthetic-image-key");

        Assert.Equal(BranchDecisionOutcome.PrerequisiteMissing, await Decide(manager.Id, BranchDecisionKind.ApproveBusiness));
        var privateAssets = new FixturePrivateAssets(owner.Id, Guid.NewGuid(), Guid.NewGuid());
        await using var catalog = Phase02SqlFixture.Context();
        var documents = new BranchEvidenceWriter(catalog, clock, privateAssets);
        Assert.Equal(BranchEvidenceOutcome.Forbidden, await documents.StoreAsync(marketer.Id, branch.Id,
            BranchEvidenceKind.NationalCardPhoto, privateAssets.National));
        Assert.Equal(BranchEvidenceOutcome.NotPrivate, await documents.StoreAsync(owner.Id, branch.Id,
            BranchEvidenceKind.NationalCardPhoto, Guid.NewGuid()));
        Assert.Equal(BranchEvidenceOutcome.Saved, await documents.StoreAsync(owner.Id, branch.Id,
            BranchEvidenceKind.NationalCardPhoto, privateAssets.National));
        Assert.Equal(BranchDecisionOutcome.PrerequisiteMissing, await Decide(manager.Id, BranchDecisionKind.ApproveBusiness));
        Assert.Equal(BranchEvidenceOutcome.Saved, await documents.StoreAsync(owner.Id, branch.Id,
            BranchEvidenceKind.BusinessLicensePhoto, privateAssets.License));
        Assert.Null(await documents.ReadPrivateAsync(marketer.Id, branch.Id));
        Assert.Equal(2, (await documents.ReadPrivateAsync(manager.Id, branch.Id))!.Count);
        async Task SetLocation(decimal? latitude, decimal? longitude, ReviewState mapReview)
        {
            await using var update = Phase02SqlFixture.Context();
            var target = (await update.Branches.FindAsync(branch.Id))!;
            target.Latitude = latitude;
            target.Longitude = longitude;
            target.MapReview = mapReview;
            await update.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<DbUpdateException>(() => SetLocation(null, null, ReviewState.Accepted));
        await Assert.ThrowsAsync<DbUpdateException>(() => SetLocation(91m, 50.8m, ReviewState.Pending));
        await SetLocation(null, null, ReviewState.Pending);
        Assert.Equal(BranchDecisionOutcome.PrerequisiteMissing, await Decide(marketer.Id, BranchDecisionKind.ApproveMap));
        Assert.Equal(BranchDecisionOutcome.PrerequisiteMissing, await Decide(manager.Id, BranchDecisionKind.ApproveBusiness));
        Assert.Null(await new PublicBranchReader(query).FindAsync(branch.Id));
        await SetLocation(28.9m, 50.8m, ReviewState.Accepted);
        Assert.Equal(BranchDecisionOutcome.Changed, await Decide(manager.Id, BranchDecisionKind.ApproveBusiness));
        Assert.NotNull(await new PublicBranchReader(query).FindAsync(branch.Id));
        Assert.Equal(5, await query.Set<AuditRecord>().CountAsync(x=>x.TargetId==branch.Id));
    }



    [LocalDbFact]
    public async Task PrivateEvidenceStoreEncryptsOwnerAssetAndNeverReturnsItToAnOutsider()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var owner = (await seed.Users.FindAsync(data.Owner))!;
        owner.PhoneNumberConfirmed = true;
        await seed.SaveChangesAsync();
        var clock = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
        var keys = new EphemeralDataProtectionProvider();
        var root = Path.Combine(AppContext.BaseDirectory, "synthetic-private", Guid.NewGuid().ToString("N"));
        var publicRoot = Path.Combine(AppContext.BaseDirectory, "synthetic-web");
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j0XQAAAAASUVORK5CYII=");
        await using var storeContext = Phase02SqlFixture.Context();
        var store = new PrivateBranchAssetStore(storeContext, clock, keys, root, publicRoot);
        Assert.Null(await store.SaveAsync(data.Owner, BranchEvidenceKind.NationalCardPhoto, new MemoryStream([1, 2, 3])));
        var id = await store.SaveAsync(data.Owner, BranchEvidenceKind.NationalCardPhoto, new MemoryStream(png));
        Assert.NotNull(id);
        Assert.False(File.ReadAllBytes(Path.Combine(root, id.Value.ToString("N") + ".sealed")).SequenceEqual(png));
        await using var attach = Phase02SqlFixture.Context();
        var docs = new BranchEvidenceWriter(attach, clock, new PrivateBranchAssetStore(attach, clock, keys, root, publicRoot));
        Assert.Equal(BranchEvidenceOutcome.Saved, await docs.StoreAsync(data.Owner, data.Branch, BranchEvidenceKind.NationalCardPhoto, id.Value));
        Assert.Null(await store.OpenAsync(data.Other, data.Branch, id.Value));
        var read = await store.OpenAsync(data.Owner, data.Branch, id.Value);
        Assert.Equal("image/png", read!.Mime);
        Assert.Equal(png, read.Body);
        Assert.Throws<ArgumentException>(() => new PrivateBranchAssetStore(storeContext, clock, keys, publicRoot, publicRoot));
    }

    private sealed class FixturePrivateAssets(Guid expectedOwner, Guid national, Guid license) : IBranchEvidenceAssetCatalog
    {
        public Guid National => national;
        public Guid License => license;
        public Task<bool> IsVerifiedPrivateImageAsync(Guid owner, Guid asset, BranchEvidenceKind kind, CancellationToken ct) =>
            Task.FromResult(owner == expectedOwner && asset == (kind == BranchEvidenceKind.NationalCardPhoto ? national : license));
    }
}