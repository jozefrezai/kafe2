using Kafe2.Domain;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class AppearancePalettesTests
{
    [Fact]
    public void AllPalettesMeetTextAndFocusContrastInBothModes()
    {
        var palettes = AppearancePalettes.Available;
        Assert.Equal(9, palettes.Select(p => p.Id).Distinct().Count());
        Assert.All(new[] { "orange", "espresso", "blackgold" }, id => Assert.True(AppearancePalettes.IsSupported(id)));
        foreach (var palette in palettes)
        foreach (var colors in new[] { palette.Light, palette.Dark })
        {
            Assert.True(AppearancePalettes.IsSupported(palette.Id));
            foreach (var backdrop in new[] { colors.Background, colors.Surface })
            {
                Assert.True(Contrast(colors.Text, backdrop) >= 4.5, palette.Id);
                Assert.True(Contrast(colors.Muted, backdrop) >= 4.5, palette.Id);
                Assert.True(Contrast(colors.Focus, backdrop) >= 3, palette.Id);
            }
            Assert.True(Contrast(colors.OnPrimary, colors.Primary) >= 4.5, palette.Id);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ocean")]
    [InlineData(" ocean ")]
    [InlineData("ocean;url(https://example.invalid/x)")]
    [InlineData("#123456")]
    public void UnsupportedValuesNeverBecomeOutput(string? invalid)
    {
        Assert.False(AppearancePalettes.IsSupported(invalid));
        Assert.Equal("ocean", AppearancePalettes.Resolve(AppearanceSurface.Customer, invalid,
            new Dictionary<AppearanceSurface, string> { [AppearanceSurface.Customer] = "unknown" }).Id);
    }

    [Fact]
    public void RoleOverrideAndResetDoNotAffectOtherRoles()
    {
        var overrides = new Dictionary<AppearanceSurface, string> { [AppearanceSurface.Owner] = "plum" };
        Assert.Equal("plum", AppearancePalettes.Resolve(AppearanceSurface.Owner, "cyan", overrides).Id);
        Assert.Equal("cyan", AppearancePalettes.Resolve(AppearanceSurface.Marketer, "cyan", overrides).Id);
        Assert.Equal("cyan", AppearancePalettes.Resolve(AppearanceSurface.Manager, "cyan", overrides).Id);
        Assert.Equal("cyan", AppearancePalettes.Resolve(AppearanceSurface.Customer, "cyan", overrides).Id);
        overrides.Remove(AppearanceSurface.Owner);
        Assert.Equal("cyan", AppearancePalettes.Resolve(AppearanceSurface.Owner, "cyan", overrides).Id);
        Assert.Throws<ArgumentOutOfRangeException>(() => AppearancePalettes.Resolve((AppearanceSurface)99, "cyan", overrides));
    }

    [Fact]
    public void EveryPrimaryAndAccentCombinationKeepsContrastAndBaseSurfaces()
    {
        var stock = AppearancePalettes.Available.ToDictionary(x => x.Id);
        var choices = stock.Keys.Prepend(AppearancePalettes.BaseColorPreset).ToArray();
        foreach (var basis in stock.Values)
        foreach (var primary in choices)
        foreach (var accent in choices)
        {
            var c = AppearancePalettes.Compose(basis.Id, primary, accent);
            var pick = primary == AppearancePalettes.BaseColorPreset ? basis : stock[primary];
            var decor = accent == AppearancePalettes.BaseColorPreset ? basis : stock[accent];
            Assert.Equal(basis.Id, c.Palette.Id);
            var modes = new[]
            {
                (basis.Light, pick.Light, decor.Light, c.Palette.Light, c.Accent.Light),
                (basis.Dark, pick.Dark, decor.Dark, c.Palette.Dark, c.Accent.Dark)
            };
            foreach (var (b, p, a, composed, complementary) in modes)
            {
                Assert.Equal(b, composed with { Primary = b.Primary, OnPrimary = b.OnPrimary, Focus = b.Focus });
                Assert.Equal((p.Primary, p.OnPrimary, p.Focus), (composed.Primary, composed.OnPrimary, composed.Focus));
                Assert.Equal((a.Primary, a.OnPrimary), (complementary.Color, complementary.OnColor));
                Assert.True(Contrast(composed.OnPrimary, composed.Primary) >= 4.5);
                Assert.True(Contrast(complementary.OnColor, complementary.Color) >= 4.5);
                foreach (var backdrop in new[] { composed.Background, composed.Surface })
                {
                    Assert.True(Contrast(composed.Primary, backdrop) >= 3);
                    Assert.True(Contrast(composed.Focus, backdrop) >= 3);
                    Assert.True(Contrast(complementary.Color, backdrop) >= 3);
                }
            }
        }
        Assert.Equal(AppearancePalettes.Default, AppearancePalettes.Compose("ocean", null, null).Palette);
        Assert.Throws<ArgumentOutOfRangeException>(() => AppearancePalettes.Compose("ocean", "#123456", null));
        Assert.Throws<ArgumentOutOfRangeException>(() => AppearancePalettes.Compose("ocean", null, " url(unsafe)"));
    }

    private static double Contrast(string first, string second)
    {
        static double Luminance(string color)
        {
            Assert.Matches("^#[0-9A-F]{6}$", color);
            double Read(int start)
            {
                var value = Convert.ToInt32(color.Substring(start, 2), 16) / 255d;
                return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
            }
            return .2126 * Read(1) + .7152 * Read(3) + .0722 * Read(5);
        }
        var a = Luminance(first) + .05;
        var b = Luminance(second) + .05;
        return Math.Max(a, b) / Math.Min(a, b);
    }
}

