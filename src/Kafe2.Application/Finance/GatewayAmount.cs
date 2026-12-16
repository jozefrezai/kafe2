namespace Kafe2.Application.Finance;

public enum GatewayMoneyUnit { Rial = 1, Toman = 2 }

public readonly record struct GatewayAmount(long Value, GatewayMoneyUnit Unit)
{
    public static GatewayAmount FromRials(long amountRial, GatewayMoneyUnit unit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amountRial);
        return unit switch
        {
            GatewayMoneyUnit.Rial => new(amountRial, unit),
            GatewayMoneyUnit.Toman when amountRial % 10 == 0 => new(amountRial / 10, unit),
            GatewayMoneyUnit.Toman => throw new InvalidOperationException("Exact toman representation is not possible."),
            _ => throw new ArgumentOutOfRangeException(nameof(unit))
        };
    }

    public bool MatchesExactRial(long expectedRial, GatewayMoneyUnit configuredUnit)
    {
        if (Value < 0 || expectedRial < 0 || Unit != configuredUnit) return false;
        return Unit switch
        {
            GatewayMoneyUnit.Rial => Value == expectedRial,
            GatewayMoneyUnit.Toman => expectedRial % 10 == 0 && Value == expectedRial / 10,
            _ => false
        };
    }
}
