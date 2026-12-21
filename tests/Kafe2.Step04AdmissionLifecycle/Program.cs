using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

if(!OperatingSystem.IsWindows())throw new InvalidOperationException("Isolated Windows LocalDB only.");
var name="Kafe2_Demo_"+Guid.NewGuid().ToString("N")[..12];
var conn=$@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;TrustServerCertificate=true";
var options=new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options;
await using var core=new KafeDbContext(options);
if(await core.Database.CanConnectAsync())throw new InvalidOperationException("Generated database already exists.");
var checks=0;
try{
    await core.Database.MigrateAsync();
    var cityA=new City {Id=Guid.NewGuid(),Name="Admission A"};
    var cityB=new City {Id=Guid.NewGuid(),Name="Admission B"};
    var owner=new KafeUser {Id=Guid.NewGuid(),PhoneNumber="+12025550180",PhoneNumberConfirmed=true};
    var managerA=new KafeUser {Id=Guid.NewGuid()};
    var managerB=new KafeUser {Id=Guid.NewGuid()};
    var business=new Business {Id=Guid.NewGuid(),OwnerId=owner.Id,Type=VenueType.Cafe};
    var a=Site(cityA,"Preview Admission Branch");
    var other=Site(cityB,"Preview Other Scope");
    var admission=new IdentityRole<Guid> {Id=Guid.NewGuid()};
    core.AddRange(cityA,cityB,owner,managerA,managerB,business,a,other,admission);
    if(!await core.Set<Permission>().AnyAsync(p=>p.Key=="Branch.Admission"))core.Add(new Permission {Key="Branch.Admission"});
    core.AddRange(new RolePermission{RoleId=admission.Id,PermissionKey="Branch.Admission"},
        new ScopedRoleAssignment {Id=Guid.NewGuid(),UserId=managerA.Id,RoleId=admission.Id,CityId=cityA.Id},
        new ScopedRoleAssignment {Id=Guid.NewGuid(),UserId=managerB.Id,RoleId=admission.Id,CityId=cityB.Id});
    await core.SaveChangesAsync();

    Need(await Read(a.Id)==(ReviewState.Pending,false),"pending not public");
    Need(await Decide(managerB.Id,a.Id,BranchDecisionKind.RejectBusiness)==BranchDecisionOutcome.Forbidden,"out-of-scope reject denied");
    Need(await Decide(managerA.Id,a.Id,BranchDecisionKind.RejectBusiness)==BranchDecisionOutcome.Changed &&
        await Read(a.Id)==(ReviewState.Rejected,false),"scoped rejection stored and not public");
    Need(await Decide(managerA.Id,a.Id,BranchDecisionKind.RejectBusiness)==BranchDecisionOutcome.Unchanged,"duplicate rejection idempotent");
    Need(await Decide(managerA.Id,a.Id,BranchDecisionKind.RequestCorrections)==BranchDecisionOutcome.Changed &&
        await Read(a.Id)==(ReviewState.NeedsChanges,false),"reopening for corrections remains private");
    Need(await Decide(managerA.Id,a.Id,BranchDecisionKind.ApproveBusiness)==BranchDecisionOutcome.PrerequisiteMissing &&
        await Read(a.Id)==(ReviewState.NeedsChanges,false),"incomplete correction does not publish or change state");

    await using(var verify=new KafeDbContext(options)){
        await new BranchVerificationWriter(verify,new EphemeralDataProtectionProvider()).StoreAsync(owner.Id,a.Id,
            "Synthetic Owner","0000000000","0000000000","IR000000000000000000000000","synthetic-image");
    }
    var catalog=new SyntheticEvidence(owner.Id,Guid.NewGuid(),Guid.NewGuid());
    await using(var attach=new KafeDbContext(options)){
        var writer=new BranchEvidenceWriter(attach,TimeProvider.System,catalog);
        Need(await writer.StoreAsync(owner.Id,a.Id,BranchEvidenceKind.NationalCardPhoto,catalog.National)==BranchEvidenceOutcome.Saved,
            "synthetic correction national evidence");
        Need(await writer.StoreAsync(owner.Id,a.Id,BranchEvidenceKind.BusinessLicensePhoto,catalog.License)==BranchEvidenceOutcome.Saved,
            "synthetic correction business evidence");
    }
    Need(await Decide(managerB.Id,a.Id,BranchDecisionKind.ApproveBusiness)==BranchDecisionOutcome.Forbidden,"out-of-scope approval still denied");
    Need(await Decide(managerA.Id,a.Id,BranchDecisionKind.ApproveBusiness)==BranchDecisionOutcome.Changed &&
        await Read(a.Id)==(ReviewState.Accepted,true),"after fixing existing prerequisites branch becomes visible on public reader");
    Need(await Decide(managerA.Id,a.Id,BranchDecisionKind.ApproveBusiness)==BranchDecisionOutcome.Unchanged,"repeat approval has no state change");
    Need(await Decide(managerB.Id,a.Id,BranchDecisionKind.RejectBusiness)==BranchDecisionOutcome.Forbidden &&
        await Read(a.Id)==(ReviewState.Accepted,true),"foreign manager cannot remove publication");
    Need(await Decide(managerA.Id,a.Id,BranchDecisionKind.RejectBusiness)==BranchDecisionOutcome.Changed &&
        await Read(a.Id)==(ReviewState.Rejected,false),"authorized rejection of previously approved branch hides it immediately");
    Need(await Read(other.Id)==(ReviewState.Pending,false),"other branch unchanged");
    await using(var log=new KafeDbContext(options)){
        var rows=await log.Set<AuditRecord>().AsNoTracking().Where(r=>r.TargetId==a.Id&&r.TargetKind=="Branch").ToListAsync();
        Need(rows.Count==4 && rows.All(r=>r.ActorId==managerA.Id) && rows.Count(r=>r.Action=="RejectBusiness")==2 &&
            rows.Count(r=>r.Action=="RequestCorrections")==1 && rows.Count(r=>r.Action=="ApproveBusiness")==1,
            "only four accepted state changes audited");
        Need(!await log.Set<AuditRecord>().AnyAsync(r=>r.TargetId==other.Id),"zero audit mutation on unrelated branch");
    }
    Console.WriteLine($"PASS 04-A service only: {checks} checks covering scoped reject, corrections, approval, public visibility and audit.");

    Branch Site(City city,string title)=>new(){Id=Guid.NewGuid(),Name=title,BusinessId=business.Id,CityId=city.Id,
        Latitude=28.9m,Longitude=50.8m,MapReview=ReviewState.Accepted,OwnerAcceptance=ReviewState.Accepted, BusinessReview=ReviewState.Pending};
    async Task<BranchDecisionOutcome> Decide(Guid actor,Guid branch,BranchDecisionKind action){
        await using var q=new KafeDbContext(options);
        return await new BranchAdmission(q,TimeProvider.System).DecideAsync(actor,branch,action);
    }
    async Task<(ReviewState,bool)> Read(Guid branch){
        await using var q=new KafeDbContext(options);
        return ((await q.Branches.AsNoTracking().SingleAsync(b=>b.Id==branch)).BusinessReview,
            await new PublicBranchReader(q).FindAsync(branch) is not null);
    }
    void Need(bool condition,string label){
        if(!condition)throw new InvalidOperationException(label);
        checks++;
    }
}
finally{await core.Database.EnsureDeletedAsync();Console.WriteLine("Only this run's generated LocalDB removed.");}

sealed class SyntheticEvidence(Guid owner,Guid national,Guid license):IBranchEvidenceAssetCatalog{
    internal Guid National=>national;
    internal Guid License=>license;
    public Task<bool> IsVerifiedPrivateImageAsync(Guid candidate,Guid asset,BranchEvidenceKind kind,CancellationToken ct)=>
        Task.FromResult(candidate==owner&&asset==(kind==BranchEvidenceKind.NationalCardPhoto?national:license));
}
