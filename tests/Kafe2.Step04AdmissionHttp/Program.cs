using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

if(!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariables().Keys.Cast<string>()
    .Any(k=>k.StartsWith("KAFE2_",StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("Run inside a fresh Windows process without KAFE2_* overrides.");
const string area="/ui13/organization/manager", reports=area+"/admission", offers=reports+"/offers", ratings=area+"/ratings/branches", refunds=area+"/no-show-refunds", disputes=area+"/invoice-disputes", map=area+"/map-readiness";
const string origin="https://localhost", managerCookie="__Host-kafe2-ui13-manager";
var name="Kafe2_Demo_"+Guid.NewGuid().ToString("N")[..12];
var conn=$@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;TrustServerCertificate=true";
await using var core=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options);
if(await core.Database.CanConnectAsync())throw new InvalidOperationException("Use only a fresh generated database.");
int checks=0;
try{
    var migrations=core.GetService<IMigrator>();
    const string beforeSuspension="20261216131500_AddCafeOwnerEnrollmentDrafts";
    await migrations.MigrateAsync(beforeSuspension);
    var dp=new EphemeralDataProtectionProvider(); var hasher=new PasswordHasher<KafeUser>();
    var cityA=new City {Id=Guid.NewGuid(),Name="Synthetic approval A"};
    var cityB=new City {Id=Guid.NewGuid(),Name="Synthetic approval B"};
    var ownerAccount=Fresh();
    var owner=new KafeUser {Id=ownerAccount.Id,PhoneNumber="+12025550180",PhoneNumberConfirmed=true,
        UserName=ownerAccount.Login,NormalizedUserName=ownerAccount.Login,TwoFactorEnabled=true,SecurityStamp=Guid.NewGuid().ToString("N")};
    owner.PasswordHash=hasher.HashPassword(owner,ownerAccount.Password);
    var a=Fresh();var b=Fresh();var marketer=Fresh();var browserA=Fresh();var browserB=Fresh();
    var business=new Business {Id=Guid.NewGuid(),OwnerId=owner.Id,Type=VenueType.Cafe};
    var first=new Branch {Id=Guid.NewGuid(),CityId=cityA.Id,BusinessId=business.Id,Name="Synthetic branch A",
        Latitude=28.9m,Longitude=50.8m,MapReview=ReviewState.Accepted,OwnerAcceptance=ReviewState.Accepted};
    var other=new Branch {Id=Guid.NewGuid(),CityId=cityB.Id,BusinessId=business.Id,Name="Synthetic branch B"};
    var emptyCity=new City {Id=Guid.NewGuid(),Name="Synthetic service area without branches"};
    core.AddRange(cityA,cityB,emptyCity,owner,business);
    foreach(var item in new[]{a,b,marketer,browserA,browserB}){
        var user=new KafeUser {Id=item.Id,UserName=item.Login,NormalizedUserName=item.Login,
            TwoFactorEnabled=true,SecurityStamp=Guid.NewGuid().ToString("N")};
        user.PasswordHash=hasher.HashPassword(user,item.Password);core.Add(user);
    }
    await core.SaveChangesAsync();
    foreach(var priorBranch in new[]{first,other}){
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.Branches(Id,BusinessId,CityId,Name,Address,Latitude,Longitude,BusinessReview,OwnerAcceptance,MapReview)
            VALUES ({priorBranch.Id},{priorBranch.BusinessId},{priorBranch.CityId},{priorBranch.Name},{priorBranch.Address},
                {priorBranch.Latitude},{priorBranch.Longitude},{(int)priorBranch.BusinessReview},{(int)priorBranch.OwnerAcceptance},{(int)priorBranch.MapReview})
            """);
    }
    await migrations.MigrateAsync();
    Need(await core.Branches.CountAsync(r=>!r.IsSuspended)==2 &&
        await core.Branches.AnyAsync(r=>r.Id==first.Id&&r.MapReview==ReviewState.Accepted),
        "migration preserves existing branches and prior approval state");
    foreach(var p in new[]{"Branch.Admission","Branch.RegisterMarketer","Content.Publish","Offers.Review","Ratings.Review",NoShowRefundWriter.Permission,InvoiceIssueWriter.ResolvePermission,"Branch.MapApprove","Commission.Configure","Reports.Branch"})
        if(!await core.Set<Permission>().AnyAsync(x=>x.Key==p))core.Add(new Permission {Key=p});
    Grants(a,cityA.Id,"Branch.Admission");Grants(b,cityB.Id,"Branch.Admission");
    Grants(browserA,cityA.Id,"Branch.Admission");Grants(browserB,cityA.Id,"Branch.Admission");
    Grants(browserA,null,"Content.Publish");Grants(browserB,null,"Content.Publish");
    foreach(var actor in new[]{a,browserA,browserB})Grants(actor,cityA.Id,"Offers.Review");
    foreach(var actor in new[]{a,browserA})Grants(actor,cityA.Id,"Ratings.Review");
    foreach(var actor in new[]{b,browserB})Grants(actor,cityB.Id,"Ratings.Review");
    foreach(var actor in new[]{a,browserA})Grants(actor,cityA.Id,NoShowRefundWriter.Permission);
    foreach(var actor in new[]{b,browserB})Grants(actor,cityB.Id,NoShowRefundWriter.Permission);
    foreach(var actor in new[]{a,browserA})Grants(actor,cityA.Id,InvoiceIssueWriter.ResolvePermission);
    Grants(a,cityA.Id,"Commission.Configure");Grants(a,cityA.Id,"Reports.Branch");Grants(browserA,cityA.Id,"Commission.Configure");
    Grants(a,cityA.Id,"Branch.MapApprove");Grants(browserA,cityA.Id,"Branch.MapApprove");
    // Second manager has a branch grant, not permission to read the entire city.
    foreach(var actor in new[]{b,browserB}){
        var role=new IdentityRole<Guid>{Id=Guid.NewGuid()};
        core.AddRange(role,new RolePermission{RoleId=role.Id,PermissionKey=InvoiceIssueWriter.ResolvePermission},
            new RolePermission{RoleId=role.Id,PermissionKey="Commission.Configure"},
            new RolePermission{RoleId=role.Id,PermissionKey="Branch.MapApprove"},
            new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=actor.Id,RoleId=role.Id,BranchId=other.Id});
    }
    var today=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran")).DateTime);
    BranchOffer Offer(Guid branch,ReviewState ownerState,ReviewState managerState,int discount,int begin,int end,DateTimeOffset? stop=null)
        =>new(){Id=Guid.NewGuid(), BranchId=branch, DraftedById=owner.Id, OwnerApproval=ownerState, ManagerApproval=managerState,
            DiscountBasisPoints=discount, FirstLocalDate=today.AddDays(begin), LastLocalDate=today.AddDays(end),
            StartsAtLocal=new TimeOnly(20,30), EndsAtLocal=new TimeOnly(1,30), QuotaPerWindow=3, StoppedUtc=stop};
    var pending=Offer(first.Id,ReviewState.Accepted,ReviewState.Pending,1545,0,2);
    var acceptedOffer=Offer(first.Id,ReviewState.Accepted,ReviewState.Accepted,1700,0,2);
    var expiredOffer=Offer(first.Id,ReviewState.Accepted,ReviewState.Pending,1900,-2,-1);
    core.AddRange(pending,Offer(first.Id,ReviewState.Pending,ReviewState.Pending,1500,0,2),
        Offer(first.Id,ReviewState.Rejected,ReviewState.Pending,1600,0,2),
        acceptedOffer,
        Offer(first.Id,ReviewState.Accepted,ReviewState.Rejected,1700,0,2),
        Offer(first.Id,ReviewState.Accepted,ReviewState.Pending,1800,0,2,DateTimeOffset.UtcNow),
        expiredOffer);
    var approvedOutside=Offer(other.Id,ReviewState.Accepted,ReviewState.Accepted,2500,0,2);
    var approvedExpired=Offer(first.Id,ReviewState.Accepted,ReviewState.Accepted,2200,-2,-2);
    var approvedStopped=Offer(first.Id,ReviewState.Accepted,ReviewState.Accepted,2100,0,2,DateTimeOffset.UtcNow);
    var overnightTail=Offer(first.Id,ReviewState.Accepted,ReviewState.Accepted,2200,-2,-1);
    core.AddRange(approvedOutside,approvedExpired,approvedStopped,overnightTail);
    var firstWindow = new DateTimeOffset(today.ToDateTime(new TimeOnly(21,0)), TimeSpan.FromMinutes(210));
    var stopSeat=new SeatResource { Id=Guid.NewGuid(), BranchId=first.Id, Label="Synthetic stop fixture", Seats=2, OnlineSeats=2, DefaultVisitMinutes=30 };
    var existingBooking=new Booking { Id=Guid.NewGuid(), BranchId=first.Id, SeatResourceId=stopSeat.Id, CustomerId=owner.Id, PartySize=2,
        StartsUtc=firstWindow, VisitEndsUtc=firstWindow.AddMinutes(30), BlocksUntilUtc=firstWindow.AddMinutes(30), State=BookingState.Confirmed };
    var stopSchedule=new CommissionSchedule { Id=Guid.NewGuid(), BranchId=first.Id, Revision=1, EffectiveFromUtc=firstWindow.AddDays(-1) };
    var existingPurchase=new Purchase { Id=Guid.NewGuid(), BookingId=existingBooking.Id, PayerId=owner.Id, BranchId=first.Id,
        OfferId=acceptedOffer.Id, CommissionScheduleId=stopSchedule.Id, NominalRial=1000, PayableRial=830, DiscountBasisPoints=1700,
        Kind=PurchaseKind.PrepaidCredit, PurchasedUtc=firstWindow.AddHours(-2) };
    var existingPayment=new PurchasePayment { Id=Guid.NewGuid(), PurchaseId=existingPurchase.Id, RequestedById=owner.Id, RequestKey=Guid.NewGuid(),
        NominalRial=1000, TotalRial=830, GatewayRial=830, State=PaymentState.Received };
    core.AddRange(stopSeat,existingBooking,stopSchedule,existingPurchase,existingPayment);
    var ratingSeat=new SeatResource { Id=Guid.NewGuid(), BranchId=other.Id, Label="Synthetic ratings fixture", Seats=2, OnlineSeats=2, DefaultVisitMinutes=30 };
    var ratingBooking=new Booking { Id=Guid.NewGuid(), BranchId=other.Id, SeatResourceId=ratingSeat.Id, CustomerId=owner.Id, PartySize=2,
        StartsUtc=firstWindow, VisitEndsUtc=firstWindow.AddMinutes(30), BlocksUntilUtc=firstWindow.AddMinutes(30), State=BookingState.Arrived };
    core.AddRange(ratingSeat,ratingBooking);
    void SeedRating(Booking booking,int stars,string comment)
    {
        var key=new EntryCredential{Id=Guid.NewGuid(),BookingId=booking.Id,Kind=EntryCredentialKind.Qr,
            SecretDigest="synthetic-rating-fixture-"+booking.Id.ToString("N"),ExpiresUtc=firstWindow.AddHours(1)};
        var visit=new Visit{Id=Guid.NewGuid(),BookingId=booking.Id,EntryCredentialId=key.Id,ArrivedUtc=firstWindow};
        core.AddRange(key,visit,new VisitRating{Id=Guid.NewGuid(),VisitId=visit.Id,SubmittedById=booking.CustomerId,Stars=stars,ManagerOnlyComment=comment});
    }
    const string ratingA="<b>Synthetic private A</b>", ratingB="<i>Synthetic private B</i>";
    SeedRating(existingBooking,4,ratingA);SeedRating(ratingBooking,2,ratingB);
    var refundSchedule=new CommissionSchedule { Id=Guid.NewGuid(), BranchId=other.Id, Revision=1, EffectiveFromUtc=firstWindow.AddDays(-1) };
    var refundedPurchase=new Purchase { Id=Guid.NewGuid(), BookingId=ratingBooking.Id, PayerId=owner.Id, BranchId=other.Id,
        OfferId=approvedOutside.Id, CommissionScheduleId=refundSchedule.Id, NominalRial=1000, PayableRial=750, DiscountBasisPoints=2500,
        Kind=PurchaseKind.PrepaidCredit, PurchasedUtc=firstWindow.AddHours(-2) };
    var caseA=new PurchaseCase{Id=Guid.NewGuid(),PurchaseId=existingPurchase.Id,RequestedById=owner.Id,
        Kind=CaseKind.NoShowRefund,State=ReviewState.Pending,OpenedUtc=firstWindow,PrivateReason="Synthetic secret A"};
    var caseB=new PurchaseCase{Id=Guid.NewGuid(),PurchaseId=refundedPurchase.Id,RequestedById=owner.Id,DecidedById=b.Id,
        Kind=CaseKind.NoShowRefund,State=ReviewState.Accepted,OpenedUtc=firstWindow,ResolvedUtc=firstWindow.AddHours(1),PrivateReason="Synthetic secret B"};
    var unrelated=new PurchaseCase{Id=Guid.NewGuid(),PurchaseId=existingPurchase.Id,RequestedById=owner.Id,
        Kind=CaseKind.Cancellation,State=ReviewState.Pending,OpenedUtc=firstWindow,PrivateReason="Synthetic ordinary cancellation"};
    core.AddRange(refundSchedule,refundedPurchase,caseA,caseB,unrelated);
    PurchaseInvoice AddInvoice(Purchase purchase,int revision,InvoiceState status)
    {
        var row=new PurchaseInvoice { Id=Guid.NewGuid(),PurchaseId=purchase.Id,IssuedById=owner.Id,Revision=revision,
            State=status,NominalRial=purchase.NominalRial,IssuedUtc=firstWindow,AutoAcceptAtUtc=firstWindow.AddHours(12) };
        core.Add(row);return row;
    }
    PurchaseCase AddDispute(PurchaseInvoice invoice,ReviewState state,int mins)
    {
        var row=new PurchaseCase { Id=Guid.NewGuid(),PurchaseId=invoice.PurchaseId,InvoiceId=invoice.Id,RequestedById=owner.Id,
            Kind=CaseKind.Dispute,State=state,OpenedUtc=firstWindow.AddMinutes(mins),PrivateReason="Synthetic private dispute",
            ResolvedUtc=state==ReviewState.Pending?null:firstWindow.AddHours(1),DecidedById=state==ReviewState.Pending?null:a.Id };
        core.Add(row);return row;
    }
    var tierNow=DateTimeOffset.UtcNow;
    stopSchedule.EffectiveUntilUtc=tierNow.AddHours(-2);
    var configured=new CommissionSchedule{Id=Guid.NewGuid(),BranchId=first.Id,Revision=2,EffectiveFromUtc=tierNow.AddHours(-2)};
    var future=new CommissionSchedule{Id=Guid.NewGuid(),BranchId=first.Id,Revision=3,EffectiveFromUtc=tierNow.AddDays(1)};
    refundSchedule.EffectiveFromUtc=tierNow.AddDays(1);
    core.AddRange(configured,future,new CommissionTier{Id=Guid.NewGuid(),ScheduleId=configured.Id,
        MinimumRialInclusive=0,MaximumRialInclusive=12345678901234567L,RateBasisPoints=875},
        new CommissionTier{Id=Guid.NewGuid(),ScheduleId=configured.Id,MinimumRialInclusive=12345678901234568L,RateBasisPoints=0});
    var olderA=AddInvoice(existingPurchase,1,InvoiceState.Superseded);
    var currentA=AddInvoice(existingPurchase,2,InvoiceState.Disputed);
    var olderB=AddInvoice(refundedPurchase,1,InvoiceState.Superseded);
    var currentB=AddInvoice(refundedPurchase,2,InvoiceState.Issued);
    var currentDispute=AddDispute(currentA,ReviewState.Pending,0);
    var anomalousDispute=AddDispute(olderA,ReviewState.Pending,-10);
    var historyDispute=AddDispute(olderB,ReviewState.Accepted,10);
    var rejectedHistory=AddDispute(olderB,ReviewState.Rejected,-20);
    var foreignOffers=Enumerable.Range(0,101).Select(_=>Offer(other.Id,ReviewState.Accepted,ReviewState.Pending,2000,-1,0)).ToArray();
    core.AddRange(foreignOffers);
    Grants(marketer,cityA.Id,"Branch.RegisterMarketer");await core.SaveChangesAsync();
    foreach(var item in new[]{a,b,marketer,ownerAccount,browserA,browserB}){
        var secret=OrganizationSessions.ProtectProvisionedSecret(dp,item.Id,item.Secret);
        await core.Database.ExecuteSqlInterpolatedAsync($"""
          INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
          VALUES ({item.Id},{secret},-1,0)
          """);
    }

    await using var app=new IntegratedFactory(conn,dp);

    using var anon=Client();using var ma=Client();using var mb=Client();using var mk=Client();using var op=Client();
    Need((await anon.GetStringAsync("/admin/login")).Contains("id=\"portal-form\""),"active ordinary manager login entry");
    Need((await anon.GetAsync(reports)).StatusCode==HttpStatusCode.Unauthorized &&
        (await anon.GetAsync(reports+"/access")).StatusCode==HttpStatusCode.Unauthorized,"guest denied queue and navigation access");
    // The isolated browser profile uses this exact route gate before static files.
    var routeGate=typeof(GoogleMapMarketGate).Assembly.GetType("Kafe2.Web.Ui13OrganizationPortal",throwOnError:true)!
        .GetMethod("IsBrowserRoute",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
    bool InProof(string path)=>(bool)routeGate.Invoke(null,new object[]{new Microsoft.AspNetCore.Http.PathString(path)})!;
    Need(InProof("/ui13-manager-admission.js") && InProof("/ui13-manager-appearance.js") &&
         InProof("/ui13-manager-ratings.js") && !InProof("/ui13-manager-ratings.js.bak") &&
         InProof("/ui13-manager-no-show-refunds.js") && !InProof("/ui13-manager-no-show-refunds.js.bak") &&
         InProof("/ui13-manager-invoice-disputes.js") && !InProof("/ui13-manager-invoice-disputes.js.bak") &&
         InProof("/ui13-manager-map-readiness.js") && !InProof("/ui13-manager-map-readiness.js.bak") &&
         !InProof("/ui13-organization.html") && !InProof("/ops.html") && !InProof("/ui13-manager-admission.js.bak"),
         "guarded browser profile serves only exact manager module paths");
    await Sign(ma,area,a,managerCookie);await Sign(mb,area,b,managerCookie);
    await Sign(mk,"/ui13/organization/marketer",marketer,"__Host-kafe2-ui13-marketer");
    await Sign(op,"/ui13/organization/owner",ownerAccount,"__Host-kafe2-ui13-owner");
    const string marketerOps="/ui13/organization/marketer/operations";
    Need((await mk.GetAsync(reports)).StatusCode==HttpStatusCode.Unauthorized &&
        (await op.GetAsync(reports)).StatusCode==HttpStatusCode.Unauthorized,"other roles denied admission");
    Need((await mk.GetAsync(reports+"/access")).StatusCode==HttpStatusCode.Unauthorized &&
        (await op.GetAsync(reports+"/access")).StatusCode==HttpStatusCode.Unauthorized,"other roles denied navigation access");
    using var navigation=await ma.GetAsync(reports+"/access");
    Need(navigation.StatusCode==HttpStatusCode.NoContent && navigation.Headers.CacheControl is {NoStore:true,Private:true},
        "only authorized manager receives navigation access, with no-store");
    Need((await anon.GetAsync(offers+"/access")).StatusCode==HttpStatusCode.Unauthorized &&
        (await mk.GetAsync(offers)).StatusCode==HttpStatusCode.Unauthorized &&
        (await op.GetAsync(offers)).StatusCode==HttpStatusCode.Unauthorized,"guest, marketer, owner denied offer review");
    Need((await mb.GetAsync(offers+"/access")).StatusCode==HttpStatusCode.Forbidden &&
        (await mb.GetAsync(offers)).StatusCode==HttpStatusCode.Forbidden,"admission is not a substitute for offer review permission");
    var offerAccess=await ma.GetAsync(offers+"/access");
    Need(offerAccess.StatusCode==HttpStatusCode.NoContent && offerAccess.Headers.CacheControl is {NoStore:true,Private:true},
        "offer menu grant is independently scoped and non-cacheable");
    using var offerList=await ma.GetAsync(offers);
    Need(offerList.StatusCode==HttpStatusCode.OK && offerList.Headers.CacheControl is {NoStore:true,Private:true},"read-only offer queue is non-cacheable");
    var offerPayload=await offerList.Content.ReadFromJsonAsync<JsonElement>();
    var offerRows=offerPayload.GetProperty("offers").EnumerateArray().ToArray();
    Need(!offerPayload.GetProperty("truncated").GetBoolean() && offerRows.Length==1 &&
         offerRows[0].GetProperty("branchName").GetString()==first.Name && offerRows[0].GetProperty("discountBasisPoints").GetInt32()==1545 &&
         offerRows[0].GetProperty("quotaPerWindow").GetInt32()==3 &&
         offerRows[0].GetProperty("lastLocalDate").GetString()==pending.LastLocalDate.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
         "offer queue filters owned acceptance, pending manager, active dates, stopped, and unauthorized branches before the 100 cap");
    Need(offerRows[0].EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(
         new[]{"branchBusinessReview","branchName","branchSuspended","discountBasisPoints","endsAtLocal","firstLocalDate","id","lastLocalDate","quotaPerWindow","startsAtLocal","version"}),
         "offer queue exposes only render fields, opaque offer identifier and revision, no author or other internal fields");
    var postOffer=await ma.PostAsync(offers,JsonContent.Create(new{decision="approve"}));
    Need(postOffer.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound &&
        await core.Set<BranchOffer>().AsNoTracking().AnyAsync(o=>o.Id==pending.Id&&o.ManagerApproval==ReviewState.Pending),
        "queue collection cannot mutate an offer without an explicit row action");
    var revision=offerRows[0].GetProperty("version").GetString();
    var rejectPath=offers+"/"+pending.Id.ToString("D")+"/reject";
    async Task<HttpStatusCode> Reject(HttpClient client,string path,string? version,bool confirm)
    {
        using var rejected=await client.PostAsJsonAsync(path,new{expectedVersion=version,confirm});
        return rejected.StatusCode;
    }
    Need(await Reject(ma,rejectPath,revision,false)==HttpStatusCode.BadRequest &&
        await Reject(ma,rejectPath,"invalid",true)==HttpStatusCode.BadRequest,"offer rejection requires confirmation and canonical revision");
    using(var otherOrigin = new HttpRequestMessage(HttpMethod.Post,rejectPath)){
        otherOrigin.Headers.TryAddWithoutValidation("Origin","https://unrelated.invalid");
        otherOrigin.Content=JsonContent.Create(new{expectedVersion=revision,confirm=true});
        Need((await ma.SendAsync(otherOrigin)).StatusCode==HttpStatusCode.Forbidden,"offer rejection checks same request origin");
    }
    async Task AssertRatingScope(HttpClient manager, Guid allowedId, Guid foreignId, string text, int stars)
    {
        using var country=await manager.GetAsync(ratings);
        var scoped=(await country.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("branches").EnumerateArray().ToArray();
        Need(country.StatusCode==HttpStatusCode.OK && country.Headers.CacheControl is {NoStore:true,Private:true} &&
            scoped.Length==1 && scoped[0].GetProperty("id").GetGuid()==allowedId && scoped[0].EnumerateObject().Count()==2,
            "private rating branch directory is scoped and contains no customer details");
        using var record=await manager.GetAsync(ratings+"/"+allowedId);
        var view=(await record.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ratings").EnumerateArray().Single();
        Need(record.StatusCode==HttpStatusCode.OK && record.Headers.CacheControl is {NoStore:true,Private:true} &&
            view.GetProperty("comment").GetString()==text && view.GetProperty("stars").GetInt32()==stars &&
            view.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(new[]{"comment","stars"}),
            "only scoped stars and exact comment returned, no rating/customer/visit identifiers");
        Need((await manager.GetAsync(ratings+"/"+foreignId)).StatusCode==HttpStatusCode.NotFound &&
             (await manager.GetAsync(ratings+"/"+Guid.NewGuid())).StatusCode==HttpStatusCode.NotFound,
             "outside and nonexistent rating branch cannot be distinguished");
    }
    await AssertRatingScope(ma,first.Id,other.Id,ratingA,4);
    await AssertRatingScope(mb,other.Id,first.Id,ratingB,2);
    Need((await anon.GetAsync(ratings)).StatusCode==HttpStatusCode.Unauthorized &&
        (await mk.GetAsync(ratings+"/"+first.Id)).StatusCode==HttpStatusCode.Unauthorized &&
        (await op.GetAsync(ratings+"/"+first.Id)).StatusCode==HttpStatusCode.Unauthorized,
        "public, marketer and cafe owner cannot read private comments");
    {
        using var matched=await ma.GetAsync(ratings+"/"+first.Id+"?stars=4");
        var one=(await matched.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ratings").EnumerateArray().Single();
        Need(matched.StatusCode==HttpStatusCode.OK && matched.Headers.CacheControl is {NoStore:true,Private:true} &&
            one.GetProperty("stars").GetInt32()==4 && one.GetProperty("comment").GetString()==ratingA,
            "private star filter exposes only the selected evaluation and remains no-store");
        var none=await ma.GetFromJsonAsync<JsonElement>(ratings+"/"+first.Id+"?stars=2");
        Need(none.GetProperty("ratings").GetArrayLength()==0,"no data from another branch at requested rating level");
        foreach(var query in new[]{"?stars=0","?stars=6","?stars=04","?stars=1&stars=2","?branchId=override"})
            Need((await ma.GetAsync(ratings+"/"+first.Id+query)).StatusCode==HttpStatusCode.BadRequest,"strict private star filter");
        Need((await ma.GetAsync(ratings+"/"+other.Id+"?stars=2")).StatusCode==HttpStatusCode.NotFound &&
            (await ma.GetAsync(ratings+"/"+other.Id+"?stars=0")).StatusCode==HttpStatusCode.NotFound,
            "star query cannot broaden access or reveal foreign branch through error code");
        Console.WriteLine("PASS manager rating exact stars, private branch scope and input bounds");
    }
    async Task AssertRefunds(HttpClient manager, Branch branch, PurchaseCase expected)
    {
        using var access=await manager.GetAsync(refunds+"/access");
        using var queue=await manager.GetAsync(refunds);
        var latest=(await queue.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("cases").EnumerateArray().Single();
        Need(access.StatusCode==HttpStatusCode.NoContent && access.Headers.CacheControl is {NoStore:true,Private:true} &&
             queue.StatusCode==HttpStatusCode.OK && queue.Headers.CacheControl is {NoStore:true,Private:true} &&
             latest.GetProperty("branchName").GetString()==branch.Name && latest.GetProperty("state").GetInt32()==(int)expected.State,
             "only this manager's no-show refund case is returned, not other branches or ordinary cancellation");
        Need(latest.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(new[]{"branchName","openedUtc","resolvedUtc","state"}),
             "no-show queue hides financial amounts and all actor, order and case identifiers or private text");
    }
    await AssertRefunds(ma,first,caseA);
    await AssertRefunds(mb,other,caseB);
    Need((await anon.GetAsync(refunds)).StatusCode==HttpStatusCode.Unauthorized &&
        (await mk.GetAsync(refunds+"/access")).StatusCode==HttpStatusCode.Unauthorized &&
        (await op.GetAsync(refunds)).StatusCode==HttpStatusCode.Unauthorized,
        "queue requires bound manager session, not a marketer or owner");
    Need((await ma.GetAsync(refunds+"?branchId="+other.Id)).StatusCode==HttpStatusCode.BadRequest &&
        (await ma.PostAsync(refunds,JsonContent.Create(new{caseId=caseA.Id,approve=true}))).StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound &&
        await core.Set<PurchaseCase>().AsNoTracking().AnyAsync(x=>x.Id==caseA.Id&&x.State==ReviewState.Pending),
        "queue does not accept scope overrides or financial mutations");
    {
        var tehran = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
        var local = new System.Globalization.PersianCalendar().ToDateTime(1404,2,3,0,0,0,0);
        var firstUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local,tehran));
        var lastUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local.AddDays(1),tehran));
        var dates = new[]{firstUtc.AddMinutes(-1),firstUtc,lastUtc.AddMinutes(-1),lastUtc}.Select(when => new PurchaseCase
        {
            Id=Guid.NewGuid(),PurchaseId=existingPurchase.Id,RequestedById=owner.Id,Kind=CaseKind.NoShowRefund,
            State=ReviewState.Pending,OpenedUtc=when,PrivateReason="Synthetic dates; not returned"
        }).ToArray();
        core.AddRange(dates);await core.SaveChangesAsync();
        try
        {
            var suffix="?status=pending&q=branch%20A&from="+Uri.EscapeDataString("۱۴۰۴/۰۲/۰۳")+"&through="+Uri.EscapeDataString("١٤٠٤/٠٢/٠٣");
            using var included=await ma.GetAsync(refunds+suffix);
            var results=await included.Content.ReadFromJsonAsync<JsonElement>();
            Need(included.StatusCode==HttpStatusCode.OK && !results.GetProperty("truncated").GetBoolean() &&
                results.GetProperty("cases").EnumerateArray().Select(c=>c.GetProperty("openedUtc").GetDateTimeOffset())
                    .SequenceEqual(new[]{lastUtc.AddMinutes(-1),firstUtc}),"no-show date uses inclusive Tehran start and exclusive next midnight");
            using var excluded=await mb.GetAsync(refunds+suffix);
            Need(excluded.StatusCode==HttpStatusCode.OK && (await excluded.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("cases").GetArrayLength()==0,"no-show date and branch cannot widen access");
            foreach(var bad in new[]{"?from=1404/02/03","?from=1404/12/30&through=1404/12/30",
                "?from=1404/02/03&through=1404/02/02","?from=1404/02/03&from=1404/02/04&through=1404/02/05"})
                Need((await ma.GetAsync(refunds+bad)).StatusCode==HttpStatusCode.BadRequest,"strict no-show date contract");
        }
        finally { core.RemoveRange(dates);await core.SaveChangesAsync(); }
        Console.WriteLine("PASS manager no-show Persian date filter, exact midnight and branch scope");
    }
    var queueFixtures=Enumerable.Range(1,100).Select(i=>new PurchaseCase
    {
        Id=Guid.NewGuid(),PurchaseId=existingPurchase.Id,RequestedById=owner.Id,Kind=CaseKind.NoShowRefund,
        State=ReviewState.Pending,OpenedUtc=firstWindow.AddMinutes(i),PrivateReason="Synthetic fixture; never returned"
    }).ToList();
    queueFixtures.Add(new PurchaseCase{Id=Guid.NewGuid(),PurchaseId=existingPurchase.Id,RequestedById=owner.Id,
        Kind=CaseKind.NoShowRefund,State=ReviewState.Rejected,OpenedUtc=firstWindow.AddDays(-1),
        DecidedById=a.Id,ResolvedUtc=firstWindow,PrivateReason="Synthetic resolved detail"});
    core.AddRange(queueFixtures);await core.SaveChangesAsync();
    try
    {
        async Task<JsonElement> ListRefunds(HttpClient manager,string suffix)
        {
            using var response=await manager.GetAsync(refunds+suffix);
            Need(response.StatusCode==HttpStatusCode.OK && response.Headers.CacheControl is {NoStore:true,Private:true},
                "filtered status-only queue remains private");
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var cappedRefunds=await ListRefunds(ma,"");
        var pendingCases=await ListRefunds(ma,"?status=pending&q=branch%20A");
        var found=await ListRefunds(ma,"?status=rejected&q=%20branch%20A%20");
        var acceptedCases=await ListRefunds(mb,"?status=accepted&q=Synthetic%20branch");
        Need(cappedRefunds.GetProperty("truncated").GetBoolean()&&cappedRefunds.GetProperty("cases").GetArrayLength()==100&&
             cappedRefunds.GetProperty("cases").EnumerateArray().All(x=>x.GetProperty("state").GetInt32()==0)&&
             pendingCases.GetProperty("truncated").GetBoolean()&&pendingCases.GetProperty("cases").GetArrayLength()==100,
             "100 cap after scope and filter; pending always ahead of closed");
        var rejected=found.GetProperty("cases").EnumerateArray().Single();
        Need(!found.GetProperty("truncated").GetBoolean()&&rejected.GetProperty("state").GetInt32()==2&&
             rejected.GetProperty("branchName").GetString()==first.Name&&
             rejected.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal)
                 .SequenceEqual(new[]{"branchName","openedUtc","resolvedUtc","state"})&&
             acceptedCases.GetProperty("cases").EnumerateArray().Single().GetProperty("branchName").GetString()==other.Name,
             "all three status tokens tested; older closed case is searchable beyond the default cap");
        foreach(var suffix in new[]{"?status=accepted&q=Synthetic","?q=branch%20B","?q=%25","?q=Not%20registered"})
        {
            var empty=await ListRefunds(ma,suffix);
            Need(!empty.GetProperty("truncated").GetBoolean()&&empty.GetProperty("cases").GetArrayLength()==0,
                "no hidden branch signal, no wildcard matching");
        }
        foreach(var suffix in new[]{"?status=resolved","?status=Pending","?status=pending&status=accepted","?status=",
            "?q=x&other=y","?q=x&q=y","?q=%20","?q=%00","?q="+new string('x',81),"/access?q=x"})
            Need((await ma.GetAsync(refunds+suffix)).StatusCode==HttpStatusCode.BadRequest,"reject malformed no-show selector");
    }
    finally{core.RemoveRange(queueFixtures);await core.SaveChangesAsync();}
    async Task<JsonElement> ReadTiers(HttpClient manager, Guid branch)
    {
        using var r=await manager.GetAsync(area+"/commission-tiers/"+branch);
        Need(r.IsSuccessStatusCode && r.Headers.CacheControl is {NoStore:true,Private:true},"ordinary commission detail is private");
        var data=await r.Content.ReadFromJsonAsync<JsonElement>();
        Need(data.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(
            new[]{"asOfUtc","bands","branchId","branchName","status"}) && data.GetProperty("branchId").GetGuid()==branch,
            "exact requested scoped branch echo, no commission IDs, actual amounts or beneficiary");
        return data;
    }
    var tierPath=area+"/commission-tiers";
    Branch[] searchRows=[];
    async Task SeedCommissionSearch()
    {
        searchRows=Enumerable.Range(1,101).Select(i=>new Branch{Id=Guid.NewGuid(),CityId=cityA.Id,BusinessId=business.Id,
            Name=$"ZZ Commission {i:D3}"+(i==101?" Target":"")}).Append(new Branch{Id=Guid.NewGuid(),CityId=cityB.Id,
            BusinessId=business.Id,Name="ZZ Commission 101 Target Outside"}).ToArray();
        core.AddRange(searchRows);await core.SaveChangesAsync();
    }
    async Task ClearCommissionSearch()
    {
        core.RemoveRange(searchRows);await core.SaveChangesAsync();searchRows=[];
    }
    var aTiers=await ma.GetFromJsonAsync<JsonElement>(tierPath);
    var bTiers=await mb.GetFromJsonAsync<JsonElement>(tierPath);
    Need(aTiers.GetProperty("branches").EnumerateArray().Single().GetProperty("id").GetGuid()==first.Id &&
        bTiers.GetProperty("branches").EnumerateArray().Single().GetProperty("id").GetGuid()==other.Id,
        "commission index uses live city or exact branch and never another branch");
    await SeedCommissionSearch();
    try {
        var limited=await ma.GetFromJsonAsync<JsonElement>(tierPath);
        var matches=await ma.GetFromJsonAsync<JsonElement>(tierPath+"?q=101%20Target");
        var nothing=await ma.GetFromJsonAsync<JsonElement>(tierPath+"?q=Outside");
        var exactBranchNothing=await mb.GetFromJsonAsync<JsonElement>(tierPath+"?q=101%20Target");
        var literal=await ma.GetFromJsonAsync<JsonElement>(tierPath+"?q=%25");
        Need(limited.GetProperty("truncated").GetBoolean()&&limited.GetProperty("branches").GetArrayLength()==100&&
             !limited.GetProperty("branches").EnumerateArray().Any(b=>b.GetProperty("id").GetGuid()==searchRows[^2].Id)&&
             !matches.GetProperty("truncated").GetBoolean()&&matches.GetProperty("branches").EnumerateArray().Single()
                .GetProperty("id").GetGuid()==searchRows[^2].Id&&nothing.GetProperty("branches").GetArrayLength()==0&&
             !nothing.GetProperty("truncated").GetBoolean()&&exactBranchNothing.GetProperty("branches").GetArrayLength()==0&&
             literal.GetProperty("branches").GetArrayLength()==0,"commission search scoped before 100-cap, no outside match or wildcard behavior");
        foreach(var query in new[]{"?unknown=x","?q=x&other=y","?q=x&q=y","?q=%20","?q=%00","?q="+new string('x',81)})
            Need((await ma.GetAsync(tierPath+query)).StatusCode==HttpStatusCode.BadRequest,"invalid commission selector query "+query);
        await AssertTierState(ma,searchRows[^2].Id,"unconfigured");
    }finally{await ClearCommissionSearch();}
    var currentTiers=await ReadTiers(ma,first.Id);
    Need(currentTiers.GetProperty("status").GetString()=="configured" &&
         currentTiers.GetProperty("bands")[0].GetProperty("maximumRialInclusive").GetString()=="12345678901234567" &&
         currentTiers.GetProperty("bands")[0].GetProperty("rateBasisPoints").GetInt32()==875 &&
         currentTiers.GetProperty("bands")[1].GetProperty("maximumRialInclusive").ValueKind==JsonValueKind.Null &&
         currentTiers.GetProperty("bands")[1].GetProperty("rateBasisPoints").GetInt32()==0 &&
         currentTiers.GetProperty("bands").EnumerateArray().All(
            row=>row.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(
                new[]{"maximumRialInclusive","minimumRialInclusive","rateBasisPoints"})),
         "currently effective lower revision, exact inclusive integer bounds and deliberately zero final rate");
    async Task AssertTierState(HttpClient manager,Guid branch,string expected)
    {
        var state=await ReadTiers(manager,branch);
        Need(state.GetProperty("status").GetString()==expected && state.GetProperty("bands").ValueKind==JsonValueKind.Null,
            "No fabricated rate for "+expected);
    }
    await AssertTierState(mb,other.Id,"unconfigured");
    var overlap=new CommissionSchedule{Id=Guid.NewGuid(),BranchId=first.Id,Revision=8,EffectiveFromUtc=tierNow.AddMinutes(-60)};
    core.Add(overlap);await core.SaveChangesAsync();
    try { await AssertTierState(ma,first.Id,"conflict"); } finally { core.Remove(overlap);await core.SaveChangesAsync(); }
    var invalid=new CommissionSchedule{Id=Guid.NewGuid(),BranchId=other.Id,Revision=8,EffectiveFromUtc=tierNow.AddMinutes(-60)};
    core.Add(invalid);await core.SaveChangesAsync();
    try { await AssertTierState(mb,other.Id,"invalid"); } finally { core.Remove(invalid);await core.SaveChangesAsync(); }
    using var knownDenied=await ma.GetAsync(tierPath+"/"+other.Id);
    using var unknownDenied=await ma.GetAsync(tierPath+"/"+Guid.NewGuid());
    Need(knownDenied.StatusCode==HttpStatusCode.NotFound && unknownDenied.StatusCode==HttpStatusCode.NotFound &&
         await knownDenied.Content.ReadAsStringAsync()==await unknownDenied.Content.ReadAsStringAsync() &&
         (await anon.GetAsync(tierPath)).StatusCode==HttpStatusCode.Unauthorized &&
         (await mk.GetAsync(tierPath)).StatusCode==HttpStatusCode.Unauthorized &&
         (await op.GetAsync(tierPath)).StatusCode==HttpStatusCode.Unauthorized &&
         (await ma.GetAsync(tierPath+"/"+first.Id+"?date=other")).StatusCode==HttpStatusCode.BadRequest &&
         (await ma.PostAsync(tierPath,JsonContent.Create(new{branch=first.Id}))).StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound,
         "manager session, bounded read, no write, non-disclosing scope");
    var commissionRoles=await core.Set<ScopedRoleAssignment>().Where(x=>x.UserId==a.Id &&
        core.Set<RolePermission>().Any(p=>p.RoleId==x.RoleId&&p.PermissionKey=="Commission.Configure")).ToArrayAsync();
    Need(commissionRoles.Length==1,"one independent commission grant in test");
    core.RemoveRange(commissionRoles);await core.SaveChangesAsync();
    try {
        Need((await ma.GetAsync(tierPath)).StatusCode==HttpStatusCode.Forbidden &&
            (await ma.GetAsync(tierPath+"?q=Synthetic")).StatusCode==HttpStatusCode.Forbidden &&
            (await ma.GetAsync(tierPath+"/"+first.Id)).StatusCode==HttpStatusCode.Forbidden,
            "live revocation removes index/detail despite independent manager and Reports.Branch scope");
    }finally{core.AddRange(commissionRoles);await core.SaveChangesAsync();}
    Console.WriteLine("PASS manager commission: exact active, optional absent/overlap/invalid, bounded safe fields, isolation and live revocation");
    async Task AssertDisputes(HttpClient manager, Branch branch, params (PurchaseCase Case,string Status)[] expected)
    {
        using var access=await manager.GetAsync(disputes+"/access");
        using var result=await manager.GetAsync(disputes);
        var payload=await result.Content.ReadFromJsonAsync<JsonElement>();
        var rows=payload.GetProperty("cases").EnumerateArray().ToArray();
        Need(access.StatusCode==HttpStatusCode.NoContent && access.Headers.CacheControl is {NoStore:true,Private:true} &&
             result.StatusCode==HttpStatusCode.OK && result.Headers.CacheControl is {NoStore:true,Private:true} &&
             !payload.GetProperty("truncated").GetBoolean() && rows.Length==expected.Length &&
             rows.Select(x=>x.GetProperty("status").GetString()).SequenceEqual(expected.Select(x=>x.Status)) &&
             rows.All(x=>x.GetProperty("branchName").GetString()==branch.Name),
             "disputes are branch-scoped and keep honest pending/current, anomalous and historical outcomes");
        Need(rows.Zip(expected).All(pair=>
                pair.First.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(
                    new[]{"branchName","openedUtc","resolvedUtc","status"}) &&
                pair.First.GetProperty("openedUtc").GetDateTimeOffset()==pair.Second.Case.OpenedUtc &&
                (pair.First.GetProperty("resolvedUtc").ValueKind==JsonValueKind.Null?(DateTimeOffset?)null:
                    pair.First.GetProperty("resolvedUtc").GetDateTimeOffset())==pair.Second.Case.ResolvedUtc),
             "only case status, branch name and exact timestamps, no amount, ID or private notes");
    }
    var jobsBefore=await core.Set<ScheduledJob>().CountAsync();
    var moneyBefore=await core.Set<LedgerDocument>().CountAsync();
    var outboxBefore=await core.Set<OutboxEvent>().CountAsync();
    await AssertDisputes(ma,first,(currentDispute,"pending"),(anomalousDispute,"needsReview"));
    await AssertDisputes(mb,other,(historyDispute,"resolved"),(rejectedHistory,"rejected"));
    Need((await anon.GetAsync(disputes)).StatusCode==HttpStatusCode.Unauthorized &&
        (await mk.GetAsync(disputes+"/access")).StatusCode==HttpStatusCode.Unauthorized &&
        (await op.GetAsync(disputes)).StatusCode==HttpStatusCode.Unauthorized,
        "queue requires ordinary Manager session and cannot leak to owner, marketer, or guest");
    Need((await ma.GetAsync(disputes+"?branchId="+other.Id)).StatusCode==HttpStatusCode.BadRequest &&
        (await ma.GetAsync(disputes+"/access?city=foreign")).StatusCode==HttpStatusCode.BadRequest,
        "unsupported external scope filters rejected on both GET routes");
    foreach(var (token,expectedCount) in new[]{("pending",1),("needsReview",1),("resolved",0),("rejected",0),("unknown",0)})
    {
        using var filtered=await ma.GetAsync(disputes+"?status="+token);
        var visible=(await filtered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("cases").EnumerateArray().ToArray();
        Need(filtered.StatusCode==HttpStatusCode.OK && visible.Length==expectedCount &&
             visible.All(x=>x.GetProperty("branchName").GetString()==first.Name && x.GetProperty("status").GetString()==token),
             "Filter uses the displayed effective status and excludes other branches");
    }
    foreach(var query in new[]{"?status=", "?status=Pending", "?status=pending&status=resolved", "?status=resolved&branchId="+other.Id})
        Need((await ma.GetAsync(disputes+query)).StatusCode==HttpStatusCode.BadRequest,"Malformed, duplicate or unsupported status filters are rejected");
    async Task<JsonElement> DisputeSearch(string search, string? state = null)
    {
        using var result=await ma.GetAsync(disputes+"?q="+Uri.EscapeDataString(search)+(state is null?"":"&status="+state));
        Need(result.StatusCode==HttpStatusCode.OK && result.Headers.CacheControl is {NoStore:true,Private:true},
            "branch search is scoped and cache blocked");
        return await result.Content.ReadFromJsonAsync<JsonElement>();
    }
    var branchMatch=(await DisputeSearch("  branch A  ","pending")).GetProperty("cases").EnumerateArray().Single();
    Need(branchMatch.GetProperty("branchName").GetString()==first.Name &&
         branchMatch.GetProperty("status").GetString()=="pending" &&
         branchMatch.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal)
             .SequenceEqual(new[]{"branchName","openedUtc","resolvedUtc","status"}),
         "combined filters and strict privacy projection");
    var outsideByName=await DisputeSearch(other.Name);
    Need(outsideByName.GetProperty("cases").GetArrayLength()==0 &&
         outsideByName.GetRawText()==(await DisputeSearch("no-branch-by-this-name")).GetRawText(),
         "outside branch and nonexistent branch look identical");
    foreach(var badBranchFilter in new[]{"?q=","?q=%20","?q=%01foo","?q="+new string('a',81),"?q=one&q=two","?q=one&city=other"})
        Need((await ma.GetAsync(disputes+badBranchFilter)).StatusCode==HttpStatusCode.BadRequest,"invalid branch filters are rejected");
    Console.WriteLine("PASS manager invoice dispute branch filter: combined status, scope, redaction and strict query validation");
    var persian = new System.Globalization.PersianCalendar();
    var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
    var localDay = persian.ToDateTime(1404,2,3,0,0,0,0);
    var midnight = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localDay,zone));
    var following = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localDay.AddDays(1),zone));
    var midnightCase=AddDispute(currentA,ReviewState.Pending,0);
    var followingCase=AddDispute(currentA,ReviewState.Pending,0);
    midnightCase.OpenedUtc=midnight;followingCase.OpenedUtc=following;
    await core.SaveChangesAsync();
    try
    {
        const string persianDay="1404/02/03";
        using var dated=await ma.GetAsync(disputes+"?status=pending&q=branch%20A&from="+Uri.EscapeDataString("۱۴۰۴/۰۲/۰۳")+"&through="+persianDay);
        var visible=(await dated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("cases").EnumerateArray().Single();
        Need(dated.StatusCode==HttpStatusCode.OK && visible.GetProperty("branchName").GetString()==first.Name &&
            visible.GetProperty("openedUtc").GetDateTimeOffset()==midnight,"Tehran date includes lower endpoint and excludes following midnight");
        using var outsideDate=await mb.GetAsync(disputes+"?q=branch%20A&from="+persianDay+"&through="+persianDay);
        Need(outsideDate.StatusCode==HttpStatusCode.OK &&
            (await outsideDate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("cases").GetArrayLength()==0,"date cannot widen branch scope");
        foreach(var malformed in new[]{"?from=1404/02/03","?from=1404/12/30&through=1404/12/30",
            "?from=1404/02/05&through=1404/02/03","?from=1403/01/01&through=1404/02/03",
            "?from=1404/02/03&from=1404/02/04&through=1404/02/05","?from=2025-01-01&through=2025-01-01"})
            Need((await ma.GetAsync(disputes+malformed)).StatusCode==HttpStatusCode.BadRequest,"invalid Persian date filter rejected");
    }
    finally { core.RemoveRange(midnightCase,followingCase);await core.SaveChangesAsync(); }
    Console.WriteLine("PASS manager invoice dispute Persian day scope and inclusive Tehran midnight before date cap");
    // All supplemental cases sort ahead of the visible resolved case in the unfiltered 100-row queue.
    var overflowDisputes=Enumerable.Range(1,101).Select(i=>AddDispute(currentB,ReviewState.Pending,100+i)).ToArray();
    await core.SaveChangesAsync();
    try
    {
        using var unfiltered=await mb.GetAsync(disputes);
        var original=await unfiltered.Content.ReadFromJsonAsync<JsonElement>();
        Need(original.GetProperty("truncated").GetBoolean() &&
             original.GetProperty("cases").EnumerateArray().All(row=>row.GetProperty("status").GetString()=="needsReview"),
             "Fixture places the existing resolved case beyond the unfiltered cap");
        using var filtered=await mb.GetAsync(disputes+"?status=resolved&q="+Uri.EscapeDataString(other.Name));
        var payload=await filtered.Content.ReadFromJsonAsync<JsonElement>();
        var match=payload.GetProperty("cases").EnumerateArray().Single();
        Need(filtered.StatusCode==HttpStatusCode.OK && !payload.GetProperty("truncated").GetBoolean() &&
             match.GetProperty("status").GetString()=="resolved" && match.GetProperty("branchName").GetString()==other.Name &&
             match.GetProperty("openedUtc").GetDateTimeOffset()==historyDispute.OpenedUtc &&
             match.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(
                new[]{"branchName","openedUtc","resolvedUtc","status"}), "Status classification is filtered before cap; only existing private-safe fields remain");
    }
    finally { core.RemoveRange(overflowDisputes);await core.SaveChangesAsync(); }
    Console.WriteLine("PASS manager invoice dispute status filter: exact tokens, scope, classification before cap and no new private fields");
    using var disputePost=await ma.PostAsync(disputes,JsonContent.Create(new{caseId=currentDispute.Id,approve=true}));
    Need(disputePost.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound &&
        await core.Set<PurchaseCase>().AsNoTracking().AnyAsync(x=>x.Id==currentDispute.Id&&x.State==ReviewState.Pending&&x.InvoiceId==currentA.Id&&x.ResolvedUtc==null) &&
        await core.Set<PurchaseInvoice>().AsNoTracking().AnyAsync(x=>x.Id==currentA.Id&&x.State==InvoiceState.Disputed&&x.Revision==2) &&
        await core.Set<ScheduledJob>().CountAsync()==jobsBefore && await core.Set<LedgerDocument>().CountAsync()==moneyBefore &&
        await core.Set<OutboxEvent>().CountAsync()==outboxBefore,
        "no dispute mutation, scheduled job, outbox notice or ledger change");
    async Task AssertMapReadiness(HttpClient manager, Branch branch, string state, bool valid)
    {
        using var access=await manager.GetAsync(map+"/access");
        using var result=await manager.GetAsync(map);
        var payload=await result.Content.ReadFromJsonAsync<JsonElement>();
        var row=payload.GetProperty("branches").EnumerateArray().Single();
        Need(access.StatusCode==HttpStatusCode.NoContent && access.Headers.CacheControl is {NoStore:true,Private:true} &&
            result.StatusCode==HttpStatusCode.OK && result.Headers.CacheControl is {NoStore:true,Private:true} &&
            !payload.GetProperty("truncated").GetBoolean() && row.GetProperty("branchName").GetString()==branch.Name &&
            row.GetProperty("mapStatus").GetString()==state && row.GetProperty("hasValidCoordinates").GetBoolean()==valid &&
            row.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).SequenceEqual(new[]{"branchName","hasValidCoordinates","mapStatus"}),
            "map status and coordinate validity only for the manager's scope; no coordinates, IDs or address");
    }
    await AssertMapReadiness(ma,first,"accepted",true);
    await AssertMapReadiness(mb,other,"pending",false);
    Need((await anon.GetAsync(map)).StatusCode==HttpStatusCode.Unauthorized &&
        (await mk.GetAsync(map+"/access")).StatusCode==HttpStatusCode.Unauthorized &&
        (await op.GetAsync(map)).StatusCode==HttpStatusCode.Unauthorized,
        "queue requires ordinary Manager session and cannot leak to owner, marketer, or guest");
    Need((await ma.GetAsync(map+"?branchId="+other.Id)).StatusCode==HttpStatusCode.BadRequest &&
        (await ma.GetAsync(map+"/access?city=foreign")).StatusCode==HttpStatusCode.BadRequest,
        "unsupported external scope filters rejected on both GET routes");
    async Task<JsonElement> MapByName(HttpClient manager, string name)
    {
        using var filtered=await manager.GetAsync(map+"?q="+Uri.EscapeDataString(name));
        Need(filtered.StatusCode==HttpStatusCode.OK && filtered.Headers.CacheControl is {NoStore:true,Private:true},"map search remains private");
        return await filtered.Content.ReadFromJsonAsync<JsonElement>();
    }
    var byName=await MapByName(ma," branch A ");
    Need(byName.GetProperty("branches").EnumerateArray().Single().GetProperty("branchName").GetString()==first.Name,"accessible partial branch name");
    var hiddenByName=await MapByName(ma,other.Name);
    Need(hiddenByName.GetProperty("branches").GetArrayLength()==0 &&
        hiddenByName.GetRawText()==(await MapByName(ma,"Not a synthetic branch")).GetRawText(),"map search does not reveal other branches");
    foreach(var bad in new[]{"?q=","?q=%01foo","?q="+new string('x',81),"?q=A&q=B","?q=A&city=B"})
        Need((await ma.GetAsync(map+bad)).StatusCode==HttpStatusCode.BadRequest,"map search strict query");
    using var mapPost=await ma.PostAsync(map,JsonContent.Create(new{branchId=first.Id,mapApproved=true}));
    Need(mapPost.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound &&
        await core.Branches.AsNoTracking().AnyAsync(row=>row.Id==first.Id&&row.MapReview==ReviewState.Accepted&&row.Latitude==28.9m&&row.Longitude==50.8m) &&
        !await core.Set<AuditRecord>().AnyAsync(row=>row.BranchId==first.Id&&row.Action=="ApproveMap"),
        "no domain map, coordinates or audit mutation");
    var approvedList=offers+"/approved";
    using var approvedResponse=await ma.GetAsync(approvedList);
    var approvedRows=(await approvedResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("offers").EnumerateArray().ToArray();
    var stopVersion=approvedRows.Single(x=>x.GetProperty("id").GetGuid()==acceptedOffer.Id).GetProperty("version").GetString();
    var stopPath=offers+"/"+acceptedOffer.Id+"/stop";
    Need(approvedResponse.Headers.CacheControl is {NoStore:true,Private:true} &&
        approvedRows.All(x=>x.GetProperty("id").GetGuid()==acceptedOffer.Id||x.GetProperty("id").GetGuid()==overnightTail.Id) &&
        (await mb.GetAsync(approvedList)).StatusCode==HttpStatusCode.Forbidden &&
        (await mk.GetAsync(approvedList)).StatusCode==HttpStatusCode.Unauthorized,
        "approved list is scoped and excludes pending, expired, stopped and unauthorized offers");
    Need(await Reject(ma,stopPath,stopVersion,false)==HttpStatusCode.BadRequest &&
        await Reject(ma,stopPath,"malformed",true)==HttpStatusCode.BadRequest &&
        await Reject(ma,stopPath,Convert.ToBase64String(new byte[8]),true)==HttpStatusCode.Conflict,
        "stop requires explicit confirmation, canonical revision and exact version");
    using(var otherOrigin = new HttpRequestMessage(HttpMethod.Post,stopPath)){
        otherOrigin.Headers.TryAddWithoutValidation("Origin","https://unrelated.invalid");
        otherOrigin.Content=JsonContent.Create(new{expectedVersion=stopVersion,confirm=true});
        Need((await ma.SendAsync(otherOrigin)).StatusCode==HttpStatusCode.Forbidden,"offer stop enforces same request origin");
    }
    Need(await Reject(mb,stopPath,stopVersion,true)==HttpStatusCode.NotFound &&
        await Reject(ma,offers+"/"+approvedOutside.Id+"/stop",Convert.ToBase64String(approvedOutside.Version),true)==HttpStatusCode.NotFound &&
        await Reject(ma,offers+"/"+Guid.NewGuid()+"/stop",stopVersion,true)==HttpStatusCode.NotFound &&
        await Reject(mk,stopPath,stopVersion,true)==HttpStatusCode.Unauthorized &&
        await Reject(op,stopPath,stopVersion,true)==HttpStatusCode.Unauthorized,
        "stop requires manager and live offer review scope; foreign and absent IDs coincide");
    Need(await Reject(ma,offers+"/"+approvedExpired.Id+"/stop",Convert.ToBase64String(approvedExpired.Version),true)==HttpStatusCode.Conflict &&
        await Reject(ma,offers+"/"+pending.Id+"/stop",Convert.ToBase64String(pending.Version),true)==HttpStatusCode.Conflict,
        "stop does not alter expired and pending offers");
    await using(var overnightDb=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options)){
        var workflow=new OfferWorkflow(overnightDb,new QueueClock(firstWindow));
        Need(await workflow.StopFromManagerQueueAsync(a.Id,overnightTail.Id,overnightTail.Version,today,new TimeOnly(1,30))==OfferWriteOutcome.Conflict,
            "overnight offer no longer stoppable at its end boundary");
    }
    await using(var overnightDb=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options)){
        var workflow=new OfferWorkflow(overnightDb,new QueueClock(firstWindow));
        Need(await workflow.StopFromManagerQueueAsync(a.Id,overnightTail.Id,overnightTail.Version,today,new TimeOnly(1,29))==OfferWriteOutcome.Updated,
            "last-day overnight offer can stop before its final local end");
    }
    var outside=foreignOffers[0];
    Need(await Reject(mb,rejectPath,revision,true)==HttpStatusCode.NotFound &&
        await Reject(ma,offers+"/"+outside.Id+"/reject",Convert.ToBase64String(outside.Version),true)==HttpStatusCode.NotFound &&
        await Reject(ma,offers+"/"+Guid.NewGuid()+"/reject",revision,true)==HttpStatusCode.NotFound &&
        await Reject(mk,rejectPath,revision,true)==HttpStatusCode.Unauthorized &&
        await Reject(op,rejectPath,revision,true)==HttpStatusCode.Unauthorized,
        "offer rejection denies wrong scope and other roles and does not distinguish absent offers");
    Need(await Reject(ma,rejectPath,Convert.ToBase64String(new byte[8]),true)==HttpStatusCode.Conflict,
        "stale offer revision cannot mutate state");
    Need(await Reject(ma,offers+"/"+acceptedOffer.Id+"/reject",Convert.ToBase64String(acceptedOffer.Version),true)==HttpStatusCode.Conflict &&
         await Reject(ma,offers+"/"+expiredOffer.Id+"/reject",Convert.ToBase64String(expiredOffer.Version),true)==HttpStatusCode.Conflict,
        "an accepted or expired offer cannot be rejected from the pending queue even with a current revision");
    Need(await Reject(ma,rejectPath,revision,true)==HttpStatusCode.OK &&
        await Reject(ma,rejectPath,revision,true)==HttpStatusCode.Conflict &&
        await core.Set<BranchOffer>().AsNoTracking().AnyAsync(o=>o.Id==pending.Id&&o.ManagerApproval==ReviewState.Rejected&&o.OwnerApproval==ReviewState.Accepted) &&
        await core.Set<AuditRecord>().CountAsync(r=>r.TargetId==pending.Id&&r.BranchId==first.Id&&r.ActorId==a.Id&&r.Action=="OfferRejected")==1,
        "valid rejection changes only manager state and audits exactly once, including replay denial");
    Need((await ma.GetFromJsonAsync<JsonElement>(offers)).GetProperty("offers").GetArrayLength()==0,"closed offer removed from pending queue");
    using var operations=await mk.GetAsync(marketerOps+"?days=30");
    Need(operations.StatusCode==HttpStatusCode.OK && operations.Headers.CacheControl is {NoStore:true,Private:true},"ordinary registered marketer operations");
    var ops=await operations.Content.ReadFromJsonAsync<JsonElement>();
    Need(ops.GetProperty("days").GetInt32()==30 && ops.GetProperty("registrations").GetProperty("introducedCount").GetInt32()==0 &&
        ops.GetProperty("earnings").GetProperty("status").GetString()=="unavailable","marketer operations safe projection");
    Need((await ma.GetAsync(marketerOps+"?days=30")).StatusCode==HttpStatusCode.Unauthorized &&
        (await op.GetAsync(marketerOps+"?days=30")).StatusCode==HttpStatusCode.Unauthorized,"other roles denied marketer operations");
    Need((await ma.GetAsync(area+"/operations?days=30")).StatusCode==HttpStatusCode.NotFound &&
        (await mk.GetAsync("/ui13/organization/marketer/admission")).StatusCode==HttpStatusCode.NotFound,"handlers mounted only to intended role groups");
    Need((await op.GetAsync("/ui13/organization/owner/branches/"+first.Id)).StatusCode==HttpStatusCode.OK,"existing owner branch route still available");
    await AssertOne(ma,first.Id);await AssertOne(mb,other.Id);
    Need((await ma.GetAsync(reports+"/"+other.Id)).StatusCode==HttpStatusCode.NotFound &&
        (await ma.GetAsync(reports+"/"+Guid.NewGuid())).StatusCode==HttpStatusCode.NotFound,"foreign and nonexistent detail same status");
    using var detail=await ma.GetAsync(reports+"/"+first.Id);
    var fields=(await detail.Content.ReadFromJsonAsync<JsonElement>()).EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal);
    Need(fields.SequenceEqual(new[]{"businessReview","id","isSuspended","mapReview","name","ownerAcceptance"}),"detail never returns documents or identifiers beyond branch");
    await Decision(mb,first.Id,"reject","location","pending",HttpStatusCode.NotFound,null);
    await Decision(ma,first.Id,"reject","not-a-reason","pending",HttpStatusCode.BadRequest,null);
    await Decision(ma,first.Id,"approve","requirements-verified","pending",HttpStatusCode.Conflict,"prerequisite-missing");
    await Decision(ma,first.Id,"reject","location","pending",HttpStatusCode.Forbidden,null,"https://invalid.local");
    await Decision(ma,first.Id,"reject","location","pending",HttpStatusCode.OK,"changed");
    await Decision(ma,first.Id,"reject","location","pending",HttpStatusCode.OK,"unchanged");
    await Decision(ma,first.Id,"request-corrections","existing-evidence","pending",HttpStatusCode.Conflict,"stale-review");
    await Decision(ma,first.Id,"request-corrections","existing-evidence","rejected",HttpStatusCode.OK,"changed");

    await using(var attach=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options)){
        await new BranchVerificationWriter(attach,dp).StoreAsync(owner.Id,first.Id,"Synthetic Owner","0000000000",
            "0000000000","IR000000000000000000000000","synthetic-image");
    }
    var evidence=new Evidence(owner.Id,Guid.NewGuid(),Guid.NewGuid());
    await using(var attach=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options)){
        var writer=new BranchEvidenceWriter(attach,TimeProvider.System,evidence);
        Need(await writer.StoreAsync(owner.Id,first.Id,BranchEvidenceKind.NationalCardPhoto,evidence.National)==BranchEvidenceOutcome.Saved &&
            await writer.StoreAsync(owner.Id,first.Id,BranchEvidenceKind.BusinessLicensePhoto,evidence.License)==BranchEvidenceOutcome.Saved,"synthetic prerequisites");
    }
    await Decision(ma,first.Id,"approve","requirements-verified","needs-changes",HttpStatusCode.OK,"changed");
    await Decision(ma,first.Id,"approve","requirements-verified","needs-changes",HttpStatusCode.OK,"unchanged");
    Need(await new PublicBranchReader(core).FindAsync(first.Id) is not null,"authoritative successful approval is publicly visible");
    var search=new PublicOfferSearch(core,new QueueClock(firstWindow));
    var filter=new OfferSearch(cityA.Id,null,OfferSort.Discount,null,null);
    Need((await search.BrowseAsync(filter)).Any(x=>x.OfferId==acceptedOffer.Id),"approved offer is public at its eligible fixture timeslot before stop");
    Need(await Reject(ma,stopPath,stopVersion,true)==HttpStatusCode.OK &&
        await Reject(ma,stopPath,stopVersion,true)==HttpStatusCode.Conflict &&
        await core.Set<BranchOffer>().AsNoTracking().AnyAsync(o=>o.Id==acceptedOffer.Id&&o.ManagerApproval==ReviewState.Accepted&&
            o.OwnerApproval==ReviewState.Accepted&&o.StoppedUtc!=null&&o.DiscountBasisPoints==1700) &&
        await core.Set<AuditRecord>().CountAsync(r=>r.TargetId==acceptedOffer.Id&&r.BranchId==first.Id&&r.ActorId==a.Id&&r.Action=="OfferStopped")==1,
        "confirmed stop only stamps offer and creates one scoped audit; repeat does not change it");
    Need(!(await search.BrowseAsync(filter)).Any(x=>x.OfferId==acceptedOffer.Id) &&
        (await ma.GetFromJsonAsync<JsonElement>(approvedList)).GetProperty("offers").GetArrayLength()==0,
        "stopped offer disappears from new public eligibility and approved queue");
    Need(await core.Bookings.AsNoTracking().AnyAsync(b=>b.Id==existingBooking.Id&&b.State==BookingState.Confirmed&&b.StartsUtc==firstWindow) &&
        await core.Set<Purchase>().AsNoTracking().AnyAsync(o=>o.Id==existingPurchase.Id&&o.OfferId==acceptedOffer.Id&&o.PayableRial==830) &&
        await core.Set<PurchasePayment>().AsNoTracking().AnyAsync(p=>p.Id==existingPayment.Id&&p.State==PaymentState.Received&&p.TotalRial==830),
        "the synthetic existing confirmed booking, purchase, and received payment stay unchanged");
    var audit=await core.Set<AuditRecord>().AsNoTracking().Where(r=>r.TargetId==first.Id&&r.TargetKind=="Branch").ToListAsync();
    Need(audit.Count==3 && audit.All(r=>r.ActorId==a.Id) && audit.Any(r=>r.Action=="RejectBusiness"&&r.ReasonCode=="location") &&
        audit.Any(r=>r.Action=="RequestCorrections"&&r.ReasonCode=="existing-evidence") &&
        audit.Any(r=>r.Action=="ApproveBusiness"&&r.ReasonCode=="requirements-verified") &&
        !await core.Set<AuditRecord>().AnyAsync(r=>r.TargetId==other.Id),"single reasoned audit for each changed decision only");
    var suspensionBefore=checks;
    var now=DateTimeOffset.UtcNow;
    var day=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,TimeZoneInfo.FindSystemTimeZoneById(cityA.TimeZoneId)).DateTime);
    var offer=new BranchOffer{Id=Guid.NewGuid(),BranchId=first.Id,DraftedById=owner.Id,DiscountBasisPoints=1500,
        FirstLocalDate=day,LastLocalDate=day.AddDays(2),StartsAtLocal=new TimeOnly(0,0),EndsAtLocal=new TimeOnly(23,59),
        QuotaPerWindow=10,OwnerApproval=ReviewState.Accepted,ManagerApproval=ReviewState.Accepted};
    var seat=new SeatResource{Id=Guid.NewGuid(),BranchId=first.Id,Label="Synthetic seat",Seats=2,OnlineSeats=2,DefaultVisitMinutes=60};
    var existing=new Booking{Id=Guid.NewGuid(),BranchId=first.Id,SeatResourceId=seat.Id,CustomerId=owner.Id,PartySize=2,
        StartsUtc=now.AddDays(1),VisitEndsUtc=now.AddDays(1).AddHours(1),BlocksUntilUtc=now.AddDays(1).AddHours(1),State=BookingState.Confirmed};
    core.AddRange(offer,seat,existing);
    await core.SaveChangesAsync();
    var bookingVersion=existing.Version.ToArray();
    var grid=new AvailabilityGridReader(core,TimeProvider.System);
    Need(await grid.ReadAsync(first.Id,offer.Id,day.AddDays(1),2) is not null,"synthetic public offer before suspension");
    await Suspension(mb,first.Id,true,false,"temporary-review",HttpStatusCode.NotFound);
    await Suspension(mk,first.Id,true,false,"temporary-review",HttpStatusCode.Unauthorized);
    await Suspension(ma,first.Id,true,false,"operations-resumed",HttpStatusCode.BadRequest);
    await Suspension(ma,first.Id,true,false,"temporary-review",HttpStatusCode.Forbidden,source:"https://invalid.local");
    await Suspension(ma,first.Id,true,false,"temporary-review",HttpStatusCode.OK,"changed");
    await Suspension(ma,first.Id,true,false,"temporary-review",HttpStatusCode.OK,"unchanged");
    Need(await new PublicBranchReader(core).FindAsync(first.Id) is null &&
        await grid.ReadAsync(first.Id,offer.Id,day.AddDays(1),2) is null,"branch and availability hidden");
    await using(var sale=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options)){
        var newCheckout=await new CheckoutStarter(sale,TimeProvider.System).StartAsync(owner.Id,
            new CheckoutStartRequest(Guid.NewGuid(),first.Id,offer.Id,seat.Id,now.AddDays(2),2,PurchaseKind.PrepaidCredit,100_000,null,0));
        Need(newCheckout.Outcome==CheckoutStartOutcome.OfferUnavailable,"new checkout denied from authoritative transaction");
    }
    var branchBefore=await core.Branches.AsNoTracking().SingleAsync(s=>s.Id==first.Id);
    Need(branchBefore.IsSuspended && branchBefore.BusinessReview==ReviewState.Accepted,"suspension preserved approval");
    var bookingAfter=await core.Bookings.AsNoTracking().SingleAsync(s=>s.Id==existing.Id);
    Need(bookingAfter.State==BookingState.Confirmed && bookingAfter.Version.SequenceEqual(bookingVersion) &&
        (await op.GetAsync("/ui13/organization/owner/branches/"+first.Id)).StatusCode==HttpStatusCode.OK,
        "existing booking unchanged, owner access preserved");
    try{
        await migrations.MigrateAsync(beforeSuspension);
        throw new InvalidOperationException("Rollback unexpectedly dropped an active suspension.");
    }catch(Microsoft.Data.SqlClient.SqlException ex) when(ex.Number==51013){
        Need(await core.Branches.AsNoTracking().AnyAsync(s=>s.Id==first.Id&&s.IsSuspended),
            "unsafe migration rollback refused and suspension retained");
    }
    // A prior migration may have been downgraded before the suspension guard stopped the rollback.
    await migrations.MigrateAsync();
    await Decision(ma,first.Id,"reject","business-information","accepted",HttpStatusCode.OK,"changed");
    await Suspension(ma,first.Id,false,true,"operations-resumed",HttpStatusCode.OK,"changed");
    Need(await new PublicBranchReader(core).FindAsync(first.Id) is null,"lifting suspension cannot republish rejected branch");
    await Decision(ma,first.Id,"approve","requirements-verified","rejected",HttpStatusCode.OK,"changed");
    Need(await new PublicBranchReader(core).FindAsync(first.Id) is not null &&
        await grid.ReadAsync(first.Id,offer.Id,day.AddDays(1),2) is not null,"approved restored branch available");
    var suspensionAudit=await core.Set<AuditRecord>().AsNoTracking().Where(r=>r.TargetId==first.Id &&
        (r.Action=="SuspendBranch"||r.Action=="ResumeBranch")).ToListAsync();
    Need(suspensionAudit.Count==2 && suspensionAudit.All(r=>r.ActorId==a.Id) &&
        suspensionAudit.Any(r=>r.Action=="SuspendBranch"&&r.ReasonCode=="temporary-review") &&
        suspensionAudit.Any(r=>r.Action=="ResumeBranch"&&r.ReasonCode=="operations-resumed"),"one audit per actual suspension transition");
    Console.WriteLine($"PASS suspension HTTP and service: {checks-suspensionBefore} checks");

    var mapGrant = from assignment in core.Set<ScopedRoleAssignment>()
        where assignment.UserId==a.Id && core.Set<RolePermission>().Any(p=>p.RoleId==assignment.RoleId&&p.PermissionKey=="Branch.MapApprove")
        select assignment;
    Need(await mapGrant.ExecuteUpdateAsync(setters=>setters.SetProperty(p=>p.CityId,emptyCity.Id))==1 &&
         (await ma.GetAsync(area+"/sessions")).StatusCode==HttpStatusCode.OK &&
         (await ma.GetAsync(reports+"/access")).StatusCode==HttpStatusCode.NoContent &&
         (await ma.GetAsync(map+"/access")).StatusCode==HttpStatusCode.Forbidden &&
         (await ma.GetAsync(map)).StatusCode==HttpStatusCode.Forbidden,
        "revocation removes map data; admission permission cannot stand in for map review");
    var disputeGrant = from assignment in core.Set<ScopedRoleAssignment>()
        where assignment.UserId==a.Id && core.Set<RolePermission>().Any(p=>p.RoleId==assignment.RoleId&&p.PermissionKey==InvoiceIssueWriter.ResolvePermission)
        select assignment;
    Need(await disputeGrant.ExecuteUpdateAsync(setters=>setters.SetProperty(p=>p.CityId,emptyCity.Id))==1 &&
         (await ma.GetAsync(area+"/sessions")).StatusCode==HttpStatusCode.OK &&
         (await ma.GetAsync(refunds+"/access")).StatusCode==HttpStatusCode.NoContent &&
         (await ma.GetAsync(disputes+"/access")).StatusCode==HttpStatusCode.Forbidden &&
         (await ma.GetAsync(disputes)).StatusCode==HttpStatusCode.Forbidden &&
         (await ma.GetAsync(disputes+"?status=pending")).StatusCode==HttpStatusCode.Forbidden,
        "invoice dispute denial after revocation, with admission and independent no-show permission intact");
    var refundGrant = from assignment in core.Set<ScopedRoleAssignment>()
        where assignment.UserId==a.Id && core.Set<RolePermission>().Any(p=>p.RoleId==assignment.RoleId&&p.PermissionKey==NoShowRefundWriter.Permission)
        select assignment;
    Need(await refundGrant.ExecuteUpdateAsync(setters=>setters.SetProperty(p=>p.CityId,emptyCity.Id))==1 &&
         (await ma.GetAsync(area+"/sessions")).StatusCode==HttpStatusCode.OK &&
         (await ma.GetAsync(refunds+"/access")).StatusCode==HttpStatusCode.Forbidden &&
         (await ma.GetAsync(refunds)).StatusCode==HttpStatusCode.Forbidden &&
         (await ma.GetAsync(refunds+"?status=pending&q=branch%20A")).StatusCode==HttpStatusCode.Forbidden,
        "live scope revocation blocks no-show queue without invalidating unrelated manager session");
    var ratingsGrant = from assignment in core.Set<ScopedRoleAssignment>()
        where assignment.UserId==a.Id && core.Set<RolePermission>().Any(p=>p.RoleId==assignment.RoleId&&p.PermissionKey=="Ratings.Review")
        select assignment;
    Need(await ratingsGrant.ExecuteUpdateAsync(setters=>setters.SetProperty(p=>p.CityId,emptyCity.Id))==1 &&
        (await ma.GetAsync(area+"/sessions")).StatusCode==HttpStatusCode.OK &&
        (await ma.GetAsync(ratings)).StatusCode==HttpStatusCode.Forbidden &&
        (await ma.GetAsync(ratings+"/"+first.Id)).StatusCode==HttpStatusCode.NotFound,
        "private comments and directory vanish when the ratings scope is revoked without ending manager session");
    var scopedAssignment = await core.Set<ScopedRoleAssignment>().AsNoTracking().SingleAsync(r=>r.UserId==b.Id&&
        core.Set<RolePermission>().Any(p=>p.RoleId==r.RoleId&&p.PermissionKey=="Branch.Admission"));
    Need(await core.Set<ScopedRoleAssignment>().Where(p=>p.Id==scopedAssignment.Id)
            .ExecuteUpdateAsync(setters=>setters.SetProperty(p=>p.CityId,emptyCity.Id))==1,
        "fixture removes admission branch coverage without deleting manager portal access");
    Need((await mb.GetAsync(area+"/sessions")).StatusCode==HttpStatusCode.OK &&
        (await mb.GetAsync(reports+"/access")).StatusCode==HttpStatusCode.Forbidden &&
        (await mb.GetAsync(reports)).StatusCode==HttpStatusCode.Forbidden &&
        (await mb.GetAsync(reports+"/"+other.Id)).StatusCode==HttpStatusCode.NotFound,
        "active manager loses navigation, queue, and detail access immediately after scope revoked");
    if (args is ["--browser"] or ["--offer-browser"] or ["--map-browser"])
    {
        core.AddRange(Offer(first.Id,ReviewState.Accepted,ReviewState.Pending,1545,0,2),
            Offer(first.Id,ReviewState.Accepted,ReviewState.Accepted,1700,0,2));
        await core.SaveChangesAsync();
        using var relay=Client();
        relay.DefaultRequestHeaders.Remove("Origin");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(110));
        var settings=new ProcessStartInfo("node"){RedirectStandardInput=true,RedirectStandardOutput=true,
            UseShellExecute=false,CreateNoWindow=true};
        settings.ArgumentList.Add("tests/Kafe2.Step04AdmissionHttp/admission-browser.cjs");
        using var browser=Process.Start(settings)??throw new InvalidOperationException("Browser did not start");
        try{
            await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{offerOnly=args is ["--offer-browser"],mapOnly=args is ["--map-browser"],accounts=new[]{browserA,browserB}
                .Select(x=>new{login=x.Login,password=x.Password,code=Code(x.Secret)})}));
            await browser.StandardInput.FlushAsync();
            while(await browser.StandardOutput.ReadLineAsync(deadline.Token) is { } line)
            {
                if(line.StartsWith("PASS manager browser via TestServer ",StringComparison.Ordinal)){Console.WriteLine(line);continue;}
                if(!line.StartsWith("REQ ",StringComparison.Ordinal))throw new InvalidOperationException("Unknown browser command.");
                var message=JsonSerializer.Deserialize<BrowserMessage>(line[4..],new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                if(message.Race)
                {
                    await using var racing=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options);
                    if(await new BranchAdmission(racing,TimeProvider.System).DecideBusinessAsync(a.Id,first.Id,BranchDecisionKind.RequestCorrections,
                        ReviewState.Accepted,"existing-evidence")!=BranchDecisionOutcome.Changed)throw new InvalidOperationException("Fixture race did not change");
                    await browser.StandardInput.WriteLineAsync("{}");
                }
                else if(message.Visibility is "revoke-map-desktop" or "revoke-map-mobile")
                {
                    var item = message.Visibility=="revoke-map-desktop" ? browserB : browserA;
                    var scopedMap = from assignment in core.Set<ScopedRoleAssignment>()
                        where assignment.UserId==item.Id && core.Set<RolePermission>().Any(p=>p.RoleId==assignment.RoleId&&p.PermissionKey=="Branch.MapApprove")
                        select assignment;
                    // Revoke only map authority. The branch B role also carries invoice authority.
                    var roleId=await scopedMap.Select(p=>p.RoleId).SingleAsync();
                    if(await core.Set<RolePermission>().Where(p=>p.RoleId==roleId&&p.PermissionKey=="Branch.MapApprove").ExecuteDeleteAsync()!=1)
                        throw new InvalidOperationException("Fixture did not revoke the map review scope.");
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else if(message.Visibility is "revoke-disputes-desktop" or "revoke-disputes-mobile")
                {
                    var item = message.Visibility=="revoke-disputes-desktop" ? browserB : browserA;
                    var scopedDisputes = from assignment in core.Set<ScopedRoleAssignment>()
                        where assignment.UserId==item.Id && core.Set<RolePermission>().Any(p=>p.RoleId==assignment.RoleId&&p.PermissionKey==InvoiceIssueWriter.ResolvePermission)
                        select assignment;
                    if(await scopedDisputes.ExecuteUpdateAsync(setters=>setters.SetProperty(p=>p.BranchId,(Guid?)null).SetProperty(p=>p.CityId,emptyCity.Id))!=1)
                        throw new InvalidOperationException("Fixture did not revoke the invoice dispute scope.");
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else if(message.Visibility is "revoke-refunds-desktop" or "revoke-refunds-mobile")
                {
                    var item = message.Visibility=="revoke-refunds-desktop" ? browserB : browserA;
                    var scopedRefunds = from assignment in core.Set<ScopedRoleAssignment>()
                        where assignment.UserId==item.Id && core.Set<RolePermission>().Any(p=>p.RoleId==assignment.RoleId&&p.PermissionKey==NoShowRefundWriter.Permission)
                        select assignment;
                    if(await scopedRefunds.ExecuteUpdateAsync(setters=>setters.SetProperty(p=>p.CityId,emptyCity.Id))!=1)
                        throw new InvalidOperationException("Fixture did not revoke the refund scope.");
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else if(message.Visibility is "revoke-ratings-desktop" or "revoke-ratings-mobile")
                {
                    var item = message.Visibility=="revoke-ratings-desktop" ? browserB : browserA;
                    var scopedRatings = from assignment in core.Set<ScopedRoleAssignment>()
                        where assignment.UserId==item.Id && core.Set<RolePermission>().Any(p=>p.RoleId==assignment.RoleId&&p.PermissionKey=="Ratings.Review")
                        select assignment;
                    if(await scopedRatings.ExecuteUpdateAsync(setters=>setters.SetProperty(p=>p.CityId,emptyCity.Id))!=1)
                        throw new InvalidOperationException("Fixture did not revoke the ratings scope.");
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else if(message.Visibility is "check-offer-stopped-desktop" or "check-offer-stopped-mobile")
                {
                    var item = message.Visibility=="check-offer-stopped-desktop" ? browserB : browserA;
                    var changed = from entry in core.Set<AuditRecord>()
                                  join row in core.Set<BranchOffer>() on entry.TargetId equals (Guid?)row.Id
                                  where entry.ActorId==item.Id && entry.BranchId==first.Id && entry.Action=="OfferStopped" &&
                                        row.StoppedUtc!=null && row.ManagerApproval==ReviewState.Accepted && row.OwnerApproval==ReviewState.Accepted &&
                                        row.DiscountBasisPoints==1700
                                  select row.Id;
                    if(await changed.CountAsync()!=1)throw new InvalidOperationException("Browser offer stop did not record exactly one audited decision.");
                    core.Add(Offer(first.Id,ReviewState.Accepted,ReviewState.Accepted,1700,0,2));
                    await core.SaveChangesAsync();
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else if(message.Visibility=="seed-commission-search")
                {
                    await SeedCommissionSearch();
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else if(message.Visibility=="clear-commission-search")
                {
                    await ClearCommissionSearch();
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else if(message.Visibility is "check-offer-approved-desktop" or "check-offer-approved-mobile")
                {
                    var item = message.Visibility=="check-offer-approved-desktop" ? browserB : browserA;
                    var changed = from entry in core.Set<AuditRecord>()
                                  join row in core.Set<BranchOffer>() on entry.TargetId equals (Guid?)row.Id
                                  where entry.ActorId==item.Id && entry.BranchId==first.Id && entry.Action=="OfferApproved" &&
                                        row.ManagerApproval==ReviewState.Accepted && row.OwnerApproval==ReviewState.Accepted &&
                                        row.DiscountBasisPoints==1545
                                  select row.Id;
                    if(await changed.CountAsync()!=1)throw new InvalidOperationException("Browser offer approval did not record exactly one audited decision.");
                    core.Add(Offer(first.Id,ReviewState.Accepted,ReviewState.Pending,1545,0,2));
                    await core.SaveChangesAsync();
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else if(message.Visibility is "revoke-offer-desktop" or "revoke-offer-mobile")
                {
                    var item = message.Visibility=="revoke-offer-desktop" ? browserB : browserA;
                    var offerScope = from assignment in core.Set<ScopedRoleAssignment>()
                        where assignment.UserId==item.Id && core.Set<RolePermission>().Any(p=>p.RoleId==assignment.RoleId&&p.PermissionKey=="Offers.Review")
                        select assignment;
                    if(await offerScope.ExecuteUpdateAsync(setters=>setters.SetProperty(p=>p.CityId,emptyCity.Id))!=1)
                        throw new InvalidOperationException("Fixture did not revoke the active browser's offer review scope.");
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else if(message.Visibility is "revoke-desktop" or "revoke-mobile")
                {
                    var item = message.Visibility=="revoke-desktop" ? browserB : browserA;
                    var assignment = await core.Set<ScopedRoleAssignment>().AsNoTracking().SingleAsync(r=>r.UserId==item.Id&&r.CityId==cityA.Id &&
                        core.Set<RolePermission>().Any(p=>p.RoleId==r.RoleId&&p.PermissionKey=="Branch.Admission"));
                    if(await core.Set<ScopedRoleAssignment>().Where(p=>p.Id==assignment.Id)
                        .ExecuteUpdateAsync(setters=>setters.SetProperty(p=>p.CityId,emptyCity.Id))!=1)
                        throw new InvalidOperationException("Fixture did not revoke the active browser's admission branch coverage.");
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else if(message.Visibility is "accepted" or "rejected" or "suspended")
                {
                    await using var verify=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options);
                    var visible=await new PublicBranchReader(verify).FindAsync(first.Id) is not null;
                    var expectedVisible=message.Visibility=="accepted";
                    if(visible!=expectedVisible)throw new InvalidOperationException("Public branch visibility disagrees with the browser decision.");
                    if(message.Visibility=="rejected")
                    {
                        var byBrowser=await verify.Set<AuditRecord>().AnyAsync(r=>r.TargetId==first.Id &&
                            (r.ActorId==browserA.Id || r.ActorId==browserB.Id) &&
                            r.Action=="RejectBusiness" && r.ReasonCode=="business-information");
                        if(!byBrowser)throw new InvalidOperationException("Browser rejection not recorded in audit history.");
                    }
                    if(message.Visibility=="suspended" &&
                        !await verify.Branches.AsNoTracking().AnyAsync(r=>r.Id==first.Id && r.IsSuspended && r.BusinessReview==ReviewState.Accepted))
                        throw new InvalidOperationException("Browser suspension was not recorded independently.");
                    await browser.StandardInput.WriteLineAsync("{\"ok\":true}");
                }
                else
                {
                    var path=message.Url??"";
                    var pathOnly = path.Split('?',2)[0];
                    if(path.Length>500||path.StartsWith("//",StringComparison.Ordinal)||
                        !(path.StartsWith(area+"/",StringComparison.Ordinal)||path.StartsWith("/fonts/",StringComparison.Ordinal)||
                          (message.Method=="GET" && pathOnly is ("/owner/login" or "/ui13-brand.js" or "/ui13-manager-appearance.js" or "/ui13/appearance/manager" or "/ui13/appearance/owner")) ||
                          pathOnly is "/admin/login" or "/ui13-organization.js" or "/ui13-manager-admission.js" or "/ui13-manager-ratings.js" or "/ui13-manager-no-show-refunds.js" or "/ui13-manager-invoice-disputes.js" or "/ui13-manager-map-readiness.js" or "/ui13-manager-commission-tiers.js" or "/discovery.css" or "/ops-panels.css" or "/typography.css" or "/cafe-icon.svg") ||
                        message.Method is not ("GET" or "POST") || message.Body?.Length>4096)
                        throw new InvalidOperationException($"Not a local synthetic browser request: {message.Method} {pathOnly}");
                    using var request=new HttpRequestMessage(new HttpMethod(message.Method),path);
                    if(message.Origin is not null)request.Headers.TryAddWithoutValidation("Origin",message.Origin);
                    if(message.Cookie is not null)request.Headers.TryAddWithoutValidation("Cookie",message.Cookie);
                    if(message.Body is not null)request.Content=new StringContent(message.Body,System.Text.Encoding.UTF8,"application/json");
                    using var response=await relay.SendAsync(request,deadline.Token);
                    var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    foreach(var header in response.Headers.Concat(response.Content.Headers))
                        if(header.Key is "Set-Cookie" or "Cache-Control" or "Content-Type" or "Content-Security-Policy" or "X-Content-Type-Options")
                            headers.Add(header.Key,string.Join(", ",header.Value));
                    await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{status=(int)response.StatusCode,headers,
                        body=Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync(deadline.Token))}));
                }
                await browser.StandardInput.FlushAsync();
            }
            await browser.WaitForExitAsync(deadline.Token);
            if(browser.ExitCode!=0)throw new InvalidOperationException("Browser test failed.");
        }
        finally{if(!browser.HasExited){browser.Kill(entireProcessTree:true);await browser.WaitForExitAsync();}}
    }
    // Add late so these rows cannot change the prior branch admission/browser fixtures.
    var floorOffer=Offer(first.Id,ReviewState.Accepted,ReviewState.Pending,1000,0,2);
    var highOffer=Offer(first.Id,ReviewState.Accepted,ReviewState.Pending,9999,0,2);
    var belowFloor=Offer(first.Id,ReviewState.Accepted,ReviewState.Pending,999,0,2);
    var freeOffer=Offer(first.Id,ReviewState.Accepted,ReviewState.Pending,10000,0,2);
    var notOwnerAccepted=Offer(first.Id,ReviewState.Pending,ReviewState.Pending,4000,0,2);
    var endsToday=Offer(first.Id,ReviewState.Accepted,ReviewState.Pending,4500,0,0);
    endsToday.StartsAtLocal=new TimeOnly(9,0);
    endsToday.EndsAtLocal=new TimeOnly(11,0);
    core.AddRange(floorOffer,highOffer,belowFloor,freeOffer,notOwnerAccepted,endsToday);
    await core.SaveChangesAsync();
    string Rev(BranchOffer row)=>Convert.ToBase64String(row.Version);
    string ApprovePath(Guid id)=>offers+"/"+id+"/approve";
    var beforeApproval=await core.Set<PurchasePayment>().CountAsync();
    await using(var approvalDb=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options)){
        var approvalFlow=new OfferWorkflow(approvalDb,new QueueClock(firstWindow));
        Need(await approvalFlow.ApproveFromManagerQueueAsync(a.Id,endsToday.Id,endsToday.Version,today,new TimeOnly(11,0),1000)==OfferWriteOutcome.Conflict,
            "approval denies an offer at its same-day end boundary");
    }
    var approvalQueue=await ma.GetFromJsonAsync<JsonElement>(offers);
    Need(approvalQueue.GetProperty("minimumDiscountBasisPoints").GetInt32()==1000,"manager queue reads the default checkout floor");
    Need(await Reject(ma,ApprovePath(floorOffer.Id),Rev(floorOffer),false)==HttpStatusCode.BadRequest &&
        await Reject(ma,ApprovePath(floorOffer.Id),Convert.ToBase64String(new byte[8]),true)==HttpStatusCode.Conflict,
        "approval requires confirmation and current optimistic revision");
    using(var otherOrigin = new HttpRequestMessage(HttpMethod.Post,ApprovePath(floorOffer.Id))){
        otherOrigin.Headers.TryAddWithoutValidation("Origin","https://unrelated.invalid");
        otherOrigin.Content=JsonContent.Create(new{expectedVersion=Rev(floorOffer),confirm=true});
        Need((await ma.SendAsync(otherOrigin)).StatusCode==HttpStatusCode.Forbidden,"approval enforces same request origin");
    }
    Need(await Reject(mb,ApprovePath(floorOffer.Id),Rev(floorOffer),true)==HttpStatusCode.NotFound &&
        await Reject(ma,ApprovePath(Guid.NewGuid()),Rev(floorOffer),true)==HttpStatusCode.NotFound &&
        await Reject(mk,ApprovePath(floorOffer.Id),Rev(floorOffer),true)==HttpStatusCode.Unauthorized,
        "approval requires exact current manager scope; absent and out of scope coincide");
    Need(await Reject(ma,ApprovePath(expiredOffer.Id),Rev(expiredOffer),true)==HttpStatusCode.Conflict &&
        await Reject(ma,ApprovePath(notOwnerAccepted.Id),Rev(notOwnerAccepted),true)==HttpStatusCode.Conflict,
        "approval denies expired offers and absent owner approval");
    Need(await Reject(ma,ApprovePath(belowFloor.Id),Rev(belowFloor),true)==HttpStatusCode.UnprocessableEntity &&
        await Reject(ma,ApprovePath(freeOffer.Id),Rev(freeOffer),true)==HttpStatusCode.UnprocessableEntity,
        "below floor and unavailable zero-due purchase are not published");
    Need(await Reject(ma,ApprovePath(floorOffer.Id),Rev(floorOffer),true)==HttpStatusCode.OK &&
        await Reject(ma,ApprovePath(floorOffer.Id),Rev(floorOffer),true)==HttpStatusCode.Conflict &&
        await Reject(ma,ApprovePath(highOffer.Id),Rev(highOffer),true)==HttpStatusCode.OK,
        "approval accepts the exact floor and near-total discount, replay denied");
    var newApprovals=(await search.BrowseAsync(filter)).Select(x=>x.OfferId).ToArray();
    Need(newApprovals.Contains(highOffer.Id) && await core.Set<BranchOffer>().AsNoTracking().AnyAsync(
        x=>x.Id==floorOffer.Id&&x.ManagerApproval==ReviewState.Accepted&&x.DiscountBasisPoints==1000) &&
        !newApprovals.Contains(belowFloor.Id) && !newApprovals.Contains(freeOffer.Id) &&
        await core.Set<AuditRecord>().CountAsync(x=>x.ActorId==a.Id&&x.BranchId==first.Id&&x.Action=="OfferApproved"&&
            (x.TargetId==floorOffer.Id||x.TargetId==highOffer.Id))==2 && await core.Set<PurchasePayment>().CountAsync()==beforeApproval,
        "only authorized valid offers become public, one audit per decision and no payment creation");
    Console.WriteLine("PASS manager offer approval floor, high rate, same-day expiry, exact scope and single audit; free promotion remains unpublished");
    Need((await ma.PostAsync(area+"/signout",JsonContent.Create(new{}))).StatusCode==HttpStatusCode.NoContent &&
        (await ma.GetAsync(reports)).StatusCode==HttpStatusCode.Unauthorized,"sign-out revokes manager decision access");
    Console.WriteLine($"PASS normal combined manager/marketer/owner portal HTTP: {checks} checks");
    var capCity = new City { Id=Guid.NewGuid(), Name="Synthetic map cap scope" };
    var sibling = new Branch { Id=Guid.NewGuid(), CityId=cityB.Id, BusinessId=business.Id, Name="Forbidden same-city sibling" };
    core.AddRange(capCity,sibling);
    for(var i=0;i<101;i++)core.Add(new Branch { Id=Guid.NewGuid(), CityId=capCity.Id, BusinessId=business.Id, Name=$"A map cap {i:000}" });
    await core.SaveChangesAsync();
    await AssertMapReadiness(mb,other,"pending",false);
    Grants(b,capCity.Id,"Branch.MapApprove");
    await core.SaveChangesAsync();
    var capped = await mb.GetFromJsonAsync<JsonElement>(map);
    var cappedRows = capped.GetProperty("branches").EnumerateArray().ToArray();
    Need(capped.GetProperty("truncated").GetBoolean() && cappedRows.Length==100 &&
        cappedRows[0].GetProperty("branchName").GetString()=="A map cap 000" &&
        cappedRows[^1].GetProperty("branchName").GetString()=="A map cap 099" &&
        cappedRows.All(r=>r.GetProperty("mapStatus").GetString()=="pending"&&!r.GetProperty("hasValidCoordinates").GetBoolean()),
        "exact-branch grant excludes its same-city sibling and the map cap truncates only after authorized scope");
    var beyondCap=await MapByName(mb,"A map cap 100");
    Need(!beyondCap.GetProperty("truncated").GetBoolean() &&
        beyondCap.GetProperty("branches").EnumerateArray().Single().GetProperty("branchName").GetString()=="A map cap 100",
        "authorized branch filter runs before 100-row cap");
    Console.WriteLine("PASS map-readiness exact branch scope, same-city sibling denial and search before truncation");
    void Grants(Actor item,Guid? city,string p){
        var role=new IdentityRole<Guid>{Id=Guid.NewGuid()};
        core.AddRange(role,new RolePermission{RoleId=role.Id,PermissionKey=p},
            new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=item.Id,RoleId=role.Id,CityId=city});
    }
    HttpClient Client(){
        var f=app.CreateClient(new WebApplicationFactoryClientOptions{BaseAddress=new Uri(origin),AllowAutoRedirect=false,HandleCookies=false});
        f.DefaultRequestHeaders.Add("Origin",origin);return f;
    }
    async Task AssertOne(HttpClient user,Guid branch){
        using var r=await user.GetAsync(reports);
        Need(r.StatusCode==HttpStatusCode.OK && r.Headers.CacheControl is {NoStore:true,Private:true},"queue no-store");
        var rows=(await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("branches");
        Need(rows.GetArrayLength()==1 && rows[0].GetProperty("id").GetGuid()==branch,"only own city row");
    }
    async Task Decision(HttpClient user,Guid id,string decision,string reason,string expectedState,HttpStatusCode status,
        string? outcome,string? source=null){
        using var req=new HttpRequestMessage(HttpMethod.Post,reports+"/"+id+"/decision"){Content=JsonContent.Create(new{decision,reason,expectedState})};
        if(source is not null)req.Headers.Add("Origin",source);
        using var r=await user.SendAsync(req);
        Need(r.StatusCode==status,$"decision {decision}: {r.StatusCode} vs {status}");
        if(outcome is not null)Need((await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString()==outcome,$"result {outcome}");
    }
    async Task Suspension(HttpClient user,Guid id,bool suspended,bool expectedSuspended,string reason,HttpStatusCode status,
        string? outcome=null,string? source=null){
        using var req=new HttpRequestMessage(HttpMethod.Post,reports+"/"+id+"/suspension"){
            Content=JsonContent.Create(new{suspended,expectedSuspended,reason})};
        if(source is not null)req.Headers.Add("Origin",source);
        using var r=await user.SendAsync(req);
        Need(r.StatusCode==status&&r.Headers.CacheControl is {NoStore:true,Private:true},$"suspension {suspended}: {r.StatusCode} vs {status}");
        if(outcome is not null)Need((await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString()==outcome,$"suspension result {outcome}");
    }
    void Need(bool condition,string detail){if(!condition)throw new InvalidOperationException(detail);checks++;}
}
finally{await core.Database.EnsureDeletedAsync();Console.WriteLine("Only this run's generated LocalDB removed.");}

static Actor Fresh()=>new(Guid.NewGuid(),Guid.NewGuid().ToString("N").ToUpperInvariant(),
    Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),RandomNumberGenerator.GetBytes(20));
static string Code(byte[] secret){
    Span<byte> data=stackalloc byte[8];BinaryPrimitives.WriteInt64BigEndian(data,DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30);
    var hash=HMACSHA1.HashData(secret,data);var index=hash[^1]&15;
    var code=((BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(index,4))&0x7fffffffu)%1_000_000)
        .ToString("D6",System.Globalization.CultureInfo.InvariantCulture);CryptographicOperations.ZeroMemory(hash);
    return code;
}
static async Task Sign(HttpClient user,string area,Actor a,string cookie){
    using var r=await user.PostAsJsonAsync(area+"/signin",new{a.Login,a.Password,code=Code(a.Secret)});
    if(r.StatusCode!=HttpStatusCode.NoContent)throw new InvalidOperationException("Synthetic central sign-in failed");
    var value=r.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
    if(!value.StartsWith(cookie+"=",StringComparison.Ordinal))throw new InvalidOperationException("Wrong role cookie");
    user.DefaultRequestHeaders.Add("Cookie",value);
}
sealed class QueueClock(DateTimeOffset utc) : TimeProvider {
    public override DateTimeOffset GetUtcNow() => utc.ToUniversalTime();
}
sealed record Actor(Guid Id,string Login,string Password,byte[] Secret);
sealed record BrowserMessage(string? Url,string? Method,string? Body,string? Origin,string? Cookie,bool Race,string? Visibility);
sealed class IntegratedFactory(string connection,IDataProtectionProvider protector):WebApplicationFactory<GoogleMapMarketGate>{
    protected override void ConfigureWebHost(IWebHostBuilder b){
        b.UseEnvironment("Production").UseContentRoot(Path.GetFullPath("src/Kafe2.Web"));
        b.ConfigureLogging(l=>l.ClearProviders());
        b.ConfigureServices(s=>{
            s.AddDbContext<KafeDbContext>(o=>o.UseSqlServer(connection));
            s.AddSingleton(protector);
            s.AddSingleton(TimeProvider.System);
            s.AddScoped<IPasswordHasher<KafeUser>,PasswordHasher<KafeUser>>();
            s.AddScoped<OrganizationSessions>();
        });
    }
}
sealed class Evidence(Guid owner,Guid national,Guid license):IBranchEvidenceAssetCatalog{
    internal Guid National=>national;internal Guid License=>license;
    public Task<bool> IsVerifiedPrivateImageAsync(Guid candidate,Guid asset,BranchEvidenceKind kind,CancellationToken ct)=>
        Task.FromResult(candidate==owner&&asset==(kind==BranchEvidenceKind.NationalCardPhoto?national:license));
}
