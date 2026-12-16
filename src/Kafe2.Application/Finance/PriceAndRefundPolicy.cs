using System.Numerics;
using Kafe2.Domain.Trading;

namespace Kafe2.Application.Finance;

public readonly record struct CompletedOrderSplit(long PaidRial, long WalletReturnRial, long NetRial, long PlatformRial, long BranchRial);
public readonly record struct NoShowSplit(long BranchRial, long PlatformRial, long WalletReturnRial);
public enum CancellationWindow { AfterStart, UnderTwoHours, TwoToSixHours, SixToTwentyFourHours, OverTwentyFourHours }
public sealed record CancellationRates(int OverTwentyFourHours, int SixToTwentyFourHours, int TwoToSixHours, int UnderTwoHours);

public static class PriceAndRefundPolicy
{
    public static long ApplyDiscount(long listPriceRial, int discountBasisPoints)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(listPriceRial);
        CheckRate(discountBasisPoints, nameof(discountBasisPoints));
        return CheckedProportion(listPriceRial, 10_000 - discountBasisPoints, 10_000);
    }

    public static CompletedOrderSplit CompleteUniformRateOrder(
        long purchasedNominalRial, long actuallyPaidRial, long consumedNominalRial, IEnumerable<MoneyBand> schedule)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(purchasedNominalRial);
        ArgumentOutOfRangeException.ThrowIfNegative(actuallyPaidRial);
        ArgumentOutOfRangeException.ThrowIfNegative(consumedNominalRial);
        if (actuallyPaidRial > purchasedNominalRial || consumedNominalRial > purchasedNominalRial)
            throw new ArgumentException("Consumed and paid amounts must be within the purchase snapshot.");
        var walletReturn = CheckedProportion(actuallyPaidRial, purchasedNominalRial - consumedNominalRial, purchasedNominalRial);
        var net = actuallyPaidRial - walletReturn;
        var rate = CommissionBook.SelectFullOrderBand(schedule, net).BasisPoints;
        var platform = CheckedProportion(net, rate, 10_000);
        return new(actuallyPaidRial, walletReturn, net, platform, net - platform);
    }

    public static NoShowSplit NoShow(long paidRial, int branchBasisPoints, int walletBasisPoints, bool manualApproval)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(paidRial);
        CheckRate(branchBasisPoints, nameof(branchBasisPoints));
        CheckRate(walletBasisPoints, nameof(walletBasisPoints));
        if (branchBasisPoints + walletBasisPoints > 10_000)
            throw new ArgumentException("The branch and wallet portions cannot exceed the total.");
        var branch = CheckedProportion(paidRial, branchBasisPoints, 10_000);
        var refund = manualApproval ? Math.Min(paidRial - branch, CheckedProportion(paidRial, walletBasisPoints, 10_000)) : 0;
        return new(branch, paidRial - branch - refund, refund);
    }

    public static (CancellationWindow Window, long WalletReturnRial) CustomerCancellation(
        DateTimeOffset startsAt, DateTimeOffset now, long paidRial, CancellationRates rates)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(paidRial);
        ArgumentNullException.ThrowIfNull(rates);
        CheckRate(rates.OverTwentyFourHours, nameof(rates.OverTwentyFourHours));
        CheckRate(rates.SixToTwentyFourHours, nameof(rates.SixToTwentyFourHours));
        CheckRate(rates.TwoToSixHours, nameof(rates.TwoToSixHours));
        CheckRate(rates.UnderTwoHours, nameof(rates.UnderTwoHours));
        var left = startsAt - now;
        var (window, rate) = left switch
        {
            _ when left < TimeSpan.Zero => (CancellationWindow.AfterStart, 0),
            _ when left > TimeSpan.FromHours(24) => (CancellationWindow.OverTwentyFourHours, rates.OverTwentyFourHours),
            _ when left >= TimeSpan.FromHours(6) => (CancellationWindow.SixToTwentyFourHours, rates.SixToTwentyFourHours),
            _ when left >= TimeSpan.FromHours(2) => (CancellationWindow.TwoToSixHours, rates.TwoToSixHours),
            _ => (CancellationWindow.UnderTwoHours, rates.UnderTwoHours)
        };
        return (window, CheckedProportion(paidRial, rate, 10_000));
    }

    // Nonnegative whole rials, midpoint rounded upward exactly. BigInteger keeps proportional products of two Int64 values exact.
    private static long CheckedProportion(long amount, long part, long total)
    {
        if (amount < 0 || part < 0 || total <= 0 || part > total)
            throw new ArgumentOutOfRangeException(nameof(part));
        var numerator = (BigInteger)amount * part;
        var whole = BigInteger.DivRem(numerator, total, out var remainder);
        return checked((long)(2 * remainder >= total ? whole + 1 : whole));
    }

    private static void CheckRate(int value, string parameter)
    {
        if (value is < 0 or > 10_000)
            throw new ArgumentOutOfRangeException(parameter);
    }
}
