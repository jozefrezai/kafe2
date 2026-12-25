using Kafe2.Domain;
using Xunit;

namespace Kafe2.UnitTests;
public sealed class AppearanceComponentColorsTests
{
    [Fact]
    public void IndependentStockPairsAndInheritedPrimaryRetainContrast()
    {
        var stock=AppearancePalettes.Available.ToDictionary(x=>x.Id);
        var choices=stock.Keys.Prepend(AppearancePalettes.BaseColorPreset).ToArray();
        foreach(var basis in stock.Values)
        foreach(var primary in choices)
        foreach(var menu in choices)
        foreach(var card in choices)
        foreach(var chart in choices)
        {
            var composed=AppearancePalettes.Compose(basis.Id,primary,"base").Palette;
            var m=AppearancePalettes.ComponentColors(composed,menu,false);
            var c=AppearancePalettes.ComponentColors(composed,card,true);
            var h=AppearancePalettes.ComponentColors(composed,chart,false);
            foreach(var (a,b,d) in new[]{(m.Light,c.Light,h.Light),(m.Dark,c.Dark,h.Dark)})
            {
                Assert.True(Ratio(a.Color,a.OnColor)>=4.5);
                Assert.True(Ratio(b.Color,b.OnColor)>=4.5);
                Assert.True(Ratio(d.Color,b.Color)>=3);
            }
            if(menu=="base") Assert.Equal(composed.Light.Primary,m.Light.Color);
            if(card=="base") Assert.Equal(composed.Light.Surface,c.Light.Color);
            if(chart=="base") Assert.Equal(composed.Dark.Primary,h.Dark.Color);
        }
        foreach(var invalid in new[]{"Orange","orange ","","url(unsafe)","#badbad"})
            Assert.Throws<ArgumentOutOfRangeException>(()=>AppearancePalettes.ComponentColors(AppearancePalettes.Default,invalid,false));
    }
    private static double Ratio(string a,string b)
    {
        static double L(string c)
        {
            double Linear(int start) { var x=Convert.ToInt32(c.Substring(start,2),16)/255d;return x<=.04045?x/12.92:Math.Pow((x+.055)/1.055,2.4); }
            return .2126*Linear(1)+.7152*Linear(3)+.0722*Linear(5);
        }
        var x=L(a);var y=L(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
}
