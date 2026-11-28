using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.Market;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Execution;

/// <summary>
/// Subscribes to <see cref="ILiveMarketStream"/>, records ticks, closes one-minute bars,
/// and evaluates <see cref="IStrategy"/> on each bar close. Desired orders go to
/// <see cref="ILiveTradingCoordinator"/>.
/// </summary>
public sealed class LiveStrategyRunner : ILiveStrategyRunner, IDisposable
{
    private readonly Lock _gate = new();
    private readonly ILiveMarketStream _stream;
    private readonly ILiveTradingCoordinator _trading;
    private readonly IStrategyCatalog _catalog;
    private readonly ITickRecorder _ticks;
    private readonly List<Bar> _bars = [];
    private LiveMinuteBarBuilder? _builder;
    private ResearchStrategyContext? _context;
    private IStrategy? _strategy;
    private ResearchConfig? _config;
    private bool _intrabar;
    private bool _running;
    private string? _strategyId;
    private string? _symbol;
    private int _barsEvaluated;
    private int _ticksEvaluated;
    private DateTimeOffset? _lastBar;

    public LiveStrategyRunner(
        ILiveMarketStream stream,
        ILiveTradingCoordinator trading,
        IStrategyCatalog catalog,
        ITickRecorder ticks)
    {
        _stream = stream;
        _trading = trading;
        _catalog = catalog;
        _ticks = ticks;
        _stream.EventReceived += OnStreamEvent;
    }

    public LiveRunnerSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return new LiveRunnerSnapshot(_running, _strategyId, _symbol, _barsEvaluated, _ticksEvaluated, _lastBar, _stream.Status.Detail);
            }
        }
    }

    public async Task<LiveRunnerSnapshot> StartAsync(LiveRunnerStartRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_running)
            {
                throw new InvalidOperationException("Live strategy runner is already active.");
            }
        }

        var strategy = _catalog.CreateFactory(request.StrategyId)(request.Inputs ?? new Dictionary<string, double>());
        var session = TradingSession.TaiwanIndexFutures;
        var config = new ResearchConfig
        {
            IntrabarOrderGeneration = request.IntrabarOrderGeneration,
            Session = session,
        };

        lock (_gate)
        {
            _strategy = strategy;
            _strategyId = request.StrategyId;
            _symbol = request.Symbol;
            _config = config;
            _intrabar = request.IntrabarOrderGeneration;
            _bars.Clear();
            _barsEvaluated = 0;
            _ticksEvaluated = 0;
            _lastBar = null;
            _builder = new LiveMinuteBarBuilder(session);
            _context = BuildContext();
            _running = true;
        }

        strategy.OnInit(_context!);
        await _trading.ArmAsync(new LiveTradingArmRequest(request.Symbol, BrokerSession.Day, TimeInForce.Rod, null), cancellationToken)
            .ConfigureAwait(false);
        if (!_stream.Status.Running || !string.Equals(_stream.Status.Symbol, request.Symbol, StringComparison.Ordinal))
        {
            await _stream.StartAsync(new LiveStreamRequest(request.Symbol, ReplaySampleTicks: true), cancellationToken).ConfigureAwait(false);
        }

        return Snapshot;
    }

    public Task<LiveRunnerSnapshot> StopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _running = false;
            _strategy = null;
            _context = null;
            _builder = null;
            _config = null;
        }

        return Task.FromResult(Snapshot);
    }

    private void OnStreamEvent(LiveMarketEvent evt)
    {
        if (evt.Kind == LiveMarketEventKind.Tick && evt.Tick is not null)
        {
            HandleTick(evt.Tick);
        }
        else if (evt.Kind == LiveMarketEventKind.BarClose && evt.Bar is not null)
        {
            HandleBarClose(evt.Bar);
        }
    }

    private void HandleTick(Tick tick)
    {
        LiveMinuteBarBuilder? builder;
        IStrategy? strategy;
        ResearchStrategyContext? context;
        string? symbol;
        bool running;
        bool intrabar;
        lock (_gate)
        {
            running = _running;
            builder = _builder;
            strategy = _strategy;
            context = _context;
            symbol = _symbol;
            intrabar = _intrabar;
        }

        if (!running || builder is null || strategy is null || context is null || symbol is null)
        {
            return;
        }

        if (!string.Equals(tick.Symbol, symbol, StringComparison.Ordinal))
        {
            return;
        }

        if (!tick.Serial.HasValue || !_ticks.HasSerial(tick.Symbol, tick.Serial.Value))
        {
            _ticks.Record(tick);
        }

        lock (_gate)
        {
            _ticksEvaluated++;
        }

        var bar = builder.TryCloseBucket(tick.Timestamp, tick.Price, tick.Size, out var closed);
        if (closed && bar is not null)
        {
            AppendBar(bar);
            EvaluateBarClose(strategy);
        }

        if (!intrabar || _bars.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            PublishPosition(context, _bars.Count - 1);
        }

        context.Phase = StrategyPhase.Tick;
        strategy.OnTick(context, tick);
        strategy.OnEvaluate(context, StrategyEventKind.Tick);
        FlushDesired(context, tick.Price);
    }

    private void HandleBarClose(Bar bar)
    {
        IStrategy? strategy;
        bool running;
        lock (_gate)
        {
            running = _running;
            strategy = _strategy;
        }

        if (!running || strategy is null)
        {
            return;
        }

        AppendBar(bar);
        EvaluateBarClose(strategy);
    }

    private void AppendBar(Bar bar)
    {
        lock (_gate)
        {
            _bars.Add(bar);
            _lastBar = bar.Timestamp;
            _context = BuildContext();
        }
    }

    private ResearchStrategyContext BuildContext()
    {
        var copy = _bars.ToArray();
        var data = new MultiDataSeries(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(1), copy),
        ]);
        var days = new CalendarDayCalculator(copy);
        return new ResearchStrategyContext(data, _config!, days, _intrabar);
    }

    private void EvaluateBarClose(IStrategy strategy)
    {
        ResearchStrategyContext? context;
        int index;
        lock (_gate)
        {
            if (_bars.Count == 0 || _context is null)
            {
                return;
            }

            index = _bars.Count - 1;
            context = _context;
            _barsEvaluated++;
        }

        PublishPosition(context, index);
        context.BeginOrders();
        context.Phase = StrategyPhase.BarClose;
        strategy.OnEvaluate(context, StrategyEventKind.BarClose);
        strategy.OnBarClose(context);
        FlushDesired(context, _bars[index].Close);
    }

    private void PublishPosition(ResearchStrategyContext context, int index)
    {
        var aligned = new AlignedBar(index, _bars[index], new Dictionary<int, DataStreamSnapshot> { [1] = new(1, index + 1, _bars[index]) });
        context.BeginBar(aligned);
        var theoretical = _trading.Snapshot.Theoretical;
        context.MarketPosition = theoretical.IsFlat ? PositionSide.Flat : theoretical.Side;
        context.CurrentContracts = theoretical.Quantity;
        context.EntryPrice = theoretical.IsFlat ? 0 : theoretical.AveragePrice;
        context.OpenPositionProfit = 0;
    }

    private void FlushDesired(ResearchStrategyContext context, double referencePrice)
    {
        if (context.Desired.Count == 0)
        {
            return;
        }

        try
        {
            _ = _trading.ApplyDesiredAsync(context.Desired.ToArray(), referencePrice);
        }
        catch
        {
            // disarmed or rejected
        }
    }

    public void Dispose()
    {
        _stream.EventReceived -= OnStreamEvent;
    }
}