using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Web.Api;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

internal static class ManualExpenseProof
{
    private sealed record ExpenseRow(byte State,Guid? ApprovedBy,DateTimeOffset OccurredUtc,long AmountRial);
    internal static async Task Run(KafeDbContext core,KafeRestaurantWebDbContext fixture,Guid branch,Guid owner,
        TimeProvider clock,Action<bool,string> check,Func<Guid,Task<string>> signIn,Func<string,HttpClient> client,
        HttpClient anon,HttpClient ordinaryOwner,Func<string,bool,Task> browser,Func<string,bool,Task> financeBrowser)
    {
        var otherBranch=await core.Branches.Where(b=>b.Id!=branch).Select(b=>b.Id).FirstAsync();
        var recorder=new KafeUser{Id=Guid.NewGuid(),UserName="phase11-"+Guid.NewGuid().ToString("N"),TwoFactorEnabled=true};
        var foreign=new KafeUser{Id=Guid.NewGuid(),UserName="phase11-"+Guid.NewGuid().ToString("N"),TwoFactorEnabled=true};
        var reviewer=new KafeUser{Id=Guid.NewGuid(),UserName="phase11-"+Guid.NewGuid().ToString("N"),TwoFactorEnabled=true};
        var reviewPermission=RestaurantManualExpenseReviewer.PermissionKey;
        if(!await core.Set<Permission>().AsNoTracking().AnyAsync(p=>p.Key==reviewPermission))
            core.Add(new Permission{Key=reviewPermission});
        var reviewRole=new IdentityRole<Guid>{Id=Guid.NewGuid()};
        core.AddRange(reviewer,reviewRole,new RolePermission{RoleId=reviewRole.Id,PermissionKey=reviewPermission},
            new RolePermission{RoleId=reviewRole.Id,PermissionKey="Reports.Branch"},
            new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=reviewer.Id,RoleId=reviewRole.Id,BranchId=branch});
        var permission=RestaurantManualExpenseWriter.PermissionKey;
        if(!await core.Set<Permission>().AsNoTracking().AnyAsync(p=>p.Key==permission))
            core.Add(new Permission{Key=permission});
        if(!await core.Set<Permission>().AsNoTracking().AnyAsync(p=>p.Key=="Reports.Branch"))
            core.Add(new Permission{Key="Reports.Branch"});
        foreach(var (user,scope) in new[]{(recorder,branch),(foreign,otherBranch)})
        {
            var role=new IdentityRole<Guid>{Id=Guid.NewGuid()};
            if(user==recorder)core.Add(new RolePermission{RoleId=role.Id,PermissionKey=reviewPermission});
            core.AddRange(user,role,new RolePermission{RoleId=role.Id,PermissionKey=permission},
                new RolePermission{RoleId=role.Id,PermissionKey="Reports.Branch"},
                new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=user.Id,RoleId=role.Id,BranchId=scope});
        }
        await core.SaveChangesAsync();

        var open=Guid.NewGuid();var closed=Guid.NewGuid();
        var cost=Guid.NewGuid();var otherCost=Guid.NewGuid();
        var category=Guid.NewGuid();var income=Guid.NewGuid();
        var openStarts=new DateTimeOffset(2024,5,21,0,0,0,TimeSpan.Zero);
        var closedStarts=openStarts.AddDays(31);
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.FinancePeriods(Id,PersianYear,PersianMonth,StartsUtc,EndsUtc,Closed) VALUES 
                ({open},1403,3,{openStarts},{closedStarts},0),
                ({closed},1403,4,{closedStarts},{closedStarts.AddDays(31)},1);
            INSERT v3.FinanceCategories(Id,Code,Name,Kind) VALUES
                ({category},'expense-proof-11',N'هزینهٔ خدمات',2),({income},'income-proof-11',N'درآمد خدمات',1);
            INSERT v3.FinanceCostCenters(Id,BranchId,Code,Name) VALUES
                ({cost},{branch},'expense-main-11',N'آشپزخانه'),({otherCost},{otherBranch},'expense-other-11',N'سالن');
            """);

        var now=clock.GetUtcNow();
        var actor=new OrganizationSessionPrincipal(recorder.Id,now.AddMinutes(5));
        var input=new ManualExpenseInput(Guid.NewGuid(),category,cost,new DateTime(2024,6,3,12,30,0),12000004);
        var writer=new RestaurantManualExpenseWriter(fixture,clock);
        check(await writer.RecordAsync(actor with{UserId=owner},branch,input)==ManualExpenseResult.Forbidden &&
            await writer.RecordAsync(actor with{UserId=foreign.Id},branch,input)==ManualExpenseResult.Forbidden &&
            await writer.RecordAsync(actor with{ExpiresUtc=now},branch,input)==ManualExpenseResult.Forbidden,
            "manual expense requires an active delegated recorder on the exact restaurant branch");
        check(await writer.RecordAsync(actor,branch,input with{Category=income})==ManualExpenseResult.Invalid &&
            await writer.RecordAsync(actor,branch,input with{CostCenter=otherCost})==ManualExpenseResult.Invalid &&
            await writer.RecordAsync(actor,branch,input with{Rial=0})==ManualExpenseResult.Invalid &&
            await writer.RecordAsync(actor,branch,input with{LocalOccurrence=new DateTime(2024,6,22,12,30,0)})
                ==ManualExpenseResult.NoOpenPeriod &&
            await writer.RecordAsync(actor,branch,input with{LocalOccurrence=new DateTime(2024,1,1,12,30,0)})
                ==ManualExpenseResult.NoOpenPeriod,
            "wrong cost center, income category, nonpositive expense and absent or closed period cannot be recorded");

        var ledgerBefore=await core.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS [Value] FROM dbo.LedgerEntries").SingleAsync();
        var connection=fixture.Database.GetConnectionString()!;
        await using var otherDb=new KafeRestaurantWebDbContext(new DbContextOptionsBuilder<KafeRestaurantWebDbContext>()
            .UseSqlServer(connection).Options);
        var outcomes=await Task.WhenAll(writer.RecordAsync(actor,branch,input),
            new RestaurantManualExpenseWriter(otherDb,clock).RecordAsync(actor,branch,input));
        check(outcomes.Count(r=>r==ManualExpenseResult.Recorded)==1 && outcomes.Count(r=>r==ManualExpenseResult.Replayed)==1 &&
            await writer.RecordAsync(actor,branch,input with{Rial=1})==ManualExpenseResult.Conflict,
            "concurrent identical submissions record one pending expense; altered replay conflicts");
        var item=await core.Database.SqlQuery<ExpenseRow>($"""
            SELECT State,ApprovedBy,OccurredUtc,AmountRial FROM v3.FinanceManualItems WHERE RequestId={input.RequestKey}
            """).SingleAsync();
        var branchZone=await (from b in core.Branches join city in core.Cities on b.CityId equals city.Id
            where b.Id==branch select city.TimeZoneId).SingleAsync();
        var utc=TimeZoneInfo.ConvertTimeToUtc(input.LocalOccurrence,TimeZoneInfo.FindSystemTimeZoneById(branchZone));
        check(item.State==1 && item.ApprovedBy is null && item.AmountRial==input.Rial && item.OccurredUtc.UtcDateTime==utc &&
            await core.Set<AuditRecord>().CountAsync(a=>a.CorrelationId==input.RequestKey&&a.Action=="ManualExpenseRecorded")==1 &&
            await core.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS [Value] FROM dbo.LedgerEntries").SingleAsync()==ledgerBefore,
            "pending expense preserves exact rial and branch timezone, audits once and creates no ledger entry");
        var purchase=await core.Set<Purchase>().Where(p=>p.BranchId==branch).Select(p=>p.Id).FirstAsync();
        var automatic=Guid.NewGuid();
        var unscoped=Guid.NewGuid();
        var occurred=new DateTimeOffset(2024,6,4,0,0,0,TimeSpan.Zero);
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @expense uniqueidentifier=(SELECT Id FROM dbo.LedgerAccounts WHERE Kind=7);
            DECLARE @bank uniqueidentifier=(SELECT Id FROM dbo.LedgerAccounts WHERE Kind=2);
            IF @expense IS NULL BEGIN SET @expense=NEWID(); INSERT dbo.LedgerAccounts(Id,Kind) VALUES(@expense,7); END;
            IF @bank IS NULL BEGIN SET @bank=NEWID(); INSERT dbo.LedgerAccounts(Id,Kind) VALUES(@bank,2); END;
            INSERT dbo.LedgerDocuments(Id,PurchaseId,EventKey,CreatedUtc) VALUES
                ({automatic},{purchase},CONCAT('phase11-expense:',{automatic}),{occurred}),
                ({unscoped},NULL,CONCAT('phase11-expense:',{unscoped}),{occurred});
            INSERT dbo.LedgerEntries(DocumentId,LineNumber,AccountId,Side,AmountRial) VALUES
                ({automatic},1,@expense,1,95003),({automatic},2,@bank,2,95003),
                ({unscoped},1,@expense,1,88003),({unscoped},2,@bank,2,88003);
            INSERT v3.FinanceLedgerClassifications VALUES({automatic},1,{category},2,{cost},NULL,{recorder.Id},{occurred});
            """);
        var token=await signIn(recorder.Id);
        using var signed=client(token);
        using var wrong=client(await signIn(foreign.Id));
        const string dataPath=RestaurantExpenseHttp.DataPath;
        var origin=signed.BaseAddress!.GetLeftPart(UriPartial.Authority);
        check((await anon.GetAsync(dataPath)).StatusCode==HttpStatusCode.Unauthorized &&
            (await ordinaryOwner.GetAsync(dataPath)).StatusCode==HttpStatusCode.NotFound &&
            (await wrong.GetAsync("/restaurant-expenses")).StatusCode==HttpStatusCode.NotFound &&
            (await signed.GetAsync(dataPath+"?branch="+otherBranch)).StatusCode==HttpStatusCode.NotFound,
            "expense page and data isolate anonymous, ungranted and wrong-branch sessions");
        using(var response=await signed.GetAsync(dataPath))
        using(var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            var root=json.RootElement;
            var rows=root.GetProperty("recent").EnumerateArray().ToArray();
            check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore==true &&
                root.GetProperty("canRecord").GetBoolean() &&
                rows.Any(r=>r.GetProperty("source").GetString()=="automatic"&&r.GetProperty("signedRial").GetString()=="95003") &&
                rows.Any(r=>r.GetProperty("source").GetString()=="manual"&&r.GetProperty("status").GetString()=="pending"&&
                    r.GetProperty("signedRial").GetString()=="12000004") &&
                rows.All(r=>r.GetProperty("signedRial").GetString()!="88003") &&
                root.GetProperty("costCenters").EnumerateArray().All(r=>r.GetProperty("id").GetGuid()!=otherCost),
                "financial workspace separates pending manual entries from scoped automatic journal costs and retains rial precision");
        }
        var invalidWrite=new{requestKey=Guid.NewGuid(),category,costCenter=cost,localOccurrence="2024-06-05T13:15",rial=1};
        check(await Post(signed,invalidWrite,null)==HttpStatusCode.Forbidden &&
            await Post(wrong,invalidWrite,origin)==HttpStatusCode.NotFound &&
            await Post(signed,new{invalidWrite.requestKey,category,costCenter=cost,invalidWrite.localOccurrence,invalidWrite.rial,state=2},
                origin)==HttpStatusCode.BadRequest,
            "expense HTTP requires same origin and rejects cross-branch or injected approval");
        await browser(token,false);
        var browserRow=await core.Database.SqlQuery<ExpenseRow>($"""
            SELECT State,ApprovedBy,OccurredUtc,AmountRial FROM v3.FinanceManualItems
              WHERE RecordedBy={recorder.Id} AND CategoryId={category} AND CostCenterId={cost} AND AmountRial=2750002
            """).SingleAsync();
        check(browserRow.State==1 && browserRow.ApprovedBy is null &&
            await core.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS [Value] FROM dbo.LedgerEntries").SingleAsync()==ledgerBefore+4,
            "browser submission persists exact amount pending, without attaching to or modifying the automatic journal");
        var browserItemId=await core.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM v3.FinanceManualItems
              WHERE RecordedBy={recorder.Id} AND CategoryId={category} AND CostCenterId={cost} AND AmountRial=2750002
            """).SingleAsync();
        const string reviewPath=RestaurantExpenseHttp.ReviewPath;
        check(await Post(signed,new{item=browserItemId,decision="approve"},origin,reviewPath)==HttpStatusCode.NotFound &&
            await Post(wrong,new{item=browserItemId,decision="approve"},origin,reviewPath)==HttpStatusCode.NotFound,
            "even a recorder delegated the review permission cannot approve their own expense; foreign branch is also blocked");
        var reviewerToken=await signIn(reviewer.Id);
        using var creditor=client(reviewerToken);
        check(await Post(creditor,new{item=browserItemId,decision="approve"},null,reviewPath)==HttpStatusCode.Forbidden &&
            await Post(creditor,new{item=browserItemId,decision="approve",rial=1},origin,reviewPath)==HttpStatusCode.BadRequest,
            "review accepts only a decision from the same origin and cannot overwrite the amount");
        await browser(reviewerToken,true);
        check(await Post(creditor,new{item=browserItemId,decision="approve"},origin,reviewPath)==HttpStatusCode.NoContent &&
            await Post(creditor,new{item=browserItemId,decision="reject"},origin,reviewPath)==HttpStatusCode.Conflict,
            "same approval replay is safe; opposite review cannot rewrite the already approved expense");
        var approved=await core.Database.SqlQuery<ExpenseRow>($"""
            SELECT State,ApprovedBy,OccurredUtc,AmountRial FROM v3.FinanceManualItems WHERE Id={browserItemId}
            """).SingleAsync();
        var reportReader=new RestaurantFinanceCategoryReader(fixture,clock);
        var report=await reportReader.ReadAsync(new OrganizationSessionPrincipal(reviewer.Id,clock.GetUtcNow().AddMinutes(5)),
            openStarts,closedStarts,new FinanceScope(FinanceScopeKind.Branch,branch));
        check(approved.State==2 && approved.ApprovedBy==reviewer.Id && approved.AmountRial==2750002 &&
            report.Categories.Where(r=>r.CategoryId==category).Sum(r=>r.AmountRial)==2750002+95003 &&
            await core.Set<AuditRecord>().CountAsync(a=>a.TargetId==browserItemId&&a.Action=="ManualExpenseApproved")==1 &&
            await core.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS [Value] FROM dbo.LedgerEntries").SingleAsync()==ledgerBefore+4,
            "approved manual expense enters the report exactly once without entering or modifying the immutable ledger");


        var globalUser=new KafeUser{Id=Guid.NewGuid(),UserName="phase11-"+Guid.NewGuid().ToString("N"),TwoFactorEnabled=true};
        var globalRole=new IdentityRole<Guid>{Id=Guid.NewGuid()};
        core.AddRange(globalUser,globalRole,new RolePermission{RoleId=globalRole.Id,PermissionKey="Reports.Branch"},
            new ScopedRoleAssignment{Id=Guid.NewGuid(),UserId=globalUser.Id,RoleId=globalRole.Id});
        await core.SaveChangesAsync();
        var bankLine=Guid.NewGuid();
        var slot=Guid.NewGuid();
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v3.FinanceBankLines(Id,BankAccountSlotId,ImportDigest,BookedUtc,AmountRialSigned) VALUES
              ({bankLine},{slot},HASHBYTES('SHA2_256','phase11-report-signed'),{occurred},-95003),
              (NEWID(),{slot},HASHBYTES('SHA2_256','phase11-report-open'),{occurred},12109);
            INSERT v3.FinanceBankMatches(BankLineId,DocumentId,LineNumber,MatchedBy,MatchedUtc)
              VALUES({bankLine},{automatic},2,{globalUser.Id},{occurred});
            """);
        const string financePath=RestaurantFinanceReportHttp.DataPath;
        const string monthQuery="?year=1403&month=3";
        check((await anon.GetAsync(financePath+monthQuery)).StatusCode==HttpStatusCode.Unauthorized &&
            (await wrong.GetAsync(financePath+monthQuery)).StatusCode==HttpStatusCode.NotFound &&
            (await creditor.GetAsync(financePath+monthQuery+"&scope=platform")).StatusCode==HttpStatusCode.NotFound &&
            (await creditor.GetAsync(financePath+"?year=1403")).StatusCode==HttpStatusCode.BadRequest &&
            (await creditor.GetAsync(financePath+"?month=3")).StatusCode==HttpStatusCode.BadRequest &&
            (await creditor.GetAsync(financePath+monthQuery+"&branch="+otherBranch)).StatusCode==HttpStatusCode.BadRequest,
            "monthly finance endpoint requires a scoped signed session and rejects incomplete or client-selected branch filters");
        using(var response=await creditor.GetAsync(financePath+monthQuery))
        using(var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            var root=json.RootElement;
            var current=root.GetProperty("current");
            check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore==true &&
                !root.GetProperty("canViewPlatform").GetBoolean() &&
                root.GetProperty("reconciliation").ValueKind==JsonValueKind.Null &&
                root.GetProperty("centers").EnumerateArray().Any(x=>x.GetProperty("id").GetGuid()==cost) &&
                root.GetProperty("centers").EnumerateArray().All(x=>x.GetProperty("id").GetGuid()!=otherCost) &&
                current.GetProperty("walletLiabilityRial").ValueKind==JsonValueKind.Null &&
                root.GetProperty("categories").EnumerateArray().Any(x=>x.GetProperty("categoryName").GetString()=="هزینهٔ خدمات" &&
                    x.GetProperty("amountRial").GetString()=="2845005") &&
                current.GetProperty("bankOutRial").GetString()=="95003",
                "branch monthly comparison separates approved accrual expense from actual bank movement and withholds platform liabilities");
        }
        var globalToken=await signIn(globalUser.Id);
        using(var global=client(globalToken))
        using(var response=await global.GetAsync(financePath+monthQuery+"&scope=platform"))
        using(var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            var root=json.RootElement;
            var bank=root.GetProperty("reconciliation");
            check(response.IsSuccessStatusCode && root.GetProperty("canViewPlatform").GetBoolean() &&
                root.GetProperty("current").GetProperty("walletLiabilityRial").ValueKind==JsonValueKind.String &&
                bank.GetProperty("importedLines").GetInt64()==2 && bank.GetProperty("matchedLines").GetInt64()==1 &&
                bank.GetProperty("unmatchedNetRial").GetString()=="12109" &&
                !root.GetRawText().Contains(slot.ToString(),StringComparison.OrdinalIgnoreCase),
                "global finance reader sees closing liabilities and exact unmatched total without bank account identifiers");
        }


        var detailsQuery=monthQuery+"&view=documents";
        using(var response=await creditor.GetAsync(financePath+detailsQuery+"&center="+cost))
        using(var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            var rows=json.RootElement.GetProperty("rows").EnumerateArray().ToArray();
            check(response.IsSuccessStatusCode && rows.Length==2 &&
                rows.Any(r=>r.GetProperty("documentId").GetGuid()==automatic&&r.GetProperty("lineNumber").GetInt32()==1&&
                    r.GetProperty("signedRial").GetString()=="95003") &&
                rows.Any(r=>r.GetProperty("documentId").GetGuid()==browserItemId&&r.GetProperty("source").GetString()=="manual"&&
                    r.GetProperty("signedRial").GetString()=="2750002"),
                "Selected Persian month detail filters by cost center and separates exact journal and authorized manual lines");
        }
        using(var response=await creditor.GetAsync(financePath+detailsQuery+"&center="+otherCost))
        using(var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            check(response.IsSuccessStatusCode && json.RootElement.GetProperty("rows").GetArrayLength()==0 &&
                (await wrong.GetAsync(financePath+detailsQuery)).StatusCode==HttpStatusCode.NotFound &&
                (await creditor.GetAsync(financePath+monthQuery+"&center="+cost)).StatusCode==HttpStatusCode.BadRequest &&
                (await creditor.GetAsync(financePath+detailsQuery+"&center=invalid")).StatusCode==HttpStatusCode.BadRequest,
                "document drilldown excludes other costs, unauthorized sessions and malformed filters");
        }


        var xlsxPath=financePath+monthQuery+"&format=xlsx";
        var printPath=financePath+monthQuery+"&format=print";
        check((await anon.GetAsync(xlsxPath)).StatusCode==HttpStatusCode.Unauthorized &&
            (await wrong.GetAsync(printPath)).StatusCode==HttpStatusCode.NotFound &&
            (await creditor.GetAsync(xlsxPath+"&scope=platform")).StatusCode==HttpStatusCode.NotFound &&
            (await creditor.GetAsync(xlsxPath+"&center="+cost)).StatusCode==HttpStatusCode.BadRequest &&
            (await creditor.GetAsync(financePath+"?format=xlsx")).StatusCode==HttpStatusCode.BadRequest,
            "export reauthorizes the exact report month and scope and rejects mixed detail filters");
        using(var response=await creditor.GetAsync(xlsxPath))
        using(var archive=new System.IO.Compression.ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync())))
        {
            using var sheet=archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            var xml=System.Xml.Linq.XDocument.Load(sheet);
            System.Xml.Linq.XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore==true &&
                response.Content.Headers.ContentType?.MediaType=="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" &&
                xml.Descendants(ns+"sheetView").Single().Attribute("rightToLeft")?.Value=="1" &&
                xml.Descendants(ns+"v").Any(x=>x.Value=="2845005") &&
                !xml.Descendants(ns+"t").Any(x=>x.Value.Contains("کیف پول",StringComparison.Ordinal)) &&
                !xml.Descendants(ns+"f").Any(),
                "Persian XLSX preserves exact authorized monthly values and excludes platform-only and formula cells");
        }
        var adversarial=Kafe2.Application.RestaurantWeb.RestaurantFinanceExport.Xlsx("آزمون جدا",
            [new("=HYPERLINK(1)",1234567890123456789m,-9m)]);
        using(var archive=new System.IO.Compression.ZipArchive(new MemoryStream(adversarial)))
        using(var sheet=archive.GetEntry("xl/worksheets/sheet1.xml")!.Open())
        {
            var xml=System.Xml.Linq.XDocument.Load(sheet);
            System.Xml.Linq.XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            check(xml.Descendants(ns+"t").Any(x=>x.Value=="=HYPERLINK(1)") &&
                xml.Descendants(ns+"t").Any(x=>x.Value=="1234567890123456789") &&
                xml.Descendants(ns+"v").Any(x=>x.Value=="-9") && !xml.Descendants(ns+"f").Any(),
                "XLSX labels cannot become formulas and large amounts do not lose Excel precision");
        }
        using(var response=await creditor.GetAsync(printPath))
        {
            var html=WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            check(response.IsSuccessStatusCode&&response.Headers.CacheControl?.NoStore==true&&
                html.Contains("چاپ یا ذخیرهٔ PDF",StringComparison.Ordinal)&&html.Contains("2,845,005",StringComparison.Ordinal)&&
                !html.Contains("کیف پول",StringComparison.Ordinal),
                "same authorized month produces a private Persian print view with no broader financial data");
        }

        await financeBrowser(reviewerToken,false);
        await financeBrowser(globalToken,true);

        async Task<HttpStatusCode> Post(HttpClient target,object input,string? suppliedOrigin,string route=dataPath)
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,route){Content=JsonContent.Create(input)};
            if(suppliedOrigin is not null)request.Headers.TryAddWithoutValidation("Origin",suppliedOrigin);
            using var posted=await target.SendAsync(request);
            return posted.StatusCode;
        }
    }
}
