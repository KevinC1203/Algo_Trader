using System.Globalization;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Infrastructure.Market;

/// <summary>
/// Reads a tick file shaped like time,price,size[,bid,ask]. A header row is optional.
/// Times without an offset are treated as Asia/Taipei (UTC+8).
/// </summary>
public static class TickCsvReader
{
    public static IReadOnlyList<Tick> Parse(string csv, string symbol)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        var ticks = new List<Tick>();
        if (string.IsNullOrWhiteSpace(csv))
        {
            return ticks;
        }

        long serial = 1;
        foreach (var raw in csv.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.StartsWith('#'))
            {
                continue;
            }

            var parts = raw.Split([',', '\t', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                continue;
            }

            if (!TryTime(parts[0], out var time) || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var price))
            {
                continue;
            }

            var size = 1d;
            if (parts.Length > 2 && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedSize))
            {
                size = parsedSize;
            }

            double? bid = parts.Length > 3 && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedBid) ? parsedBid : null;
            double? ask = parts.Length > 4 && double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedAsk) ? parsedAsk : null;
            ticks.Add(new Tick(time, symbol, price, size, bid, ask, serial++));
        }

        return ticks;
    }

    private static bool TryTime(string text, out DateTimeOffset time)
    {
        var zoned = text.Contains('+') || text.EndsWith('Z') || text.EndsWith('z');
        if (zoned && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out time))
        {
            return true;
        }

        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var wall))
        {
            time = new DateTimeOffset(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified), TimeSpan.FromHours(8));
            return true;
        }

        time = default;
        return false;
    }
}
