using System.Buffers.Binary;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariables().Keys.Cast<string>()
    .Any(k=>k.StartsWith("KAFE2_",StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("Run in a clean Windows LocalDB test process.");
const string area="/ui13/organization/manager";
const string path=area+"/appearance";
var dbName="Kafe2_Demo_"+Guid.NewGuid().ToString("N")[..12];
var conn=$@"Server=(localdb)\MSSQLLocalDB;Database={dbName};Integrated Security=true;TrustServerCertificate=true";
await using var db=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(conn).Options);
if(await db.Database.CanConnectAsync())throw new InvalidOperationException("Generated database already exists.");
int passed=0;
try{
    await db.Database.MigrateAsync();
    var dp=new EphemeralDataProtectionProvider();
    var hasher=new PasswordHasher<KafeUser>();
    var city=new City {Id=Guid.NewGuid(),Name="Appearance test city"};
    var global=NewActor();var local=NewActor();var marketer=NewActor();
    db.Add(city);
    foreach(var a in new[]{global,local,marketer}){
        var user=new KafeUser {Id=a.Id,UserName=a.Login,NormalizedUserName=a.Login,
            TwoFactorEnabled=true,SecurityStamp=Guid.NewGuid().ToString("N")};
        user.PasswordHash=hasher.HashPassword(user,a.Password);
        db.Add(user);
    }
    await db.SaveChangesAsync();
    foreach(var p in new[]{"Branch.Admission","Branch.RegisterMarketer","Content.Publish"})
        if(!await db.Set<Permission>().AnyAsync(x=>x.Key==p))db.Add(new Permission {Key=p});
    Grants(global,null,"Branch.Admission","Content.Publish");
    Grants(local,city.Id,"Branch.Admission","Content.Publish");
    Grants(marketer,null,"Branch.RegisterMarketer","Content.Publish");
    await db.SaveChangesAsync();
    foreach(var a in new[]{global,local,marketer}){
        var secret=OrganizationSessions.ProtectProvisionedSecret(dp,a.Id,a.Secret);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
          INSERT dbo.OrganizationMfa(UserId,ProtectedSecret,LastCounter,FailedCount)
          VALUES ({a.Id},{secret},-1,0)
          """);
    }
    var auditCount=await db.Set<AuditRecord>().CountAsync();
    await using var app=new PreviewFactory(conn,dp);
    using var anon=Client(app);using var manager=Client(app);using var region=Client(app);using var staff=Client(app);
    Check((await anon.GetStringAsync("/admin/login")).Contains("id=\"portal-form\""),"ordinary manager entry");
    Check((await anon.GetAsync(path+"/options")).StatusCode==HttpStatusCode.Unauthorized,"guest denied");
    await SignIn(manager,area,global);await SignIn(region,area,local);
    await SignIn(staff,"/ui13/organization/marketer",marketer);
    Check((await staff.GetAsync(path+"/options")).StatusCode==HttpStatusCode.Unauthorized,"marketer with Publish denied by Manager role");
    Check((await region.GetAsync(path+"/options")).StatusCode==HttpStatusCode.Forbidden,"regional manager cannot preview central appearance");
    Check((await region.PostAsJsonAsync(path+"/preview",new{surface="owner",palette="amber"})).StatusCode==HttpStatusCode.Forbidden,
        "regional manager cannot preview by direct request");
    using var options=await manager.GetAsync(path+"/options");
    Check(options.StatusCode==HttpStatusCode.OK && options.Headers.CacheControl is {NoStore:true,Private:true},"options private, no-store");
    var items=await options.Content.ReadFromJsonAsync<JsonElement>();
    Check(items.GetProperty("surfaces").GetArrayLength()==4 && items.GetProperty("palettes").EnumerateArray().Select(p=>p.GetString()).SequenceEqual(
        new[]{"amber","blackgold","cyan","emerald","espresso","ocean","orange","plum","slate"}) &&
        items.GetProperty("defaultPalette").GetString()=="ocean" && !items.GetProperty("persisted").GetBoolean(),"options allowlist");
    foreach(var surface in new[]{"manager","marketer","owner","customer"}){
        using var r=await manager.PostAsJsonAsync(path+"/preview",new{surface,palette="amber"});
        Check(r.StatusCode==HttpStatusCode.OK && r.Headers.CacheControl is {NoStore:true,Private:true},"preview metadata");
        var preview=await r.Content.ReadFromJsonAsync<JsonElement>();
        Check(preview.GetProperty("surface").GetString()==surface &&
            preview.GetProperty("palette").GetProperty("light").GetProperty("primary").GetString()=="#92400E" &&
            !preview.GetProperty("persisted").GetBoolean(),"role-specific transient preview");
    }
    Check((await manager.PostAsJsonAsync(path+"/preview",new{surface="unknown",palette="amber"})).StatusCode==HttpStatusCode.BadRequest,"invalid surface");
    Check((await manager.PostAsJsonAsync(path+"/preview",new{surface="manager",palette="url(fake)"})).StatusCode==HttpStatusCode.BadRequest,"invalid palette");
    using var wrongOrigin=new HttpRequestMessage(HttpMethod.Post,path+"/preview"){Content=JsonContent.Create(new{surface="manager",palette="amber"})};
    wrongOrigin.Headers.Add("Origin","https://invalid.local");
    Check((await manager.SendAsync(wrongOrigin)).StatusCode==HttpStatusCode.Forbidden,"origin rejected");
    Check(await db.Set<AuditRecord>().CountAsync()==auditCount,"no persistence/audit impact from transient preview or session operations");

    const string publicAppearance="/ui13/appearance/";
    var surfaces=new[]{"manager","marketer","owner","customer"};
    var zero=new{surface="owner",palette="amber",revision=0};
    foreach(var surface in surfaces)
        await CheckSetting(await anon.GetAsync(publicAppearance+surface),surface,"ocean",0,"public default and preview isolation");
    Check((await anon.GetAsync(path+"/settings")).StatusCode==HttpStatusCode.Unauthorized,"guest cannot read manager settings");
    Check((await anon.PostAsJsonAsync(path+"/save",zero)).StatusCode==HttpStatusCode.Unauthorized,"guest cannot save");
    Check((await staff.PostAsJsonAsync(path+"/save",zero)).StatusCode==HttpStatusCode.Unauthorized,"marketer with Publish cannot save");
    Check((await region.GetAsync(path+"/settings")).StatusCode==HttpStatusCode.Forbidden,"regional manager cannot read manager settings");
    Check((await region.PostAsJsonAsync(path+"/save",zero)).StatusCode==HttpStatusCode.Forbidden,"regional manager cannot save");
    Check((await region.PostAsJsonAsync(path+"/reset",new{surface="owner",revision=0})).StatusCode==HttpStatusCode.Forbidden,"regional manager cannot reset");
    using(var crossOrigin=new HttpRequestMessage(HttpMethod.Post,path+"/save"){Content=JsonContent.Create(zero)}){
        crossOrigin.Headers.Add("Origin","https://invalid.local");
        Check((await manager.SendAsync(crossOrigin)).StatusCode==HttpStatusCode.Forbidden,"cross-origin save rejected");
    }
    Check((await manager.PostAsJsonAsync(path+"/save",new{surface="unknown",palette="amber",revision=0})).StatusCode==HttpStatusCode.BadRequest,"save rejects invalid surface");
    Check((await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="url(fake)",revision=0})).StatusCode==HttpStatusCode.BadRequest,"save rejects invalid palette");
    Check((await manager.PostAsJsonAsync(path+"/preview",new{surface="owner",palette="amber",readability="unknown"})).StatusCode==HttpStatusCode.BadRequest,"invalid readability preview");
    Check((await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="amber",revision=0,readability="unknown"})).StatusCode==HttpStatusCode.BadRequest,"invalid readability save");
    using(var oldStyle=await anon.GetAsync(publicAppearance+"owner")){
        Check((await oldStyle.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("readability").GetString()=="standard","default readability");
    }
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="amber",revision=0,readability="spacious"}),"owner","amber",1,"authorized save");
    using(var ownerLook=await anon.GetAsync(publicAppearance+"owner"))
        Check((await ownerLook.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("readability").GetString()=="spacious","readability saved for the selected role only");
    using(var marketerLook=await anon.GetAsync(publicAppearance+"marketer"))
        Check((await marketerLook.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("readability").GetString()=="standard","marketer unaffected");
    Check((await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="ocean",revision=0})).StatusCode==HttpStatusCode.Conflict,"stale save rejected");
    Check((await manager.PostAsJsonAsync(path+"/reset",new{surface="owner",revision=0})).StatusCode==HttpStatusCode.Conflict,"stale reset rejected");
    using(var settings=await manager.GetAsync(path+"/settings")){
        Check(settings.StatusCode==HttpStatusCode.OK && settings.Headers.CacheControl is {NoStore:true,Private:true},"settings private, no-store");
        var list=(await settings.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("settings").EnumerateArray().ToArray();
        Check(list.Length==4 && surfaces.All(s=>list.Any(row=>Matches(row,s,s=="owner"?"amber":"ocean",s=="owner"?1:0))),
            "manager settings show all four isolated surfaces");
    }
    await using(var freshApp=new PreviewFactory(conn,dp)){
        using var visitor=Client(freshApp);
        await CheckSetting(await visitor.GetAsync(publicAppearance+"owner"),"owner","amber",1,"saved palette survives new host and session");
        foreach(var surface in surfaces.Where(s=>s!="owner"))
            await CheckSetting(await visitor.GetAsync(publicAppearance+surface),surface,"ocean",0,"other surfaces unaffected by save");
    }
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="cyan",revision=1}),"owner","cyan",2,"older palette-only caller still works");
    using(var afterLegacy=await anon.GetAsync(publicAppearance+"owner"))
        Check((await afterLegacy.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("readability").GetString()=="spacious","older caller preserves readability");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/reset",new{surface="owner",revision=2}),"owner","ocean",3,"authorized reset");
    await CheckSetting(await anon.GetAsync(publicAppearance+"owner"),"owner","ocean",3,"reset visible to another session");
    using(var afterReset=await anon.GetAsync(publicAppearance+"owner"))
        Check((await afterReset.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("readability").GetString()=="standard","reset restores default readability");
    var nextRevision=3;
    foreach(var palette in new[]{"orange","espresso","blackgold"}){
        using var temp=await manager.PostAsJsonAsync(path+"/preview",new{surface="owner",palette});
        Check(temp.IsSuccessStatusCode &&
            !(await temp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("persisted").GetBoolean(),
            "new theme can be previewed without persistence");
        await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette,revision=nextRevision}),
            "owner",palette,++nextRevision,"new theme saved in the selected role");
        await CheckSetting(await anon.GetAsync(publicAppearance+"owner"),"owner",palette,nextRevision,"new theme readable cross-session");
        await CheckSetting(await anon.GetAsync(publicAppearance+"customer"),"customer","ocean",0,"other role unchanged");
    }
    // Keep saved user choices intact on downgrade, then verify the explicit reset path.
    Check((await manager.PostAsJsonAsync(path+"/preview",new{surface="owner",palette="ocean",geometry="css(unsafe)"})).StatusCode
        ==HttpStatusCode.BadRequest,"invalid geometry preview rejected");
    Check((await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="ocean",geometry="css(unsafe)",revision=nextRevision})).StatusCode
        ==HttpStatusCode.BadRequest,"invalid geometry save rejected");
    using(var previewShape=await manager.PostAsJsonAsync(path+"/preview",new{surface="owner",palette="ocean",geometry="soft"})){
        Check(previewShape.IsSuccessStatusCode &&
            (await previewShape.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("geometry").GetString()=="soft","valid geometry preview");
    }
    await ExpectGeometry("owner","standard");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",geometry="soft",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"save soft geometry");
    await ExpectGeometry("owner","soft");await ExpectGeometry("customer","standard");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"older client preserves geometry");
    await ExpectGeometry("owner","soft");

    async Task ExpectGeometry(string surface,string expected){
        using var r=await anon.GetAsync(publicAppearance+surface);
        Check(r.IsSuccessStatusCode && (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("geometry").GetString()==expected,
            "geometry verified on a separate role read");
    }
    const string geometryMigration="20261220123000_AddUi13AppearanceGeometry";
    foreach(var endpoint in new[]{"preview","save"}){
        if(endpoint=="preview")
            Check((await manager.PostAsJsonAsync(path+"/"+endpoint,new{surface="owner",palette="ocean",fontFamily="url(unsafe)",textSize="large"})).StatusCode
                ==HttpStatusCode.BadRequest,"unknown font rejected");
        else
            Check((await manager.PostAsJsonAsync(path+"/"+endpoint,new{surface="owner",palette="ocean",fontFamily="system",textSize="800%",revision=nextRevision})).StatusCode
                ==HttpStatusCode.BadRequest,"arbitrary text size rejected");
    }
    using(var previewType=await manager.PostAsJsonAsync(path+"/preview",new{surface="owner",palette="ocean",fontFamily="system",textSize="large"})){
        Check(previewType.IsSuccessStatusCode &&
            TypographyMatches(await previewType.Content.ReadFromJsonAsync<JsonElement>(),"system","large"),"valid typography preview");
    }
    await ExpectTypography("owner","vazir","standard");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",fontFamily="system",textSize="large",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"save typography");
    await ExpectTypography("owner","system","large");
    await ExpectTypography("customer","vazir","standard");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"legacy save preserves typography");
    await ExpectTypography("owner","system","large");
    var rejectedFontDowngrade=false;
    try{await db.Database.MigrateAsync(geometryMigration);}
    catch(Microsoft.Data.SqlClient.SqlException ex) when(ex.Number==51018){rejectedFontDowngrade=true;}
    Check(rejectedFontDowngrade,"downgrade protects nondefault typography");
    await db.Database.MigrateAsync();
    await ExpectTypography("owner","system","large");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",fontFamily="vazir",textSize="standard",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"explicit default typography does not reset geometry");
    await ExpectGeometry("owner","soft");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="customer",palette="ocean",fontFamily="system",textSize="large",revision=0}),
        "customer","ocean",1,"save customer typography separately");
    await ExpectTypography("customer","system","large");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/reset",new{surface="customer",revision=1}),
        "customer","ocean",2,"reset restores typography defaults");
    await ExpectTypography("customer","vazir","standard");

    const string typographyMigration="20261220124000_AddUi13AppearanceTypography";
    using(var denied=await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",effects="blur(99px)",revision=nextRevision})){
        Check(denied.StatusCode==HttpStatusCode.BadRequest,"arbitrary visual effects rejected");
    }
    await ExpectEffects("owner","none");
    foreach(var preset in new[]{"motion","glass","both"}){
        using var temp=await manager.PostAsJsonAsync(path+"/preview",new{surface="owner",palette="blackgold",effects=preset});
        var result=await temp.Content.ReadFromJsonAsync<JsonElement>();
        Check(temp.IsSuccessStatusCode && result.GetProperty("effects").GetString()==preset && !result.GetProperty("persisted").GetBoolean(),
            "allowed visual effect preview does not persist");
        await ExpectEffects("owner","none");
    }
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",effects="both",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"save visual effects per role");
    await ExpectEffects("owner","both");await ExpectEffects("customer","none");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"omitted effects preserve stored value");
    var rejectedEffectsDowngrade=false;
    try{await db.Database.MigrateAsync(typographyMigration);}
    catch(Microsoft.Data.SqlClient.SqlException ex) when(ex.Number==51019){rejectedEffectsDowngrade=true;}
    Check(rejectedEffectsDowngrade,"downgrade protects nondefault visual effects");
    await db.Database.MigrateAsync();
    await ExpectEffects("owner","both");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/reset",new{surface="owner",revision=nextRevision}),
        "owner","ocean",++nextRevision,"reset restores effects defaults");
    await ExpectEffects("owner","none");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",geometry="soft",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"reselect geometry for existing downgrade regression");

    const string effectsMigration="20261220130500_AddUi13AppearanceEffects";
    foreach(var payload in new object[]{
        new{surface="owner",palette="ocean",storyPreset="<b>unsafe</b>"},
        new{surface="owner",palette="ocean",markPreset="https://invalid.example/logo.svg"},
        new{surface="owner",palette="ocean",loginSlogan="unrecognized free text"}}){
        using var rejected=await manager.PostAsJsonAsync(path+"/preview",payload);
        Check(rejected.StatusCode==HttpStatusCode.BadRequest,"only built-in identity choices accepted");
    }
    await ExpectIdentity("owner","standard","standard");
    using(var temp=await manager.PostAsJsonAsync(path+"/preview",new{surface="owner",palette="blackgold",storyPreset="welcome",markPreset="monogram"})){
        var result=await temp.Content.ReadFromJsonAsync<JsonElement>();
        Check(temp.IsSuccessStatusCode && IdentityMatches(result,"welcome","monogram") && !result.GetProperty("persisted").GetBoolean(),
            "show built-in copy and mark without saving");
    }
    await ExpectIdentity("owner","standard","standard");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",storyPreset="bushehr",markPreset="monogram",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"save login identity per role");
    await ExpectIdentity("owner","bushehr","monogram");await ExpectIdentity("customer","standard","standard");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",storyPreset="welcome",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"omitted mark retains previously saved value");
    await ExpectIdentity("owner","welcome","monogram");
    var rejectedIdentityDowngrade=false;
    try{await db.Database.MigrateAsync(effectsMigration);}
    catch(Microsoft.Data.SqlClient.SqlException ex) when(ex.Number==51020){rejectedIdentityDowngrade=true;}
    Check(rejectedIdentityDowngrade,"downgrade protects nondefault login identity");
    await db.Database.MigrateAsync();
    await ExpectIdentity("owner","welcome","monogram");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/reset",new{surface="owner",revision=nextRevision}),
        "owner","ocean",++nextRevision,"reset restores original login identity");
    await ExpectIdentity("owner","standard","standard");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",geometry="soft",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"reselect geometry for existing downgrade regression");

    const string identityMigration="20261220132000_AddUi13AppearanceLoginIdentity";
    foreach(var payload in new object[]{
        new{surface="owner",palette="ocean",artPreset="https://invalid.example/photo.png"},
        new{surface="owner",palette="ocean",artPreset="data:image/svg+xml,<svg/>"},
        new{surface="owner",palette="ocean",artUrl="/media/unapproved"}}){
        using var rejected=await manager.PostAsJsonAsync(path+"/preview",payload);
        Check(rejected.StatusCode==HttpStatusCode.BadRequest,"only allowlisted local login illustrations accepted");
    }
    await ExpectArt("owner","none");
    foreach(var preset in new[]{"coast","coffee"}){
        using var temp=await manager.PostAsJsonAsync(path+"/preview",new{surface="owner",palette="blackgold",artPreset=preset});
        var result=await temp.Content.ReadFromJsonAsync<JsonElement>();
        Check(temp.IsSuccessStatusCode && result.GetProperty("artPreset").GetString()==preset && !result.GetProperty("persisted").GetBoolean(),
            "allowed login art preview is not persisted");
        await ExpectArt("owner","none");
    }
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",artPreset="coffee",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"save login art per role");
    await ExpectArt("owner","coffee");await ExpectArt("customer","none");await ExpectArt("manager","none");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"omitted art retains saved preset");
    await ExpectArt("owner","coffee");
    var rejectedArtDowngrade=false;
    try{await db.Database.MigrateAsync(identityMigration);}
    catch(Microsoft.Data.SqlClient.SqlException ex) when(ex.Number==51021){rejectedArtDowngrade=true;}
    Check(rejectedArtDowngrade,"downgrade protects nondefault login art");
    await db.Database.MigrateAsync();
    await ExpectArt("owner","coffee");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/reset",new{surface="owner",revision=nextRevision}),
        "owner","ocean",++nextRevision,"reset restores no decorative art");
    await ExpectArt("owner","none");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",geometry="soft",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"reselect geometry for existing downgrade regression");

    const string artMigration="20261220135000_AddUi13AppearanceLoginArt";
    const string iconAsset="/ui13-login-icon-cup.svg";
    var orgPortal=typeof(GoogleMapMarketGate).Assembly.GetType("Kafe2.Web.Ui13OrganizationPortal",throwOnError:true)!;
    var isAsset=orgPortal.GetMethod("IsAsset",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
    bool InProof(string url)=>(bool)isAsset.Invoke(null,new object[]{new Microsoft.AspNetCore.Http.PathString(url)})!;
    Check(InProof(iconAsset)&&!InProof(iconAsset+".bak")&&!InProof("/sub"+iconAsset),"guard permits only the exact bundled favicon path");
    using(var svg=await anon.GetAsync(iconAsset)){
        var body=await svg.Content.ReadAsStringAsync();
        Check(svg.IsSuccessStatusCode&&svg.Content.Headers.ContentType?.MediaType=="image/svg+xml"&&
            body.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\"",StringComparison.Ordinal) &&
            !body.Contains("<script",StringComparison.OrdinalIgnoreCase)&&!body.Contains("href=",StringComparison.OrdinalIgnoreCase),
            "static favicon served as bundled inert SVG");
    }
    foreach(var payload in new object[]{
        new{surface="owner",palette="ocean",tabIconPreset="https://invalid.example/icon.svg"},
        new{surface="owner",palette="ocean",tabIconPreset="data:image/svg+xml,<svg/>"},
        new{surface="owner",palette="ocean",iconPath="/sub/unknown.svg"}}){
        using var rejected=await manager.PostAsJsonAsync(path+"/preview",payload);
        Check(rejected.StatusCode==HttpStatusCode.BadRequest,"only reviewed bundled tab icon ids accepted");
    }
    await ExpectTabIcon("owner","standard","standard");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",markPreset="monogram",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"login mark selected independently");
    using(var temp=await manager.PostAsJsonAsync(path+"/preview",new{surface="owner",palette="blackgold",markPreset="monogram",tabIconPreset="cup"})){
        var result=await temp.Content.ReadFromJsonAsync<JsonElement>();
        Check(temp.IsSuccessStatusCode && result.GetProperty("tabIconPreset").GetString()=="cup" && result.GetProperty("markPreset").GetString()=="monogram" && !result.GetProperty("persisted").GetBoolean(),
            "allowed favicon preview does not persist or replace the mark");
    }
    await ExpectTabIcon("owner","standard","monogram");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",tabIconPreset="cup",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"save favicon independently");
    await ExpectTabIcon("owner","cup","monogram");
    foreach(var other in new[]{"customer","manager","marketer"})await ExpectTabIcon(other,"standard","standard");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",markPreset="standard",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"changing mark keeps saved favicon");
    await ExpectTabIcon("owner","cup","standard");
    var rejectedTabIconDowngrade=false;
    try{await db.Database.MigrateAsync(artMigration);}
    catch(Microsoft.Data.SqlClient.SqlException ex) when(ex.Number==51022){rejectedTabIconDowngrade=true;}
    Check(rejectedTabIconDowngrade,"downgrade protects nondefault tab icon");
    await db.Database.MigrateAsync();
    await ExpectTabIcon("owner","cup","standard");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/reset",new{surface="owner",revision=nextRevision}),
        "owner","ocean",++nextRevision,"reset restores default tab icon");
    await ExpectTabIcon("owner","standard","standard");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",geometry="soft",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"reselect geometry for existing downgrade regression");

    const string tabIconMigration="20261220140900_AddUi13AppearanceTabIcon";
    foreach(var payload in new object[]{
        new{surface="owner",palette="ocean",primaryPreset="#001122"},
        new{surface="owner",palette="ocean",accentPreset="url(unsafe)"},
        new{surface="owner",palette="ocean",accent="#00ff00"}}){
        using var rejected=await manager.PostAsJsonAsync(path+"/preview",payload);
        Check(rejected.StatusCode==HttpStatusCode.BadRequest,"only reviewed preset color ids accepted");
    }
    await ExpectColors("owner","base","base");
    using(var temp=await manager.PostAsJsonAsync(path+"/preview",new{surface="owner",palette="espresso",primaryPreset="emerald",accentPreset="plum"})){
        var r=await temp.Content.ReadFromJsonAsync<JsonElement>();
        Check(temp.IsSuccessStatusCode && r.GetProperty("primaryPreset").GetString()=="emerald" && r.GetProperty("accentPreset").GetString()=="plum" && !r.GetProperty("persisted").GetBoolean(),
            "allowed primary and accent preview without persistence");
        var p=r.GetProperty("palette");var a=r.GetProperty("accent");
        Check(p.GetProperty("id").GetString()=="espresso" && p.GetProperty("light").GetProperty("background").GetString()=="#FAF4EC"
            && p.GetProperty("light").GetProperty("primary").GetString()=="#065F46"
            && p.GetProperty("dark").GetProperty("primary").GetString()=="#6EE7B7"
            && a.GetProperty("light").GetProperty("color").GetString()=="#6B21A8"
            && a.GetProperty("dark").GetProperty("color").GetString()=="#D8B4FE","base surfaces remain and both modes receive stock color pairs");
    }
    await ExpectColors("owner","base","base");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="espresso",primaryPreset="emerald",accentPreset="plum",revision=nextRevision}),
        "owner","espresso",++nextRevision,"save both independent colors");
    await ExpectColors("owner","emerald","plum");
    foreach(var other in new[]{"customer","manager","marketer"})await ExpectColors(other,"base","base");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="espresso",primaryPreset="amber",revision=nextRevision}),
        "owner","espresso",++nextRevision,"changing primary does not alter accent");
    await ExpectColors("owner","amber","plum");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"legacy base palette save preserves both overrides");
    await ExpectColors("owner","amber","plum");
    var rejectedColorDowngrade=false;
    try{await db.Database.MigrateAsync(tabIconMigration);}
    catch(Microsoft.Data.SqlClient.SqlException ex) when(ex.Number==51023){rejectedColorDowngrade=true;}
    Check(rejectedColorDowngrade,"downgrade protects nondefault color overrides");
    await ExpectColors("owner","amber","plum");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/reset",new{surface="owner",revision=nextRevision}),
        "owner","ocean",++nextRevision,"reset restores both colors from the original palette");
    await ExpectColors("owner","base","base");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="blackgold",geometry="soft",revision=nextRevision}),
        "owner","blackgold",++nextRevision,"reselect geometry for existing downgrade regression");

    async Task ExpectColors(string surface,string primary,string accent){
        using var r=await anon.GetAsync(publicAppearance+surface);
        var obj=await r.Content.ReadFromJsonAsync<JsonElement>();
        Check(r.IsSuccessStatusCode&&obj.GetProperty("primaryPreset").GetString()==primary&&obj.GetProperty("accentPreset").GetString()==accent,
            "role palette overrides independently verified");
    }
    async Task ExpectTabIcon(string surface,string icon,string mark){
        using var r=await anon.GetAsync(publicAppearance+surface);
        var row=await r.Content.ReadFromJsonAsync<JsonElement>();
        Check(r.IsSuccessStatusCode&&row.GetProperty("tabIconPreset").GetString()==icon&&row.GetProperty("markPreset").GetString()==mark,
            "role favicon and on-page mark independently verified");
    }
    async Task ExpectArt(string surface,string expected){
        using var r=await anon.GetAsync(publicAppearance+surface);
        Check(r.IsSuccessStatusCode && (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("artPreset").GetString()==expected,
            "role login art verified on separate public read");
    }
    async Task ExpectIdentity(string surface,string story,string mark){
        using var r=await anon.GetAsync(publicAppearance+surface);
        Check(r.IsSuccessStatusCode && IdentityMatches(await r.Content.ReadFromJsonAsync<JsonElement>(),story,mark),
            "role login identity verified on separate public read");
    }
    static bool IdentityMatches(JsonElement row,string story,string mark)=>
        row.GetProperty("storyPreset").GetString()==story && row.GetProperty("markPreset").GetString()==mark;

    async Task ExpectEffects(string surface,string expected){
        using var r=await anon.GetAsync(publicAppearance+surface);
        Check(r.IsSuccessStatusCode && (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("effects").GetString()==expected,
            "visual effects verified on separate role read");
    }
    async Task ExpectTypography(string surface,string family,string size){
        using var r=await anon.GetAsync(publicAppearance+surface);
        Check(r.IsSuccessStatusCode && TypographyMatches(await r.Content.ReadFromJsonAsync<JsonElement>(),family,size),
            "typography verified on separate role read");
    }
    static bool TypographyMatches(JsonElement row,string family,string size)=>
        row.GetProperty("fontFamily").GetString()==family && row.GetProperty("textSize").GetString()==size;
    const string previousMigration="20261220120400_AddUi13RequestedPalettes";
    var rejectedDowngrade=false;
    try{await db.Database.MigrateAsync(previousMigration);}
    catch(Microsoft.Data.SqlClient.SqlException ex) when(ex.Number==51017){rejectedDowngrade=true;}
    Check(rejectedDowngrade,"downgrade rejects nondefault geometry without deleting it");
    // EF may commit a newer default-only migration down before an older migration rejects.
    await db.Database.MigrateAsync();
    await CheckSetting(await anon.GetAsync(publicAppearance+"owner"),"owner","blackgold",nextRevision,"downgrade rejection preserves selection");
    await CheckSetting(await manager.PostAsJsonAsync(path+"/reset",new{surface="owner",revision=nextRevision}),
        "owner","ocean",nextRevision+1,"reset after selecting a new theme");
    Check((await manager.PostAsJsonAsync(area+"/signout",new{})).StatusCode==HttpStatusCode.NoContent &&
        (await manager.GetAsync(path+"/options")).StatusCode==HttpStatusCode.Unauthorized,"post-exit preview forbidden");
    Check((await manager.PostAsJsonAsync(path+"/save",new{surface="owner",palette="amber",revision=2})).StatusCode==HttpStatusCode.Unauthorized,
        "signed-out manager cannot save");
    await ExpectGeometry("owner","standard");
    await db.Database.MigrateAsync(previousMigration);
    Check(!(await db.Database.GetAppliedMigrationsAsync()).Contains("20261220123000_AddUi13AppearanceGeometry"),"reset allows geometry downgrade");
    await db.Database.MigrateAsync();
    await CheckSetting(await anon.GetAsync(publicAppearance+"owner"),"owner","ocean",nextRevision+1,"re-upgrade preserves role data and revision");
    await ExpectGeometry("owner","standard");
    await ExpectTypography("owner","vazir","standard");
    await ExpectEffects("owner","none");
    await ExpectIdentity("owner","standard","standard");
    await ExpectArt("owner","none");
    await ExpectTabIcon("owner","standard","standard");
    await ExpectColors("owner","base","base");
    Console.WriteLine($"PASS 04-B ordinary authenticated appearance preview and persistence: {passed} checks");

    async Task CheckSetting(HttpResponseMessage response,string surface,string palette,long revision,string note){
        using(response){
            if(response.StatusCode!=HttpStatusCode.OK)throw new InvalidOperationException($"{note}: got {response.StatusCode}");
            Check(Matches(await response.Content.ReadFromJsonAsync<JsonElement>(),surface,palette,revision),note);
        }
    }

    static bool Matches(JsonElement row,string surface,string palette,long revision)=>
        row.GetProperty("surface").GetString()==surface && row.GetProperty("palette").GetProperty("id").GetString()==palette &&
        row.GetProperty("revision").GetInt64()==revision;

    void Grants(Actor a,Guid? cityId,params string[] permissions){
        var role=new IdentityRole<Guid>{Id=Guid.NewGuid()};
        db.AddRange(role,new ScopedRoleAssignment{Id=Guid.NewGuid(),RoleId=role.Id,UserId=a.Id,CityId=cityId});
        foreach(var p in permissions)db.Add(new RolePermission{RoleId=role.Id,PermissionKey=p});
    }
    void Check(bool state,string note){if(!state)throw new InvalidOperationException(note);passed++;}
}
finally{await db.Database.EnsureDeletedAsync();Console.WriteLine("Only this run's generated LocalDB removed.");}

static Actor NewActor()=>new(Guid.NewGuid(),Guid.NewGuid().ToString("N").ToUpperInvariant(),
    Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),RandomNumberGenerator.GetBytes(20));
static HttpClient Client(PreviewFactory app){
    var client=app.CreateClient(new WebApplicationFactoryClientOptions{BaseAddress=new Uri("https://localhost"),AllowAutoRedirect=false});
    client.DefaultRequestHeaders.Add("Origin","https://localhost");
    return client;
}
static async Task SignIn(HttpClient client,string role,Actor a){
    Span<byte> data=stackalloc byte[8];
    BinaryPrimitives.WriteInt64BigEndian(data,DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30);
    var digest=HMACSHA1.HashData(a.Secret,data);
    var index=digest[^1]&15;
    var code=((BinaryPrimitives.ReadUInt32BigEndian(digest.AsSpan(index,4))&0x7fffffffu)%1_000_000)
        .ToString("D6",System.Globalization.CultureInfo.InvariantCulture);
    CryptographicOperations.ZeroMemory(digest);
    if((await client.PostAsJsonAsync(role+"/signin",new{a.Login,a.Password,code})).StatusCode!=HttpStatusCode.NoContent)
        throw new InvalidOperationException("Synthetic sign in failed.");
}
sealed record Actor(Guid Id,string Login,string Password,byte[] Secret);
sealed class PreviewFactory(string connection,IDataProtectionProvider protector):WebApplicationFactory<GoogleMapMarketGate>{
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
