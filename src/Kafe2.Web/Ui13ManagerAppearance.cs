using System.Text.Json.Serialization;
using Kafe2.Domain;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Allowlisted shared branding; writes need platform-wide manager permission.</summary>
internal static class Ui13ManagerAppearance
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record PreviewRequest(string? Surface, string? Palette, string? Readability, string? Geometry, string? FontFamily, string? TextSize, string? Effects, string? StoryPreset, string? MarkPreset, string? ArtPreset, string? TabIconPreset, string? PrimaryPreset, string? AccentPreset);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record SaveRequest(string? Surface, string? Palette, int? Revision, string? Readability, string? Geometry, string? FontFamily, string? TextSize, string? Effects, string? StoryPreset, string? MarkPreset, string? ArtPreset, string? TabIconPreset, string? PrimaryPreset, string? AccentPreset);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ResetRequest(string? Surface, int? Revision);
    private sealed record Stored(string Surface, string Palette, int Revision, string Readability, string Geometry, string FontFamily, string TextSize, string Effects, string StoryPreset, string MarkPreset, string ArtPreset, string TabIconPreset, string PrimaryPreset, string AccentPreset);
    private static readonly string[] Surfaces = ["manager", "marketer", "owner", "customer"];

    private static readonly string[] ReadabilityOptions = ["standard", "spacious"];
    private static bool ValidReadability(string? value) => value is null || ReadabilityOptions.Contains(value, StringComparer.Ordinal);

    private static readonly string[] Geometries = ["standard", "soft", "flat"];
    private static bool ValidGeometry(string? value) => value is null || Geometries.Contains(value, StringComparer.Ordinal);

    private static readonly string[] FontFamilies = ["vazir", "system"];
    private static readonly string[] TextSizes = ["standard", "large"];
    private static bool ValidTypography(string? family, string? size) =>
        (family is null || FontFamilies.Contains(family, StringComparer.Ordinal)) &&
        (size is null || TextSizes.Contains(size, StringComparer.Ordinal));

    private static readonly string[] EffectsOptions = ["none", "motion", "glass", "both"];
    private static bool ValidEffects(string? value) => value is null || EffectsOptions.Contains(value, StringComparer.Ordinal);

    private static readonly string[] StoryPresets = ["standard", "welcome", "bushehr"];
    private static readonly string[] MarkPresets = ["standard", "monogram"];
    private static bool ValidIdentity(string? story, string? mark) =>
        (story is null || StoryPresets.Contains(story, StringComparer.Ordinal)) &&
        (mark is null || MarkPresets.Contains(mark, StringComparer.Ordinal));

    private static readonly string[] ArtPresets = ["none", "coast", "coffee"];
    private static bool ValidArt(string? value) => value is null || ArtPresets.Contains(value, StringComparer.Ordinal);

    private static readonly string[] TabIconPresets = ["standard", "cup"];
    private static bool ValidTabIcon(string? value) => value is null || TabIconPresets.Contains(value, StringComparer.Ordinal);

    private static bool ValidColorPreset(string? value) => value is null || AppearancePalettes.IsColorPreset(value);

    internal static void MapPublic(WebApplication app)
    {
        app.MapGet("/ui13/appearance/{surface}", async (string surface, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!Surfaces.Contains(surface, StringComparer.Ordinal)) return Results.NotFound();
            if (!http.Request.IsHttps || http.RequestServices.GetService<KafeDbContext>() is not { } db)
                return PortalAvailability.Unavailable();
            var value = (await Read(db, ct)).SingleOrDefault(x => x.Surface == surface);
            return value is null ? Results.NotFound() : Results.Ok(View(value));
        });
    }

    internal static void Map(RouteGroupBuilder manager, string managerCookie)
    {
        async Task<(OrganizationSessionPrincipal? Actor, IResult? Error)> Access(HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, CancellationToken ct)
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[managerCookie], OrganizationPortalRole.Manager, ct);
            if (actor is null) return (null, Results.Unauthorized());
            return await CanConfigure(db, actor.UserId, ct) ? (actor, null) : (null, Results.StatusCode(403));
        }

        manager.MapGet("/appearance/options", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            var (_, error) = await Access(http, sessions, db, ct);
            return error ?? Results.Ok(new { surfaces = Surfaces, palettes = AppearancePalettes.Available.Select(x => x.Id).Order(StringComparer.Ordinal),
                defaultPalette = AppearancePalettes.Default.Id, readabilityOptions = ReadabilityOptions, defaultReadability = "standard", geometryOptions = Geometries, defaultGeometry = "standard", fontFamilyOptions = FontFamilies, defaultFontFamily = "vazir", textSizeOptions = TextSizes, defaultTextSize = "standard", effectsOptions = EffectsOptions, defaultEffects = "none", storyPresets = StoryPresets, markPresets = MarkPresets, artPresets = ArtPresets, defaultArt = "none", tabIconPresets = TabIconPresets, defaultTabIcon = "standard", colorPresets = AppearancePalettes.Available.Select(x => x.Id).Order(StringComparer.Ordinal).Prepend(AppearancePalettes.BaseColorPreset), defaultColorPreset = AppearancePalettes.BaseColorPreset, persisted = false });
        });
        manager.MapPost("/appearance/preview", async (PreviewRequest proof, HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, CancellationToken ct) =>
        {
            var (_, error) = await Access(http, sessions, db, ct);
            if (error is not null) return error;
            if (proof.Surface is null || !Surfaces.Contains(proof.Surface, StringComparer.Ordinal) || !AppearancePalettes.IsSupported(proof.Palette) || !ValidReadability(proof.Readability) || !ValidGeometry(proof.Geometry) || !ValidTypography(proof.FontFamily, proof.TextSize) || !ValidEffects(proof.Effects) || !ValidIdentity(proof.StoryPreset, proof.MarkPreset) || !ValidArt(proof.ArtPreset) || !ValidTabIcon(proof.TabIconPreset) || !ValidColorPreset(proof.PrimaryPreset) || !ValidColorPreset(proof.AccentPreset))
                return Results.BadRequest();
            var colors = AppearancePalettes.Compose(proof.Palette!, proof.PrimaryPreset, proof.AccentPreset);
            return Results.Ok(new { surface = proof.Surface, colors.Palette, colors.Accent, primaryPreset = proof.PrimaryPreset ?? AppearancePalettes.BaseColorPreset, accentPreset = proof.AccentPreset ?? AppearancePalettes.BaseColorPreset, readability = proof.Readability ?? "standard", geometry = proof.Geometry ?? "standard", fontFamily = proof.FontFamily ?? "vazir", textSize = proof.TextSize ?? "standard", effects = proof.Effects ?? "none", storyPreset = proof.StoryPreset ?? "standard", markPreset = proof.MarkPreset ?? "standard", artPreset = proof.ArtPreset ?? "none", tabIconPreset = proof.TabIconPreset ?? "standard", persisted = false });
        });
        manager.MapGet("/appearance/settings", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            var (_, error) = await Access(http, sessions, db, ct);
            if (error is not null) return error;
            return Results.Ok(new { settings = (await Read(db, ct)).Select(View) });
        });
        manager.MapPost("/appearance/save", async (SaveRequest input, HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var (actor, error) = await Access(http, sessions, db, ct);
            return error ?? await Write(db, actor!.UserId, input.Surface, input.Palette, input.Revision, input.Readability, input.Geometry, input.FontFamily, input.TextSize, input.Effects, input.StoryPreset, input.MarkPreset, input.ArtPreset, input.TabIconPreset, input.PrimaryPreset, input.AccentPreset, false, clock, ct);
        });
        manager.MapPost("/appearance/reset", async (ResetRequest input, HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var (actor, error) = await Access(http, sessions, db, ct);
            return error ?? await Write(db, actor!.UserId, input.Surface, AppearancePalettes.Default.Id, input.Revision, "standard", "standard", "vazir", "standard", "none", "standard", "standard", "none", "standard", AppearancePalettes.BaseColorPreset, AppearancePalettes.BaseColorPreset, true, clock, ct);
        });
    }

    private static Task<List<Stored>> Read(KafeDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<Stored>($"SELECT Surface,Palette,Revision,Readability,Geometry,FontFamily,[TextSize],[Effects],[StoryPreset],[MarkPreset],[ArtPreset],[TabIconPreset],[PrimaryPreset],[AccentPreset] FROM dbo.Ui13Appearance").ToListAsync(ct);
    private static object View(Stored value)
    {
        var colors = AppearancePalettes.Compose(value.Palette, value.PrimaryPreset, value.AccentPreset);
        return new { surface = value.Surface, colors.Palette, colors.Accent, primaryPreset = value.PrimaryPreset, accentPreset = value.AccentPreset, revision = value.Revision, readability = value.Readability, geometry = value.Geometry, fontFamily = value.FontFamily, textSize = value.TextSize, effects = value.Effects, storyPreset = value.StoryPreset, markPreset = value.MarkPreset, artPreset = value.ArtPreset, tabIconPreset = value.TabIconPreset };
    }

    private static async Task<IResult> Write(KafeDbContext db, Guid actor, string? surface, string? palette, int? revision,
        string? readability, string? geometry, string? fontFamily, string? textSize, string? effects, string? story, string? mark, string? art, string? tabIcon, string? primary, string? accent, bool reset, TimeProvider clock, CancellationToken ct)
    {
        if (surface is null || !Surfaces.Contains(surface, StringComparer.Ordinal) ||
            !AppearancePalettes.IsSupported(palette) || !ValidReadability(readability) || !ValidGeometry(geometry) || !ValidTypography(fontFamily, textSize) || !ValidEffects(effects) || !ValidIdentity(story, mark) || !ValidArt(art) || !ValidTabIcon(tabIcon) || !ValidColorPreset(primary) || !ValidColorPreset(accent) || revision is not (>= 0 and < int.MaxValue))
            return Results.BadRequest();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.Ui13Appearance SET Palette={palette}, Readability=COALESCE({readability},Readability),
              Geometry=COALESCE({geometry},Geometry), FontFamily=COALESCE({fontFamily},FontFamily),
              [TextSize]=COALESCE({textSize},[TextSize]), [Effects]=COALESCE({effects},[Effects]),
              [StoryPreset]=COALESCE({story},[StoryPreset]), [MarkPreset]=COALESCE({mark},[MarkPreset]), [ArtPreset]=COALESCE({art},[ArtPreset]),
              [TabIconPreset]=COALESCE({tabIcon},[TabIconPreset]), [PrimaryPreset]=COALESCE({primary},[PrimaryPreset]), [AccentPreset]=COALESCE({accent},[AccentPreset]), Revision=Revision+1
             WHERE Surface={surface} AND Revision={revision}
            """, ct);
        if (changed != 1) return Results.Conflict();
        var correlation = Guid.NewGuid();
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor, CorrelationId = correlation, TargetKind = "Appearance",
            TargetId = correlation, Action = reset ? "ResetAppearance" : "SaveAppearance", ReasonCode = surface, RecordedUtc = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        var saved = (await Read(db, ct)).Single(x => x.Surface == surface);
        await tx.CommitAsync(ct);
        return Results.Ok(View(saved));
    }

    private static Task<bool> CanConfigure(KafeDbContext db, Guid actor, CancellationToken ct) =>
        (from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
         join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
         where assignment.UserId == actor && assignment.CityId == null && assignment.BranchId == null &&
             grant.PermissionKey == "Content.Publish"
         select assignment.Id).AnyAsync(ct);
}
