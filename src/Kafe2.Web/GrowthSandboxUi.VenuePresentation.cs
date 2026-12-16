using System.Text.Json;
using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    private const string VenueLayoutKey="venue-layout-preview";
    private const string VenueBrandKey="venue-brand-preview";
    private sealed record VenueSection(string Key,int Order,string LinkLabel);
    private sealed record VenueAppearance(string Text,string Background,string Primary,int Radius,string Font);
    private sealed record VenueBrand(string Logo,string Season,string Motion,int MapOpacity);
    private sealed record ReadyVenuePresentation(VenueSection[]? Sections,VenueAppearance? Theme,VenueBrand? Brand);

    private static VenueSection[]? ReadVenueLayout(JsonElement envelope)
    {
        if(envelope.ValueKind!=JsonValueKind.Object||!envelope.TryGetProperty("body",out var child)||
            child.ValueKind!=JsonValueKind.String||child.GetString() is not {Length:>0 and <=550} body)return null;
        try{
            using var json=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=2});
            var p=json.RootElement;
            if(p.ValueKind!=JsonValueKind.Object)return null;
            var names=p.EnumerateObject().Select(e=>e.Name).ToArray();
            if(names.Length!=6||names.Distinct(StringComparer.Ordinal).Count()!=6)return null;
            var sections=new List<VenueSection>();
            foreach(var section in new[]{"news","hours","faq"}){
                if(!p.TryGetProperty(section+"Order",out var order)||order.ValueKind!=JsonValueKind.Number||
                    !order.TryGetInt32(out var n)||n is <1 or >3||
                    !p.TryGetProperty(section+"Link",out var link)||link.ValueKind!=JsonValueKind.String||
                    link.GetString() is not {Length:<=48} label||label.Any(char.IsControl)||
                    label.Contains('<')||label.Contains('>'))return null;
                sections.Add(new(section,n,label.Trim()));
            }
            return sections.Select(x=>x.Order).Distinct().Count()!=3?null:sections.OrderBy(x=>x.Order).ToArray();
        }catch(JsonException){return null;}
    }

    private static VenueBrand? ReadBrand(JsonElement envelope)
    {
        if(envelope.ValueKind!=JsonValueKind.Object||!envelope.TryGetProperty("body",out var child)||
            child.ValueKind!=JsonValueKind.String||child.GetString() is not {Length:>0 and <=230} body)return null;
        try{
            using var json=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=2});
            var p=json.RootElement;
            if(p.ValueKind!=JsonValueKind.Object)return null;
            var properties=p.EnumerateObject().Select(e=>e.Name).ToArray();
            if(properties.Length!=4||properties.Distinct(StringComparer.Ordinal).Count()!=4)return null;
            var logo=Value("logo");var season=Value("season");var motion=Value("motion");
            if(logo is not ("none" or "letter" or "cup")||season is not ("none" or "nowruz" or "yalda")||
                motion is not ("off" or "fade")||!p.TryGetProperty("mapOpacity",out var n)||
                n.ValueKind!=JsonValueKind.Number||!n.TryGetInt32(out var strength)||strength is <40 or >100)return null;
            return new(logo,season,motion,strength);
            string? Value(string key)=>p.TryGetProperty(key,out var f)&&f.ValueKind==JsonValueKind.String?f.GetString():null;
        }catch(JsonException){return null;}
    }

    private static async Task<ReadyVenuePresentation> VenuePresentation(KafeGrowthDbContext db,Guid city,CancellationToken ct)
    {
        var records=await db.Set<GrowthContentRevision>().AsNoTracking()
            .Where(x=>x.CityId==city&&x.Published&&((x.ContentKey==VenueLayoutKey&&!x.IsTheme)||
                (x.ContentKey==VenueBrandKey&&!x.IsTheme)||(x.ContentKey=="theme-preview"&&x.IsTheme)))
            .Select(x=>new{x.ContentKey,x.PayloadJson}).Take(3).ToListAsync(ct);
        VenueSection[]? sections=null;
        VenueAppearance? theme=null;VenueBrand? brand=null;
        foreach(var x in records){
            try{
                using var json=JsonDocument.Parse(x.PayloadJson);
                var p=json.RootElement;
                if(x.ContentKey==VenueLayoutKey)sections=ReadVenueLayout(p);
                else if(x.ContentKey==VenueBrandKey)brand=ReadBrand(p);
                else if(Readable(p,"theme")){
                    var radius=p.TryGetProperty("radius",out var n)&&n.ValueKind==JsonValueKind.Number&&n.TryGetInt32(out var given)&&given is >=0 and <=32?given:16;
                    var font=p.TryGetProperty("font",out var f)&&f.ValueKind==JsonValueKind.String&&f.GetString()=="System"?"System":"Vazirmatn";
                    theme=new(p.GetProperty("text").GetString()!,p.GetProperty("background").GetString()!,p.GetProperty("primary").GetString()!,radius,font);
                }
            }catch(JsonException){/* Invalid persisted payload is never passed to the preview. */}
        }
        return new(sections,theme,brand);
    }
}
