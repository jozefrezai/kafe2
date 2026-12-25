using System.Text.Json;
using Kafe2.Infrastructure.Persistence;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CheckoutStockAllocationTests
{
    [Fact]
    public void DirectAndFrozenBundleComponentsAreAggregatedAcrossLines()
    {
        var bundle=Guid.NewGuid();var component=Guid.NewGuid();var other=Guid.NewGuid();
        var bundleOptions=JsonSerializer.Serialize(new{StockParts=new[]{
            new{VariantId=component,PerUnit=2},new{VariantId=other,PerUnit=1}}});
        var direct=JsonSerializer.Serialize(new{StockParts=Array.Empty<object>()});
        Assert.True(CheckoutStockAllocation.TryCollect([
            new(bundle,2,bundleOptions),new(component,3,direct)],true,out var quantities));
        Assert.Equal(2,quantities[bundle]);Assert.Equal(7,quantities[component]);Assert.Equal(2,quantities[other]);
    }

    [Fact]
    public void LegacyPaidDirectLinesRetainCompatibilityButNewClaimsRequireSnapshot()
    {
        var id=Guid.NewGuid();
        Assert.True(CheckoutStockAllocation.TryCollect([new(id,2,"{}")],false,out var old));
        Assert.Equal(2,old[id]);
        Assert.False(CheckoutStockAllocation.TryCollect([new(id,2,"{}")],true,out _));
    }

    [Fact]
    public void MalformedOrSelfReferentialBundleCannotProducePartialStockPlan()
    {
        var id=Guid.NewGuid();var bad=JsonSerializer.Serialize(new{StockParts=new[]{new{VariantId=id,PerUnit=1}}});
        foreach(var line in new CheckoutStockLine[]{new(id,0,"{}"),new(null,1,"{}"),new(Guid.Empty,1,"{}"),
            new(id,1,null),new(id,1,"[]"),new(id,1,"{"),new(id,1,"{\"StockParts\":null}"),
            new(id,1,bad),new(id,1,"{\"StockParts\":[{\"VariantId\":\"invalid\",\"PerUnit\":2}]}")})
        {
            Assert.False(CheckoutStockAllocation.TryCollect([new(Guid.NewGuid(),1,"{\"StockParts\":[]}"),line],true,out var result));
            Assert.Empty(result);
        }
        Assert.False(CheckoutStockAllocation.TryCollect([],true,out _));
    }
}
