using System.Globalization;
using System.Reflection;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;
using AlgoTrader.Infrastructure.Storage;

namespace AlgoTrader.Infrastructure.SampleData;

/// <summary>
/// Embedded OHLC windows for charts and bar-source registration. Full workbooks stay outside git.
/// </summary>
public sealed class SampleMarketLibrary
{
    public const string Symbol = "TX~";

    private readonly Dictionary<string, IReadOnlyList<Bar>> _files;
    private readonly Dictionary<BarSeriesKey, IReadOnlyList<Bar>> _merged;

    public SampleMarketLibrary()
    {
        _files = new Dictionary<string, IReadOnlyList<Bar>>(StringComparer.Ordinal)
        {
            ["tx-5min-20241029.csv"] = LoadBars("tx-5min-20241029.csv"),
            ["tx-5min-20241111.csv"] = LoadBars("tx-5min-20241111.csv"),
            ["tx-14min-20241104-1114.csv"] = LoadBars("tx-14min-20241104-1114.csv"),
            ["tx-14min-20260109-0112.csv"] = LoadBars("tx-14min-20260109-0112.csv"),
        };
        _merged = new Dictionary<BarSeriesKey, IReadOnlyList<Bar>>
        {
            [new BarSeriesKey(Symbol, "1 min")] = BuildTaiwanIndexOneMinute(new DateOnly(2024, 10, 29)),
            [new BarSeriesKey(Symbol, "5 min")] = Merge("tx-5min-20241029.csv", "tx-5min-20241111.csv"),
            [new BarSeriesKey(Symbol, "14 min")] = Merge("tx-14min-20241104-1114.csv", "tx-14min-20260109-0112.csv"),
        };
    }

    /// <summary>
    /// One day session of end-labeled 1-minute bars, 08:46 through 13:45 Taipei.
    /// This is the local stand-in for a Fubon 1-minute download until live credentials are verified.
    /// </summary>
    public static IReadOnlyList<Bar> BuildTaiwanIndexOneMinute(DateOnly date)
    {
        var open = new DateTimeOffset(date.ToDateTime(new TimeOnly(8, 45)), TimeSpan.FromHours(8));
        var bars = new List<Bar>(300);
        var price = 22800d;
        double[] slopes = [16, -18, 14, -16, 12, -14];
        for (var i = 1; i <= 300; i++)
        {
            var slope = slopes[(i - 1) / 50];
            var wiggle = ((i % 7) - 3) * 1.5;
            var close = price + slope + wiggle;
            var barOpen = price;
            var high = Math.Max(barOpen, close) + 3;
            var low = Math.Min(barOpen, close) - 3;
            bars.Add(new Bar(open.AddMinutes(i), barOpen, high, low, close, 20 + (i % 9)));
            price = close;
        }

        return bars;
    }

    public IReadOnlyDictionary<BarSeriesKey, IReadOnlyList<Bar>> Series => _merged;

    public string StrategyText(string fileName) => ReadResource(fileName);

    public IReadOnlyList<Bar> File(string name) =>
        _files.TryGetValue(name, out var bars)
            ? bars
            : throw new KeyNotFoundException($"Sample file '{name}' is not embedded.");

    private IReadOnlyList<Bar> Merge(params string[] names) =>
        names.SelectMany(File).OrderBy(b => b.Timestamp).ToArray();

    private static IReadOnlyList<Bar> LoadBars(string fileName) =>
        MultiChartsBarParser.Parse(ReadResource(fileName));

    private static string ReadResource(string fileName)
    {
        var assembly = typeof(SampleMarketLibrary).Assembly;
        var name = assembly.GetManifestResourceNames().SingleOrDefault(n => n.EndsWith(fileName, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Embedded sample '{fileName}' was not found. Resources: {string.Join(", ", assembly.GetManifestResourceNames())}");
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}