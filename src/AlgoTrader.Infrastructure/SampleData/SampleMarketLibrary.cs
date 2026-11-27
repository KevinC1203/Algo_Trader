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
            [new BarSeriesKey(Symbol, "5 min")] = Merge("tx-5min-20241029.csv", "tx-5min-20241111.csv"),
            [new BarSeriesKey(Symbol, "14 min")] = Merge("tx-14min-20241104-1114.csv", "tx-14min-20260109-0112.csv"),
        };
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
