using System.Data;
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
    private sealed record PreviewRequest(string? Surface, string? Palette, string? Readability, string? Geometry, string? FontFamily, string? TextSize, string? Effects, string? StoryPreset, string? MarkPreset, string? ArtPreset, string? TabIconPreset, string? PrimaryPreset, string? AccentPreset, string? MenuPreset, string? CardPreset, string? ChartPreset);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record SaveRequest(string? Surface, string? Palette, int? Revision, string? Readability, string? Geometry, string? FontFamily, string? TextSize, string? Effects, string? StoryPreset, string? MarkPreset, string? ArtPreset, string? TabIconPreset, string? PrimaryPreset, string? AccentPreset, string? MenuPreset, string? CardPreset, string? ChartPreset);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ResetRequest(string? Surface, int? Revision);
    private sealed record Stored(string Surface, string Palette, int Revision, string Readability, string Geometry, string FontFamily, string TextSize, string Effects, string StoryPreset, string MarkPreset, string ArtPreset, string TabIconPreset, string PrimaryPreset, string AccentPreset, string MenuPreset, string CardPreset, string ChartPreset);
    private const string AppearancePermission = "Content.Publish";
    private const string Exact = "Latin1_General_100_BIN2";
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
            KafeDbContext db, TimeProvider clock, CancellationToken ct)
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[managerCookie], OrganizationPortalRole.Manager, ct);
            var denied = await MutationAccess(actor, user => CanConfigure(db, user, ct), clock);
            return denied is null ? (actor, null) : (null, denied);
        }

        manager.MapGet("/appearance/options", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var (_, error) = await Access(http, sessions, db, clock, ct);
            return error ?? Results.Ok(new { surfaces = Surfaces, palettes = AppearancePalettes.Available.Select(x => x.Id).Order(StringComparer.Ordinal),
                defaultPalette = AppearancePalettes.Default.Id, readabilityOptions = ReadabilityOptions, defaultReadability = "standard", geometryOptions = Geometries, defaultGeometry = "standard", fontFamilyOptions = FontFamilies, defaultFontFamily = "vazir", textSizeOptions = TextSizes, defaultTextSize = "standard", effectsOptions = EffectsOptions, defaultEffects = "none", storyPresets = StoryPresets, markPresets = MarkPresets, artPresets = ArtPresets, defaultArt = "none", tabIconPresets = TabIconPresets, defaultTabIcon = "standard", colorPresets = AppearancePalettes.Available.Select(x => x.Id).Order(StringComparer.Ordinal).Prepend(AppearancePalettes.BaseColorPreset), defaultColorPreset = AppearancePalettes.BaseColorPreset, persisted = false });
        });
        manager.MapPost("/appearance/preview", async (PreviewRequest proof, HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var (_, error) = await Access(http, sessions, db, clock, ct);
            if (error is not null) return error;
            if (proof.Surface is null || !Surfaces.Contains(proof.Surface, StringComparer.Ordinal) || !AppearancePalettes.IsSupported(proof.Palette) || !ValidReadability(proof.Readability) || !ValidGeometry(proof.Geometry) || !ValidTypography(proof.FontFamily, proof.TextSize) || !ValidEffects(proof.Effects) || !ValidIdentity(proof.StoryPreset, proof.MarkPreset) || !ValidArt(proof.ArtPreset) || !ValidTabIcon(proof.TabIconPreset) || !ValidColorPreset(proof.PrimaryPreset) || !ValidColorPreset(proof.AccentPreset) || !ValidColorPreset(proof.MenuPreset) || !ValidColorPreset(proof.CardPreset) || !ValidColorPreset(proof.ChartPreset))
                return Results.BadRequest();
            var colors = AppearancePalettes.Compose(proof.Palette!, proof.PrimaryPreset, proof.AccentPreset);
            return Results.Ok(new { surface = proof.Surface, colors.Palette, colors.Accent, primaryPreset = proof.PrimaryPreset ?? AppearancePalettes.BaseColorPreset, accentPreset = proof.AccentPreset ?? AppearancePalettes.BaseColorPreset, menuPreset = proof.MenuPreset ?? AppearancePalettes.BaseColorPreset, cardPreset = proof.CardPreset ?? AppearancePalettes.BaseColorPreset, chartPreset = proof.ChartPreset ?? AppearancePalettes.BaseColorPreset, menu = AppearancePalettes.ComponentColors(colors.Palette, proof.MenuPreset, false), card = AppearancePalettes.ComponentColors(colors.Palette, proof.CardPreset, true), chart = AppearancePalettes.ComponentColors(colors.Palette, proof.ChartPreset, false), readability = proof.Readability ?? "standard", geometry = proof.Geometry ?? "standard", fontFamily = proof.FontFamily ?? "vazir", textSize = proof.TextSize ?? "standard", effects = proof.Effects ?? "none", storyPreset = proof.StoryPreset ?? "standard", markPreset = proof.MarkPreset ?? "standard", artPreset = proof.ArtPreset ?? "none", tabIconPreset = proof.TabIconPreset ?? "standard", persisted = false });
        });
        manager.MapGet("/appearance/settings", (HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return ReadSettings(db, sessions, http.Request.Cookies[managerCookie], clock, ct);
        });
        manager.MapPost("/appearance/save", async (SaveRequest input, HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            return await Write(db, sessions, http.Request.Cookies[managerCookie], input.Surface, input.Palette, input.Revision, input.Readability, input.Geometry, input.FontFamily, input.TextSize, input.Effects, input.StoryPreset, input.MarkPreset, input.ArtPreset, input.TabIconPreset, input.PrimaryPreset, input.AccentPreset, input.MenuPreset, input.CardPreset, input.ChartPreset, false, clock, ct);
        });
        manager.MapPost("/appearance/reset", async (ResetRequest input, HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            return await Write(db, sessions, http.Request.Cookies[managerCookie], input.Surface, AppearancePalettes.Default.Id, input.Revision, "standard", "standard", "vazir", "standard", "none", "standard", "standard", "none", "standard", AppearancePalettes.BaseColorPreset, AppearancePalettes.BaseColorPreset, AppearancePalettes.BaseColorPreset, AppearancePalettes.BaseColorPreset, AppearancePalettes.BaseColorPreset, true, clock, ct);
        });
    }

    private static async Task<IResult> ReadSettings(KafeDbContext db, OrganizationSessions sessions,
        string? bearer, TimeProvider clock, CancellationToken ct)
    {
        if (!OrganizationSessions.IsPortalBearer(bearer, OrganizationPortalRole.Manager))
            return Results.Unauthorized();
        // Keep the exact role/grant reads and settings snapshot together. Recheck
        // the same session and its grant after materializing the response.
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var actor = await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Manager, ct);
        var denied = await MutationAccess(actor, user => CanConfigure(db, user, ct), clock);
        if (denied is not null) return denied;
        var settings = (await Read(db, ct)).Select(View).ToArray();
        var current = await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Manager, ct);
        denied = await SettingsFence(actor, current, user => CanConfigure(db, user, ct), clock);
        if (denied is not null) return denied;
        if (!Fresh(actor, clock)) return Results.Unauthorized();
        await tx.CommitAsync(ct);
        // Even a read-only commit may wait; never return stale-session settings.
        if (!Fresh(actor, clock)) return Results.Unauthorized();
        return Results.Ok(new { settings });
    }

    internal static Task<IResult?> SettingsFence(OrganizationSessionPrincipal? original,
        OrganizationSessionPrincipal? current, Func<Guid, Task<bool>> canConfigure, TimeProvider clock)
    {
        if (!Fresh(original, clock) || current is null || original!.UserId != current.UserId ||
            original.ExpiresUtc != current.ExpiresUtc)
            return Task.FromResult<IResult?>(Results.Unauthorized());
        return MutationAccess(current, canConfigure, clock);
    }

    private static Task<List<Stored>> Read(KafeDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<Stored>($"SELECT Surface,Palette,Revision,Readability,Geometry,FontFamily,[TextSize],[Effects],[StoryPreset],[MarkPreset],[ArtPreset],[TabIconPreset],[PrimaryPreset],[AccentPreset],[MenuPreset],[CardPreset],[ChartPreset] FROM dbo.Ui13Appearance").ToListAsync(ct);
    private static object View(Stored value)
    {
        var colors = AppearancePalettes.Compose(value.Palette, value.PrimaryPreset, value.AccentPreset);
        return new { surface = value.Surface, colors.Palette, colors.Accent, primaryPreset = value.PrimaryPreset, accentPreset = value.AccentPreset, menuPreset = value.MenuPreset, cardPreset = value.CardPreset, chartPreset = value.ChartPreset, menu = AppearancePalettes.ComponentColors(colors.Palette,value.MenuPreset,false), card = AppearancePalettes.ComponentColors(colors.Palette,value.CardPreset,true), chart = AppearancePalettes.ComponentColors(colors.Palette,value.ChartPreset,false), revision = value.Revision, readability = value.Readability, geometry = value.Geometry, fontFamily = value.FontFamily, textSize = value.TextSize, effects = value.Effects, storyPreset = value.StoryPreset, markPreset = value.MarkPreset, artPreset = value.ArtPreset, tabIconPreset = value.TabIconPreset };
    }

    private static async Task<IResult> Write(KafeDbContext db, OrganizationSessions sessions, string? bearer, string? surface, string? palette, int? revision,
        string? readability, string? geometry, string? fontFamily, string? textSize, string? effects, string? story, string? mark, string? art, string? tabIcon, string? primary, string? accent, string? menu, string? card, string? chart, bool reset, TimeProvider clock, CancellationToken ct)
    {
        // A missing or malformed bearer is rejected without opening a DB transaction,
        // exactly as the existing organization authenticator does.
        if (!OrganizationSessions.IsPortalBearer(bearer, OrganizationPortalRole.Manager))
            return Results.Unauthorized();
        // Authenticate the current manager and retain the exact global operation grant
        // inside the same serializable transaction as the update and audit.
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var actor = await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Manager, ct);
        var denied = await MutationAccess(actor, user => CanConfigure(db, user, ct), clock);
        if (denied is not null) return denied;
        if (surface is null || !Surfaces.Contains(surface, StringComparer.Ordinal) ||
            !AppearancePalettes.IsSupported(palette) || !ValidReadability(readability) || !ValidGeometry(geometry) || !ValidTypography(fontFamily, textSize) || !ValidEffects(effects) || !ValidIdentity(story, mark) || !ValidArt(art) || !ValidTabIcon(tabIcon) || !ValidColorPreset(primary) || !ValidColorPreset(accent) || !ValidColorPreset(menu) || !ValidColorPreset(card) || !ValidColorPreset(chart) || revision is not (>= 0 and < int.MaxValue))
            return Results.BadRequest();

        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.Ui13Appearance SET Palette={palette}, Readability=COALESCE({readability},Readability),
              Geometry=COALESCE({geometry},Geometry), FontFamily=COALESCE({fontFamily},FontFamily),
              [TextSize]=COALESCE({textSize},[TextSize]), [Effects]=COALESCE({effects},[Effects]),
              [StoryPreset]=COALESCE({story},[StoryPreset]), [MarkPreset]=COALESCE({mark},[MarkPreset]), [ArtPreset]=COALESCE({art},[ArtPreset]),
              [TabIconPreset]=COALESCE({tabIcon},[TabIconPreset]), [PrimaryPreset]=COALESCE({primary},[PrimaryPreset]), [AccentPreset]=COALESCE({accent},[AccentPreset]), [MenuPreset]=COALESCE({menu},[MenuPreset]), [CardPreset]=COALESCE({card},[CardPreset]), [ChartPreset]=COALESCE({chart},[ChartPreset]), Revision=Revision+1
             WHERE Surface={surface} AND Revision={revision}
            """, ct);
        if (changed != 1) return Results.Conflict();
        var correlation = Guid.NewGuid();
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor!.UserId, CorrelationId = correlation, TargetKind = "Appearance",
            TargetId = correlation, Action = reset ? "ResetAppearance" : "SaveAppearance", ReasonCode = surface, RecordedUtc = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        var saved = (await Read(db, ct)).Single(x => x.Surface == surface);
        var current = await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Manager, ct);
        denied = await SettingsFence(actor, current, user => CanConfigure(db, user, ct), clock);
        if (denied is not null) return denied;
        // A transaction can wait for locks long enough for an otherwise valid
        // bearer to expire. Do not commit the appearance or audit in that case.
        if (!Fresh(actor, clock)) return Results.Unauthorized();
        await tx.CommitAsync(ct);
        return Results.Ok(View(saved));
    }

    private static bool Fresh(OrganizationSessionPrincipal? actor, TimeProvider clock) =>
        actor is not null && actor.UserId != Guid.Empty && actor.ExpiresUtc > clock.GetUtcNow();

    // The delegate queries the exact global grant, never privileges derived
    // from request values. Mutations and settings snapshots use it in a transaction.
    internal static async Task<IResult?> MutationAccess(OrganizationSessionPrincipal? actor,
        Func<Guid, Task<bool>> canConfigure, TimeProvider clock)
    {
        if (!Fresh(actor, clock)) return Results.Unauthorized();
        var allowed = await canConfigure(actor!.UserId);
        if (!Fresh(actor, clock)) return Results.Unauthorized();
        return allowed ? null : Results.StatusCode(403);
    }

    internal static IQueryable<Guid> ConfigureGrantQuery(KafeDbContext db, Guid actor) =>
        from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
        join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
        where assignment.UserId == actor && assignment.CityId == null && assignment.BranchId == null &&
            EF.Functions.Collate(grant.PermissionKey, Exact) == AppearancePermission &&
            EF.Functions.DataLength(grant.PermissionKey) == AppearancePermission.Length * 2
        select assignment.Id;

    private static Task<bool> CanConfigure(KafeDbContext db, Guid actor, CancellationToken ct) =>
        ConfigureGrantQuery(db, actor).AnyAsync(ct);
}
