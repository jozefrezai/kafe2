internal static partial class GrowthSandboxUi
{
    internal static void MapPreviewAssets(WebApplication app)
    {
        if(!Enabled)return;
        var root=Path.Combine(app.Environment.ContentRootPath,"PreviewAssets");
        foreach(var asset in new[] {
            (Name:"growth-v2.html",Mime:"text/html; charset=utf-8"),
            (Name:"growth-v2.css",Mime:"text/css; charset=utf-8"),
            (Name:"growth-v2.js",Mime:"text/javascript; charset=utf-8")
        })
        {
            app.MapGet("/"+asset.Name,(HttpContext http)=>
            {
                http.Response.Headers.CacheControl="no-store";
                var path=Path.Combine(root,asset.Name);
                return File.Exists(path)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ?
                    Results.File(path,asset.Mime) : Results.NotFound();
            });
        }
    }
}

