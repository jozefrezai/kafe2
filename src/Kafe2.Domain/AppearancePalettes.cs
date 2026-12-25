namespace Kafe2.Domain;

/// <summary>Allowlisted shared branding. Browser color mode is independent of the chosen palette.</summary>
public enum AppearanceSurface { Manager, Marketer, Owner, Customer }

public sealed record AppearanceColors(string Background, string Surface, string Text, string Muted,
    string Primary, string OnPrimary, string Focus);

public sealed record AppearancePalette(string Id, AppearanceColors Light, AppearanceColors Dark);

public sealed record AppearanceAccentColors(string Color, string OnColor);
public sealed record AppearanceAccent(AppearanceAccentColors Light, AppearanceAccentColors Dark);
public sealed record AppearanceComposition(AppearancePalette Palette, AppearanceAccent Accent);

public static class AppearancePalettes
{
    private static AppearancePalette Create(string id, string light, string dark, string tint, string deepTint) =>
        new(id,
            new("#F8FAFC", "#FFFFFF", "#0F172A", "#475569", light, "#FFFFFF", light),
            new("#0F172A", deepTint, "#F8FAFC", "#CBD5E1", dark, "#0F172A", tint));

    private static readonly IReadOnlyDictionary<string, AppearancePalette> Catalog =
        new AppearancePalette[]
        {
            Create("ocean",   "#075985", "#7DD3FC", "#BAE6FD", "#14293C"),
            Create("cyan",    "#155E75", "#67E8F9", "#A5F3FC", "#15313B"),
            Create("emerald", "#065F46", "#6EE7B7", "#A7F3D0", "#142F29"),
            Create("plum",    "#6B21A8", "#D8B4FE", "#E9D5FF", "#2B1D3D"),
            Create("amber",   "#92400E", "#FCD34D", "#FDE68A", "#332619"),
            Create("slate",   "#334155", "#CBD5E1", "#E2E8F0", "#243143"),
            Create("orange",  "#9A3412", "#FDBA74", "#FFEDD5", "#392116"),
            new("espresso",
                new("#FAF4EC", "#FFFDF9", "#2B1B16", "#65473B", "#78350F", "#FFFFFF", "#78350F"),
                new("#19110E", "#2C1B14", "#FFF5E7", "#DFC5B3", "#F5D0A9", "#19110E", "#FFD9AA")),
            new("blackgold",
                new("#FFF9E8", "#FFFFFF", "#211B12", "#594729", "#854D0E", "#FFFFFF", "#854D0E"),
                new("#111111", "#222018", "#FFF8DC", "#D7C8A2", "#FACC15", "#111111", "#FFE36B"))
        }.ToDictionary(p => p.Id, StringComparer.Ordinal);

    public static AppearancePalette Default => Catalog["ocean"];

    public static IReadOnlyCollection<AppearancePalette> Available => Catalog.Values.ToArray();

    /// <summary>Exact identifiers only: never render caller-supplied CSS or CSS URLs.</summary>
    public static bool IsSupported(string? id) => id is { Length: > 0 and <= 12 } && Catalog.ContainsKey(id);

    public const string BaseColorPreset = "base";
    public static bool IsColorPreset(string? id) => id == BaseColorPreset || IsSupported(id);

    /// <summary>Use only existing stock pairs; never accept raw color values or split a fill and its foreground.</summary>
    public static AppearanceComposition Compose(string baseId, string? primaryPreset, string? accentPreset)
    {
        if (!Catalog.TryGetValue(baseId, out var theme)) throw new ArgumentOutOfRangeException(nameof(baseId));
        AppearancePalette Source(string? preset) => preset is null or BaseColorPreset ? theme :
            Catalog.TryGetValue(preset, out var color) ? color : throw new ArgumentOutOfRangeException(nameof(preset));
        var primary = Source(primaryPreset);
        var accent = Source(accentPreset);
        static AppearanceColors Controls(AppearanceColors background, AppearanceColors input) =>
            background with { Primary = input.Primary, OnPrimary = input.OnPrimary, Focus = input.Focus };
        static AppearanceAccentColors Complement(AppearanceColors input) => new(input.Primary, input.OnPrimary);
        return new(new(theme.Id, Controls(theme.Light, primary.Light), Controls(theme.Dark, primary.Dark)),
            new(Complement(accent.Light), Complement(accent.Dark)));
    }

    // Existing stock palette pairs only: menu/chart inherit composed primary for base;
    // card inherits the base surface/text pair. Never accept arbitrary CSS.
    public static AppearanceAccent ComponentColors(AppearancePalette composed, string? preset, bool card)
    {
        if (preset is not null and not BaseColorPreset && !Catalog.ContainsKey(preset))
            throw new ArgumentOutOfRangeException(nameof(preset));
        var stock = preset is null or BaseColorPreset ? composed : Catalog[preset];
        AppearanceAccentColors Pair(AppearanceColors c) => card ? new(c.Surface,c.Text) : new(c.Primary,c.OnPrimary);
        return new(Pair(stock.Light),Pair(stock.Dark));
    }

    public static AppearancePalette Resolve(AppearanceSurface surface, string? global,
        IReadOnlyDictionary<AppearanceSurface, string> overrides)
    {
        if (!Enum.IsDefined(surface)) throw new ArgumentOutOfRangeException(nameof(surface));
        if (overrides.TryGetValue(surface, out var selected) && IsSupported(selected)) return Catalog[selected];
        return IsSupported(global) ? Catalog[global!] : Default;
    }
}

