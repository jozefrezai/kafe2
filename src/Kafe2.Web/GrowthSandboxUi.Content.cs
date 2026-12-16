using System.Globalization;
using System.Text.Json;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record ContentInput(string Action,string Kind,Guid? Revision,JsonElement? Payload);
    internal static async Task<IResult> Content(KafeDbContext core,Guid actor,string role,Guid city,ContentInput input,CancellationToken ct)
    {
        if(role!="Manager")return Results.StatusCode(403);
        if(input.Kind is not ("theme" or "page" or "banner" or "article" or "faq" or "supportPhone" or "layout" or "brand" or "noticeInbox" or "noticeSms")||input.Action is not ("list" or "draft" or "publish"))
            return Results.BadRequest();
        await using var db=Open(core);
        if(!await ContentAccess(db,actor,city,ct)) return Results.StatusCode(403);
        var theme=input.Kind=="theme";
        var key=input.Kind switch {
            "theme"=>"theme-preview","banner"=>"banner-growth-preview","article"=>"article-growth-preview",
            "faq"=>"faq-growth-preview","supportPhone"=>"support-phone","layout"=>VenueLayoutKey,"brand"=>VenueBrandKey,"noticeInbox"=>"sandbox-inbox-template","noticeSms"=>"sandbox-sms-template",_=>"seo-growth-preview"
        };
        var scope=db.Set<GrowthContentRevision>().AsNoTracking().Where(r=>r.CityId==city&&r.ContentKey==key&&r.IsTheme==theme);
        if(input.Action=="list")
        {
            var versions=await scope.OrderByDescending(r=>r.Revision).Take(20)
                .Select(r=>new {r.Id,r.Revision,r.Published,r.PayloadJson,r.SavedUtc}).ToListAsync(ct);
            return Results.Ok(new {preview=true,versions});
        }
        var writer=new SyntheticContentRevisionWriter(db,TimeProvider.System);
        if(input.Action=="draft")
        {
            if(input.Payload is not { ValueKind:JsonValueKind.Object } p || !Readable(p,input.Kind))return Results.BadRequest();
            return ContentOutcome(await writer.SaveDraftAsync(actor,city,key,theme,p.GetRawText(),ct));
        }
        if(input.Revision is not { } target || target==Guid.Empty)return Results.BadRequest();
        var payload=await scope.Where(r=>r.Id==target).Select(r=>r.PayloadJson).SingleOrDefaultAsync(ct);
        if(payload is null)return Results.NotFound();
        try{using var doc=JsonDocument.Parse(payload);if(!Readable(doc.RootElement,input.Kind))return Results.BadRequest();}
        catch(JsonException){return Results.BadRequest();}
        return ContentOutcome(await writer.PublishExistingAsync(actor,target,ct));
    }
    private static async Task<bool> ContentAccess(KafeGrowthDbContext db,Guid actor,Guid city,CancellationToken ct)=>
        await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
               WHERE s.UserId={actor} AND p.PermissionKey='Content.Publish' AND s.BranchId IS NULL
                     AND (s.CityId IS NULL OR s.CityId={city})
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct)==1;
    private static IResult ContentOutcome(SyntheticContentResult r)=>r.Outcome switch {
        SyntheticContentOutcome.SavedDraft or SyntheticContentOutcome.Published or SyntheticContentOutcome.Replayed =>
            Results.Ok(new {preview=true,id=r.Id,revision=r.Revision,status=r.Outcome.ToString()}),
        SyntheticContentOutcome.Forbidden=>Results.StatusCode(403),
        SyntheticContentOutcome.Missing=>Results.NotFound(),
        _=>Results.BadRequest()
    };
    private static bool Readable(JsonElement p,string kind)
    {
        if(p.ValueKind!=JsonValueKind.Object)return false;
        if(kind is "noticeInbox" or "noticeSms")
        {
            if(!p.TryGetProperty("body",out var template)||template.ValueKind!=JsonValueKind.String||
                template.GetString() is not {} body||string.IsNullOrWhiteSpace(body)||
                body.Length>(kind=="noticeSms"?120:500))return false;
            var leftovers=System.Text.RegularExpressions.Regex.Replace(body,@"\{\{(?:branch|date|amount)\}\}","");
            if(leftovers.Contains('{')||leftovers.Contains('}'))return false;
        }
        if(kind=="brand"&&ReadBrand(p) is null)return false;
        if(kind=="layout"&&ReadVenueLayout(p) is null)return false;
        if(kind=="supportPhone"&&(!p.TryGetProperty("body",out var phone)||phone.ValueKind!=JsonValueKind.String||
           phone.GetString() is not { Length: >=8 and <=16 } digits||digits[0]!='+'||digits[1] is <'1' or >'9'||
           !digits.AsSpan(1).ToString().All(char.IsAsciiDigit)))return false;
        if(kind!="theme")return p.TryGetProperty("title",out var a)&&a.ValueKind==JsonValueKind.String&&
            !string.IsNullOrWhiteSpace(a.GetString())&&a.GetString()!.Length<=130&&
            (!p.TryGetProperty("description",out var b)||b.ValueKind==JsonValueKind.String&&b.GetString()!.Length<=400);
        return Get("text",out var foreground)&&Get("background",out var background)&&Get("primary",out var primary)&&
            Contrast(foreground,background)>=4.5&&Contrast(primary,background)>=4.5;
        bool Get(string key,out string color)
        {
            color=p.TryGetProperty(key,out var item)&&item.ValueKind==JsonValueKind.String?item.GetString()??"":"";
            return color.Length==7&&color[0]=='#'&&color.AsSpan(1).ToString().All(char.IsAsciiHexDigit);
        }
    }
    private static double Contrast(string a,string b)
    {
        var x=Luma(a);var y=Luma(b);
        return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
    private static double Luma(string hex)
    {
        var values=new double[3];
        for(var i=0;i<3;i++){
            var linear=int.Parse(hex.AsSpan(1+i*2,2),NumberStyles.HexNumber,CultureInfo.InvariantCulture)/255.0;
            values[i]=linear<=.04045?linear/12.92:Math.Pow((linear+.055)/1.055,2.4);
        }
        return values[0]*.2126+values[1]*.7152+values[2]*.0722;
    }
}

