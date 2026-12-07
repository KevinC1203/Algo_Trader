using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Market;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.PineScript;
using AlgoTrader.Infrastructure.PowerLanguage;
using AlgoTrader.Infrastructure.SampleData;

namespace AlgoTrader.Tests;

internal static class TestSupport
{
    public const string DefaultStrategyId = BuiltInStrategies.DefaultId;

    public static IReadOnlyList<IStrategyImporter> CatalogImporters() =>
    [
        new PowerLanguageStrategyImporter(new Pl2csPowerLanguageCompiler()),
    ];

    public static SampleStrategyCatalog SampleCatalog(IBacktestBarLibrary? bars = null) =>
        new(Engine(), new SampleMarketLibrary(), CatalogImporters(), bars);
    public static Bar Bar(string iso, double open, double high, double low, double close, double volume = 1) =>
        new(DateTimeOffset.Parse(iso), open, high, low, close, volume);

    public static MultiDataSeries Series(params Bar[] bars) =>
        new(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(5), bars),
        ]);

    public static BacktestEngine Engine() => new(new MultiDataSynchronizer());

    public static BacktestReport Run(IStrategy strategy, BacktestConfig? config = null, params Bar[] bars) =>
        Engine().Run(strategy, Series(bars), config ?? new BacktestConfig());
}

internal sealed class ScriptStrategy : StrategyBase
{
    private readonly Action<IStrategyContext> _onBar;
    private readonly Action<IStrategyContext, Tick>? _onTick;
    private readonly Dictionary<int, int> _maxBarsBack;

    public ScriptStrategy(
        Action<IStrategyContext> onBar,
        Action<IStrategyContext, Tick>? onTick = null,
        Dictionary<int, int>? maxBarsBack = null)
    {
        _onBar = onBar;
        _onTick = onTick;
        _maxBarsBack = maxBarsBack ?? [];
    }

    public override string Name => "script";

    public override int MaxBarsBack(int dataStream) =>
        _maxBarsBack.TryGetValue(dataStream, out var value) ? value : 0;

    public override void OnBarClose(IStrategyContext context) => _onBar(context);

    public override void OnTick(IStrategyContext context, Tick tick) => _onTick?.Invoke(context, tick);
}
