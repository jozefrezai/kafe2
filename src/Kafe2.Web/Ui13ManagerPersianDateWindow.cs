using System.Globalization;

namespace Kafe2.Web;

/// <summary>Optional strict inclusive Persian-day window for manager queues.</summary>
internal static class Ui13ManagerPersianDateWindow
{
    private static readonly TimeZoneInfo Tehran = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");

    internal static bool TryRead(IQueryCollection filters, out DateTimeOffset? startUtc, out DateTimeOffset? endUtc)
    {
        startUtc = endUtc = null;
        if (!filters.ContainsKey("from") && !filters.ContainsKey("through")) return true;
        if (filters["from"].Count != 1 || filters["through"].Count != 1 ||
            !TryDay(filters["from"][0], out var from) || !TryDay(filters["through"][0], out var through) ||
            through < from || through.DayNumber - from.DayNumber > 365) return false;
        var start = from.ToDateTime(TimeOnly.MinValue);
        var end = through.AddDays(1).ToDateTime(TimeOnly.MinValue);
        if (Tehran.IsInvalidTime(start) || Tehran.IsInvalidTime(end) ||
            Tehran.IsAmbiguousTime(start) || Tehran.IsAmbiguousTime(end)) return false;
        startUtc = TimeZoneInfo.ConvertTimeToUtc(start, Tehran);
        endUtc = TimeZoneInfo.ConvertTimeToUtc(end, Tehran);
        return true;
    }

    private static bool TryDay(string? raw, out DateOnly date)
    {
        date = default;
        if (raw is not { Length: 10 } || raw[4] != '/' || raw[7] != '/') return false;
        Span<char> ascii = stackalloc char[10];
        for (var i = 0; i < raw.Length; i++)
        {
            if (i is 4 or 7) continue;
            ascii[i] = raw[i] switch
            {
                >= '0' and <= '9' => raw[i],
                >= '۰' and <= '۹' => (char)('0' + raw[i] - '۰'),
                >= '٠' and <= '٩' => (char)('0' + raw[i] - '٠'),
                _ => '\0'
            };
            if (ascii[i] == '\0') return false;
        }
        var year = int.Parse(ascii[..4], CultureInfo.InvariantCulture);
        var month = int.Parse(ascii.Slice(5, 2), CultureInfo.InvariantCulture);
        var day = int.Parse(ascii.Slice(8, 2), CultureInfo.InvariantCulture);
        if (year is < 1280 or > 1600) return false;
        try { date = DateOnly.FromDateTime(new PersianCalendar().ToDateTime(year, month, day, 0, 0, 0, 0)); return true; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

}
