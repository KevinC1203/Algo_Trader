using System.Globalization;
using System.Reflection;
using System.Text.Json;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.Storage;

namespace AlgoTrader.Infrastructure.SampleData;

public sealed record McTradeLeg(
    string Strategy,
    int TradeNumber,
    int OrderNumber,
    string Action,
    string Signal,
    DateTimeOffset Time,
    double Price,
    int Quantity,
    double? Profit);

/// <summary>
/// Small slices of Kevin's MultiCharts exports. The full bar files and workbooks
/// stay out of git; these windows are large enough to draw one round-trip per study.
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
        TradeLegs = LoadLegs();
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
        // Six regimes of 50 bars. The slope flips hard enough for RSI(14) to cross 30 and 70,
        // and the move is wide enough for the bundled RSI strategy's 4% / 2% exits to close.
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

    public IReadOnlyList<McTradeLeg> TradeLegs { get; }

    public IReadOnlyDictionary<BarSeriesKey, IReadOnlyList<Bar>> Series => _merged;

    public string StrategyText(string fileName) => ReadResource(fileName);

    public IReadOnlyList<Bar> File(string name) =>
        _files.TryGetValue(name, out var bars)
            ? bars
            : throw new KeyNotFoundException($"Sample file '{name}' is not embedded.");

    public IReadOnlyList<StrategySignal> MarkersFor(string strategyName)
    {
        return TradeLegs
            .Where(leg => leg.Strategy.Equals(strategyName, StringComparison.OrdinalIgnoreCase))
            .Select(leg =>
            {
                var entry = leg.Action.StartsWith("Enter", StringComparison.Ordinal);
                var side = leg.Action.Contains("Short", StringComparison.Ordinal) ? PositionSide.Short : PositionSide.Long;
                return new StrategySignal(
                    leg.Signal,
                    entry ? SignalMarkerKind.Entry : SignalMarkerKind.Exit,
                    side,
                    leg.Time,
                    leg.Price,
                    BarIndex: -1);
            })
            .ToArray();
    }

    private IReadOnlyList<Bar> Merge(params string[] names) =>
        names.SelectMany(File).OrderBy(b => b.Timestamp).ToArray();

    private static IReadOnlyList<Bar> LoadBars(string fileName) =>
        MultiChartsBarParser.Parse(ReadResource(fileName));

    private static IReadOnlyList<McTradeLeg> LoadLegs()
    {
        using var document = JsonDocument.Parse(ReadResource("mc-trade-legs.json"));
        var legs = new List<McTradeLeg>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var date = element.GetProperty("date").GetString()!;
            var time = element.GetProperty("time").GetString()!;
            var stamp = DateTime.ParseExact(
                $"{date} {time}",
                "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None);
            legs.Add(new McTradeLeg(
                element.GetProperty("strategy").GetString()!,
                element.GetProperty("tradeNumber").GetInt32(),
                element.GetProperty("orderNumber").GetInt32(),
                element.GetProperty("action").GetString()!,
                ReadString(element.GetProperty("signal")),
                new DateTimeOffset(stamp, MultiChartsBarParser.TaiwanOffset),
                element.GetProperty("price").GetDouble(),
                element.GetProperty("quantity").GetInt32(),
                ReadOptionalDouble(element.GetProperty("profit"))));
        }

        return legs;
    }

    private static string ReadString(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonValueKind.Number => element.GetRawText(),
        _ => string.Empty,
    };

    private static double? ReadOptionalDouble(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.String when double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) => value,
        _ => null,
    };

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
