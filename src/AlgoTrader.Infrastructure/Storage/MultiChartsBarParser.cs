using System.Globalization;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Infrastructure.Storage;

/// <summary>
/// Reads MultiCharts ASCII bar exports:
/// <c>&lt;Date&gt;, &lt;Time&gt;, &lt;Open&gt;, &lt;High&gt;, &lt;Low&gt;, &lt;Close&gt;, &lt;Volume&gt;</c>
/// and the same columns without angle brackets. Timestamps are the exchange clock (UTC+8 for TX).
/// </summary>
public static class MultiChartsBarParser
{
    public static readonly TimeSpan TaiwanOffset = TimeSpan.FromHours(8);

    public static IReadOnlyList<Bar> Parse(string text, TimeSpan? offset = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var zone = offset ?? TaiwanOffset;
        var bars = new List<Bar>();
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.Contains("Date", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var parts = line.Split(',');
            if (parts.Length < 6)
            {
                continue;
            }

            var date = DateTime.ParseExact(
                parts[0].Trim(),
                ["yyyy-MM-dd", "yyyy/M/d", "yyyy/MM/dd"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None);
            var time = TimeSpan.Parse(parts[1].Trim(), CultureInfo.InvariantCulture);
            var timestamp = new DateTimeOffset(date.Year, date.Month, date.Day, time.Hours, time.Minutes, time.Seconds, zone);
            bars.Add(new Bar(
                timestamp,
                ParseNumber(parts[2]),
                ParseNumber(parts[3]),
                ParseNumber(parts[4]),
                ParseNumber(parts[5]),
                parts.Length > 6 ? ParseNumber(parts[6]) : 0d));
        }

        return bars;
    }

    private static double ParseNumber(string text) =>
        double.Parse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
}
