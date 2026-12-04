using System.Reflection;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using PlBar = PL2CS.Runtime.Bar;
using PlEngine = PL2CS.Runtime.BacktestEngine;
using PlInstrument = PL2CS.Runtime.Instrument;
using PlStrategy = PL2CS.Runtime.StrategyBase;
using PlContext = PL2CS.Runtime.StrategyContext;

namespace AlgoTrader.Infrastructure.PowerLanguage;

/// <summary>
/// AlgoTrader <see cref="IStrategy"/> whose backtest is PL2CS's
/// <c>BacktestEngine.Run</c>. Bar-close <see cref="OnBarClose"/> is not the fill path.
/// </summary>
public sealed class Pl2csHostedStrategy : StrategyBase
{
    /// <summary>MultiCharts signal property when the study leaves MaxBarsBack at the default.</summary>
    internal const int MultiChartsDefaultMinBarsBack = 50;

    private static readonly FieldInfo InitialValue = typeof(PL2CS.Runtime.NumVar).GetField(
        "_init",
        BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(PL2CS.Runtime.NumVar).FullName, "_init");

    private readonly Func<PlContext, PlStrategy> _factory;
    private readonly IReadOnlyList<StrategyParameter> _inputs;
    private readonly Dictionary<string, double> _overrides;

    public Pl2csHostedStrategy(
        string name,
        Func<PlContext, PlStrategy> factory,
        IReadOnlyList<StrategyParameter> inputs,
        IReadOnlyDictionary<string, double>? overrides)
    {
        Name = name;
        _factory = factory;
        _inputs = inputs;
        _overrides = new Dictionary<string, double>(overrides ?? new Dictionary<string, double>(), StringComparer.OrdinalIgnoreCase);
    }

    public override string Name { get; }

    public override string Description => "PowerLanguage study compiled by PL2CS.";

    public override IReadOnlyList<StrategyParameter> Parameters =>
        _inputs.Select(input => _overrides.TryGetValue(input.Name, out var value) ? input with { Value = value } : input).ToArray();

    public override int MaxBarsBack(int dataStream) => 0;

    /// <summary>
    /// User-specified "Maximum number of bars study will reference".
    /// TX_EKel14's MultiCharts property is 300; the .el file does not carry it.
    /// </summary>
    internal int? SpecifiedMaxBarsBack { get; set; }

    public override void OnBarClose(IStrategyContext context) =>
        throw new NotSupportedException(
            $"'{Name}' was compiled by PL2CS. Run it through IBacktestEngine so PL2CS fills the orders.");

    internal BacktestReport RunPl2cs(MultiDataSeries data, BacktestConfig config)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(config);
        config.EnsureValid();
        if (data.Streams.Any(stream => stream.Index > 2))
        {
            throw new NotSupportedException("PL2CS backtests Data1 and Data2. Data3 and later are not sent to the engine.");
        }

        var primary = data.Primary;
        var secondary = data.Streams.FirstOrDefault(stream => stream.Index == 2);
        var tick = primary.Instrument.TickSize;
        var instrument = new PlInstrument
        {
            Symbol = primary.Instrument.Symbol,
            TickSize = tick,
            PointValue = primary.Instrument.PointValue,
            CommissionPerFill = config.CommissionPerContractPerSide,
            MaxEntriesPerDirection = config.MaxEntriesPerDirection,
            MinBarsBack = MultiChartsDefaultMinBarsBack,
            SpecifiedMaxBarsBack = SpecifiedMaxBarsBack,
            PriceScale = tick == 1d ? 1d : 100d,
            MinMove = tick == 1d ? 1d : tick * 100d,
        };
        var bars1 = primary.Bars.Select(ToBar).ToArray();
        IReadOnlyList<PlBar>? bars2 = secondary is null ? null : secondary.Bars.Select(ToBar).ToArray();
        var result = PlEngine.Run(context =>
        {
            var strategy = _factory(context);
            ApplyInputs(context);
            return strategy;
        }, instrument, bars1, bars2);
        return Pl2csReportMapper.Map(Name, data, config, result);
    }

    private void ApplyInputs(PlContext context)
    {
        if (_overrides.Count == 0)
        {
            return;
        }

        foreach (var input in _inputs)
        {
            if (!_overrides.TryGetValue(input.Name, out var value))
            {
                continue;
            }

            var variable = context.Variable(input.Name);
            if (variable is null)
            {
                continue;
            }

            // BeginPass reloads Value from the private initial value, so the override has to land there.
            InitialValue.SetValue(variable, value);
            variable.Value = value;
        }
    }

    private static PlBar ToBar(Bar bar) =>
        new(bar.Timestamp.DateTime, bar.Open, bar.High, bar.Low, bar.Close, bar.Volume);
}
