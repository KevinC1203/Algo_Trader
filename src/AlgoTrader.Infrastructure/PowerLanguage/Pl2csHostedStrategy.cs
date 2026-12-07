using System.Reflection;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using PlBar = PL2CS.Runtime.Bar;
using PlEngine = PL2CS.Runtime.BacktestEngine;
using PlInstrument = PL2CS.Runtime.Instrument;
using PlStrategy = PL2CS.Runtime.StrategyBase;
using PlContext = PL2CS.Runtime.StrategyContext;

namespace AlgoTrader.Infrastructure.PowerLanguage;

/// <summary>
/// AlgoTrader <see cref="IStrategy"/> for a PL2CS study.
/// A full backtest uses PL2CS <c>BacktestEngine.Run</c>, which is a warmup of
/// <see cref="PL2CS.Runtime.LiveSession"/> plus <c>Complete</c>.
/// <see cref="OnBarClose"/> feeds that same session one bar at a time and submits
/// the returned intents on the strategy context, so paper trading and
/// <c>SimulatedExecutionVenue</c> can work them. Those intents are not sent to Fubon.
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
    private PL2CS.Runtime.LiveSession? _session;
    private DateTimeOffset? _lastPrimary;
    private DateTimeOffset? _lastSecondary;
    private bool _tickMode;
    private Instrument? _liveInstrument;
    private TimeSpan _liveOffset = TimeSpan.FromHours(8);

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
    /// Some workbooks set MaxBarsBack above 50; the .el text alone may not carry it.
    /// </summary>
    internal int? SpecifiedMaxBarsBack { get; set; }

    public override void OnInit(IStrategyContext context) => EnsureSession(context);

    public override void OnBarClose(IStrategyContext context)
    {
        var session = EnsureSession(context);
        if (context.DataStreamCount >= 2)
        {
            var secondary = context.Bar(2);
            if (_lastSecondary != secondary.Timestamp)
            {
                _lastSecondary = secondary.Timestamp;
                Submit(context, session.OnBar("Data2", ToLiveBar(secondary)));
            }
        }

        var primary = context.Bar(1);
        if (_lastPrimary == primary.Timestamp)
        {
            return;
        }

        _lastPrimary = primary.Timestamp;
        Submit(context, session.OnBar("Data1", ToLiveBar(primary)));
    }

    /// <summary>Arms the PL2CS session for bar-close or intrabar ticks. Call this before the first print.</summary>
    public void ArmLive(Instrument instrument, TimeSpan offset, bool ticks)
    {
        _tickMode = ticks;
        _liveInstrument = instrument;
        _liveOffset = offset;
        _session = null;
    }

    /// <summary>Arms the PL2CS session for intrabar ticks. Call this before the first tick.</summary>
    public void ArmTicks(Instrument instrument, TimeSpan offset) => ArmLive(instrument, offset, ticks: true);

    /// <summary>One closed bar. Returns the intents for that bar. Does not call a broker.</summary>
    public IReadOnlyList<DesiredOrder> PushBar(Bar bar)
    {
        var session = EnsureLive();
        return ToDesired(session.OnBar("Data1", ToLiveBar(bar)));
    }

    public void WarmupBars(IReadOnlyList<Bar> bars)
    {
        var session = EnsureLive();
        session.Warmup(new Dictionary<string, IReadOnlyList<PL2CS.Runtime.LiveBar>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Data1"] = bars.Select(ToLiveBar).ToArray(),
        });
    }

    /// <summary>One trade print. Returns the order intents the session wants the venue to work. Does not call a broker.</summary>
    public IReadOnlyList<DesiredOrder> PushTick(Tick tick)
    {
        var session = EnsureLive();
        var intents = session.OnTick("Data1", new PL2CS.Runtime.LiveTick
        {
            Time = tick.Timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture),
            Price = PL2CS.Runtime.LiveJson.Dec(tick.Price),
            Volume = PL2CS.Runtime.LiveJson.Dec(tick.Size),
        });
        return ToDesired(intents);
    }

    /// <summary>Reports a paper fill on the live session. A still-working intent updates the theoretical book. It does not call Fubon.</summary>
    public void RecordPaperFill(DateTimeOffset time, double price, int quantity, string intentId = "")
    {
        _session?.OnFill(new PL2CS.Runtime.FillReport
        {
            IntentId = intentId,
            Price = PL2CS.Runtime.LiveJson.Dec(price),
            Qty = quantity.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Time = time.ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture),
        });
    }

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

    private PL2CS.Runtime.LiveSession EnsureLive()
    {
        if (_liveInstrument is null)
        {
            throw new InvalidOperationException("Call ArmTicks before pushing ticks.");
        }

        return EnsureSession(null);
    }

    private PL2CS.Runtime.LiveSession EnsureSession(IStrategyContext? context)
    {
        if (_session is not null)
        {
            return _session;
        }

        var instrument = _liveInstrument ?? context!.Instrument;
        var tick = instrument.TickSize;
        var offset = _liveInstrument is null ? context!.Time.Offset : _liveOffset;
        var offsetText = (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture);
        var session = new PL2CS.Runtime.LiveSession(ctx =>
        {
            var strategy = _factory(ctx);
            ApplyInputs(ctx);
            return strategy;
        });
        var symbol = instrument.Symbol;
        var series = new List<PL2CS.Runtime.SeriesSpec> { new("Data1", "1", symbol) };
        if (_liveInstrument is null && context!.DataStreamCount >= 2)
        {
            series.Add(new PL2CS.Runtime.SeriesSpec("Data2", "1", symbol));
        }

        session.Initialize(new PL2CS.Runtime.LiveConfig
        {
            StrategyId = Name,
            Symbols = [instrument.Symbol],
            Series = series,
            Mode = _tickMode ? "Tick" : "BarClose",
            PointValue = PL2CS.Runtime.LiveJson.Dec(instrument.PointValue),
            SessionTemplateId = "calendar-day",
            StopMode = "Local",
            TimeOffset = offsetText,
            Timezone = offset == TimeSpan.FromHours(8) ? "Asia/Taipei" : null,
            TickSize = PL2CS.Runtime.LiveJson.Dec(instrument.TickSize),
            PriceScale = PL2CS.Runtime.LiveJson.Dec(tick == 1d ? 1d : 100d),
            MinMove = PL2CS.Runtime.LiveJson.Dec(tick == 1d ? 1d : tick * 100d),
            MinBarsBack = MultiChartsDefaultMinBarsBack,
            SpecifiedMaxBarsBack = SpecifiedMaxBarsBack,
            MaxEntriesPerDirection = Math.Max(1, context?.MaxEntriesPerDirection ?? 1),
            RecalculateOnData2Close = context is not null && context.DataStreamCount >= 2,
        });
        _session = session;
        return session;
    }

    private static IReadOnlyList<DesiredOrder> ToDesired(IReadOnlyList<PL2CS.Runtime.LiveIntent> intents)
    {
        var orders = new List<DesiredOrder>();
        foreach (var intent in intents)
        {
            if (intent is not PL2CS.Runtime.OrderIntent order)
            {
                continue;
            }

            if (!PL2CS.Runtime.LiveJson.TryQty(order.Qty, out var qtyDecimal, out _))
            {
                continue;
            }

            var quantity = Math.Max(1, (int)decimal.Truncate(qtyDecimal));
            var type = order.OrderType switch
            {
                "Stop" => OrderType.Stop,
                "Limit" => OrderType.Limit,
                _ => OrderType.Market,
            };
            var price = type switch
            {
                OrderType.Stop => PL2CS.Runtime.LiveJson.Num(order.StopPrice),
                OrderType.Limit => PL2CS.Runtime.LiveJson.Num(order.Price),
                _ => (double?)null,
            };
            var timing = order.Timing.Equals("ThisBarClose", StringComparison.OrdinalIgnoreCase)
                ? OrderTiming.ThisBarOnClose
                : OrderTiming.NextBar;
            var action = order.Action switch
            {
                "Sell" => OrderAction.Sell,
                "SellShort" => OrderAction.SellShort,
                "BuyToCover" => OrderAction.BuyToCover,
                _ => OrderAction.Buy,
            };
            orders.Add(new DesiredOrder(
                string.IsNullOrWhiteSpace(order.OrderName) ? order.Action : order.OrderName,
                action,
                type,
                timing,
                quantity,
                price,
                order.IntentId));
        }

        return orders;
    }

    private static void Submit(IStrategyContext context, IReadOnlyList<PL2CS.Runtime.LiveIntent> intents)
    {
        foreach (var intent in intents)
        {
            if (intent is not PL2CS.Runtime.OrderIntent order)
            {
                continue;
            }

            if (!PL2CS.Runtime.LiveJson.TryQty(order.Qty, out var qtyDecimal, out _))
            {
                continue;
            }

            var quantity = Math.Max(1, (int)decimal.Truncate(qtyDecimal));
            var stop = PL2CS.Runtime.LiveJson.Num(order.StopPrice);
            var limit = PL2CS.Runtime.LiveJson.Num(order.Price);
            var request = order.Timing.Equals("ThisBarClose", StringComparison.OrdinalIgnoreCase)
                ? OrderRequest.ThisBarOnClose()
                : order.OrderType switch
                {
                    "Stop" => OrderRequest.NextBarStop(stop),
                    "Limit" => OrderRequest.NextBarLimit(limit),
                    _ => OrderRequest.NextBarMarket(),
                };
            var signal = string.IsNullOrWhiteSpace(order.OrderName) ? order.Action : order.OrderName;
            switch (order.Action)
            {
                case "Buy":
                    context.Buy(signal, quantity, request);
                    break;
                case "Sell":
                    context.Sell(signal, quantity, request);
                    break;
                case "SellShort":
                    context.SellShort(signal, quantity, request);
                    break;
                case "BuyToCover":
                    context.BuyToCover(signal, quantity, request);
                    break;
            }
        }
    }

    private static PL2CS.Runtime.LiveBar ToLiveBar(Bar bar) => new()
    {
        Time = bar.Timestamp.ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture),
        Open = PL2CS.Runtime.LiveJson.Dec(bar.Open),
        High = PL2CS.Runtime.LiveJson.Dec(bar.High),
        Low = PL2CS.Runtime.LiveJson.Dec(bar.Low),
        Close = PL2CS.Runtime.LiveJson.Dec(bar.Close),
        Volume = PL2CS.Runtime.LiveJson.Dec(bar.Volume),
    };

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
