namespace Kafe2.Web;

internal static class PortalAvailability
{
    private const string Message = "ورود امن در این محیط فعلاً در دسترس نیست. می‌توانید بدون ورود نقشه را ببینید.";

    internal static IResult Unavailable() => Results.Problem(statusCode: 503, title: Message);

    internal static void MapUnavailable(RouteGroupBuilder group) =>
        group.MapMethods("/{**path}", ["GET", "POST"], (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return Unavailable();
        });

    private static string Fallback() =>
        $"<!doctype html><html lang=\"fa\" dir=\"rtl\"><head><meta charset=\"utf-8\">" +
        "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>ورود | کافه‌یاب</title></head>" +
        $"<body><main><h1>ورود به کافه‌یاب</h1><p role=\"status\">{Message}</p></main></body></html>";

    // Render the same first form with native disabled controls and no active scripts.
    internal static string Disabled(string page)
    {
        if (string.IsNullOrWhiteSpace(page)) return Fallback();
        var start = page.IndexOf("<form ", StringComparison.Ordinal);
        if (start < 0) return Fallback();
        var customer = page.AsSpan(start).StartsWith("<form id=\"portal-customer-phone\" method=\"post\" hidden>");
        if (!customer && !page.AsSpan(start).StartsWith("<form id=\"portal-form\" method=\"post\">")) return Fallback();
        var end = page.IndexOf("</form>", start, StringComparison.Ordinal);
        if (end < 0 || end != page.IndexOf("</form>", StringComparison.Ordinal)) return Fallback();
        var prefix = page[..start];
        var body = page[start..end];
        if (!prefix.Contains("<div class=\"role-auth\"><h1") || !prefix.Contains("</h1>") ||
            !prefix.Contains(customer ? "/ui13-customer.js" : "/ui13-organization.js") ||
            !body.Contains(customer ? "id=\"customer-mobile\"" : "id=\"portal-password\"") ||
            !body.Contains("type=\"submit\"") || body.IndexOf("<form", 1, StringComparison.OrdinalIgnoreCase) >= 0)
            return Fallback();
        var heading = page[..start]
            .Replace("<script defer src=\"/ui13-customer.js\"></script>", "")
            .Replace("<script defer src=\"/ui13-organization.js\"></script>", "")
            .Replace("<script defer src=\"/ui13-neighborhood-map.js\"></script>", "")
            .Replace("<script defer src=\"/ui13-manager-marketer-assignments.js\"></script>", "")
            .Replace("<script defer src=\"/ui13-manager-report-layout.js\"></script>", "")
            .Replace("<script type=\"module\" src=\"/ui13-brand.js\"></script>", "");
        if (heading.Contains("<script", StringComparison.OrdinalIgnoreCase) || body.Contains("<script", StringComparison.OrdinalIgnoreCase))
            return Fallback();
        var form = body.Replace("method=\"post\" hidden>", "method=\"post\">")
            .Replace("<input ", "<input disabled ").Replace("<button ", "<button disabled ");
        return heading + $"<p role=\"status\">{Message}</p><a href=\"/\">بازگشت به نقشه</a>" +
            form + "</form></div></section></main></body></html>";
    }
}
