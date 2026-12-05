using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.Execution;
using AlgoTrader.Application.Market;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.PowerLanguage;

namespace AlgoTrader.Infrastructure.Execution;

/// <summary>
/// Pushes every tick into a PL2CS session or a pine2py JSON-line bridge, then through the risk guard and a venue.
/// Live broker calls happen only inside <see cref="FubonVenue"/> after the gate opens. Paper mode uses the in-memory venue.
/// </summary>
public sealed class TickLiveRunner : ITickLiveRunner
{
    private readonly IMarketDataFeed _feed;
    private readonly IStrategyCatalog _catalog;
    private readonly IPowerLanguageCompiler _compiler;
    private readonly PreTradeRiskGuard _risk;
    private readonly LiveTradingGate _gate;
    private readonly ILiveAuditLog _audit;
    private readonly FubonVenue _fubon;
    private readonly LiveTradingOptions _options;
    private readonly Lock _sync = new();
    private Pl2csHostedStrategy? _power;
    private PineTickBridge? _pine;
    private SimulatedExecutionVenue? _paper;
    private TickRunMode _mode = TickRunMode.Paper;
    private TickTrigger _trigger = TickTrigger.Tick;
    private string _symbol = "";
    private string _strategyId = "";
    private int _ticks;
    private int _outOfHours;
    private int _sent;
    private int _rejected;
    private bool _running;
    private bool _flattenOnKill = true;
    private string _detail = "stopped";
    private string _session = "both";
    private bool _enforceHours = true;
    private int _orderQuantity;
    private OrderType? _orderType;
    private TimeInForce _timeInForce = TimeInForce.Rod;
    private double _duplicateWindowSeconds = 1;
    private double? _lastPrice;
    private int _fillsReported;
    private int _outsideStreak;
    private readonly Dictionary<string, DateTimeOffset> _recent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DesiredOrder> _pendingClose = new(StringComparer.Ordinal);
    private readonly LiveMinuteBarBuilder _bars = new(TradingSession.TaiwanIndexFutures);

    public TickLiveRunner(
        IMarketDataFeed feed,
        IStrategyCatalog catalog,
        IPowerLanguageCompiler compiler,
        PreTradeRiskGuard risk,
        LiveTradingGate gate,
        ILiveAuditLog audit,
        FubonVenue fubon,
        Microsoft.Extensions.Options.IOptions<LiveTradingOptions> options)
    {
        _feed = feed;
        _catalog = catalog;
        _compiler = compiler;
        _risk = risk;
        _gate = gate;
        _audit = audit;
        _fubon = fubon;
        _options = options.Value;
        _feed.TickReceived += OnTick;
    }

    public TickLiveSnapshot Snapshot => Capture();

    internal int? PineProcessId => _pine?.ProcessId;

    public async Task<TickLiveSnapshot> StartAsync(TickLiveStart request, CancellationToken cancellationToken = default)
    {
        if (request.Mode == TickRunMode.Live && !_gate.AllowBrokerOrders(request.ConfirmLive, out var reason))
        {
            _audit.Append("reject", reason);
            var refused = Capture();
            return refused with { Running = false, Detail = reason };
        }

        if (string.IsNullOrWhiteSpace(request.PineSource)
            && _catalog.TryGetPineSource(request.StrategyId, out var storedPine)
            && !string.IsNullOrWhiteSpace(storedPine))
        {
            request = request with { PineSource = storedPine };
        }

        await StopAsync(cancellationToken).ConfigureAwait(false);
        _gate.ResetKill();
        _symbol = request.Symbol;
        _strategyId = request.StrategyId;
        _mode = request.Mode;
        _trigger = request.Trigger;
        _ticks = 0;
        _outOfHours = 0;
        _sent = 0;
        _rejected = 0;
        _fillsReported = 0;
        _lastPrice = null;
        _outsideStreak = 0;
        _recent.Clear();
        _pendingClose.Clear();
        _flattenOnKill = request.FlattenOnKill;
        _enforceHours = request.EnforceTradingHours ?? _options.EnforceTradingHours;
        _session = string.IsNullOrWhiteSpace(request.Session) ? "both" : request.Session.Trim().ToLowerInvariant();
        _orderQuantity = request.OrderQuantity;
        _orderType = request.OrderType?.ToLowerInvariant() switch
        {
            "limit" => OrderType.Limit,
            "market" => OrderType.Market,
            _ => null,
        };
        _timeInForce = request.TimeInForce?.ToUpperInvariant() switch
        {
            "IOC" => TimeInForce.Ioc,
            "FOK" => TimeInForce.Fok,
            _ => TimeInForce.Rod,
        };
        _duplicateWindowSeconds = request.DuplicateWindowSeconds < 0 ? 1 : request.DuplicateWindowSeconds;
        _risk.ResetRateWindow();
        if (request.MaxOrderQuantity > 0 || request.MaxPosition > 0 || request.MaxOrdersPerMinute > 0 || request.MaxDailyLoss > 0)
        {
            var current = _risk.Limits;
            _risk.Configure(new PreTradeRiskLimits(
                request.MaxOrderQuantity > 0 ? request.MaxOrderQuantity : current.MaxOrderQuantity,
                request.MaxPosition > 0 ? request.MaxPosition : current.MaxOpenPosition,
                request.MaxDailyLoss > 0 ? request.MaxDailyLoss : current.MaxDailyLossCurrency,
                current.FatFingerTicks,
                request.MaxOrdersPerMinute > 0 ? request.MaxOrdersPerMinute : current.MaxOrdersPerMinute));
        }

        var slipPoints = Math.Max(0, request.SlippageTicks) * Instrument.TaiwanIndexFutures.TickSize;
        _paper = new SimulatedExecutionVenue(
            Instrument.TaiwanIndexFutures,
            slipPoints == 0 ? CostSchedule.None : new CostSchedule(0, 0, slipPoints));
        if (_mode == TickRunMode.Live)
        {
            var account = string.IsNullOrWhiteSpace(request.Account) ? _options.Account : request.Account;
            _fubon.Arm(true, account, request.Symbol);
            _fubon.TimeInForce = _timeInForce;
            _fubon.SessionFollowsClock = _session is "both";
            _fubon.Session = _session == "night" ? BrokerSession.Night : BrokerSession.Day;
        }

        if (!string.IsNullOrWhiteSpace(request.PineSource))
        {
            try
            {
                _pine = PineTickBridge.TryStart(request);
                if (_pine is null)
                {
                    _detail = "pine2py bridge unavailable";
                    _audit.Append("error", _detail);
                }
                else
                {
                    _detail = "pine tick bridge";
                }
            }
            catch (PineBridgeException ex)
            {
                _pine = null;
                _detail = ex.Message;
                _audit.Append("error", ex.Message);
            }
        }
        else
        {
            _power = await ResolvePowerAsync(request, cancellationToken).ConfigureAwait(false);
            if (_power is not null)
            {
                _power.ArmLive(Instrument.TaiwanIndexFutures, TimeSpan.FromHours(8), request.Trigger == TickTrigger.Tick);
                if (request.WarmupBars is { Count: > 0 })
                {
                    _power.WarmupBars(request.WarmupBars);
                }
            }

            if (_power is null)
            {
                _detail = string.IsNullOrWhiteSpace(request.StudySource)
                    ? "No PowerLanguage or Pine study is available for this strategy."
                    : "The PowerLanguage study did not compile.";
                _audit.Append("error", _detail);
            }
            else
            {
                _detail = _trigger == TickTrigger.Tick ? "PL2CS tick session" : "PL2CS bar-close session";
            }
        }

        if (_pine is null && _power is null)
        {
            _running = false;
            return Capture() with { Running = false, Detail = _detail };
        }

        _running = true;
        _audit.Append("start", $"{_mode} {_trigger} {request.Symbol}");
        await _feed.StartAsync(
            new MarketFeedRequest(request.Symbol, Replay: true, request.ReplayTicks, Math.Max(0, request.PaceMs)),
            cancellationToken).ConfigureAwait(false);
        return Capture();
    }

    public Task<TickLiveSnapshot> StopAsync(CancellationToken cancellationToken = default)
    {
        _running = false;
        FlushOutside();
        _pine?.Dispose();
        _pine = null;
        _power = null;
        _detail = "stopped";
        return _feed.StopAsync(cancellationToken).ContinueWith(_ => Capture(), CancellationToken.None);
    }

    public async Task<TickLiveSnapshot> KillAsync(CancellationToken cancellationToken = default)
    {
        _gate.Kill();
        _running = false;
        try
        {
            _fubon.CancelAll(DateTimeOffset.UtcNow);
            CancelPaperWorking(DateTimeOffset.UtcNow);
            FlattenOpenPosition(DateTimeOffset.UtcNow);
        }
        finally
        {
            _pine?.Dispose();
            _pine = null;
            _power = null;
        }

        FlushOutside();
        _audit.Append("kill", _flattenOnKill
            ? "cancelled working orders, flattened, and stopped the runner"
            : "cancelled working orders and stopped the runner");
        _detail = "killed";
        await _feed.StopAsync(cancellationToken).ConfigureAwait(false);
        return Capture();
    }

    internal void Push(Tick tick) => OnTick(tick);

    internal void RouteForTest(DesiredOrder order, Tick tick)
    {
        _running = true;
        _symbol = tick.Symbol;
        _mode = TickRunMode.Paper;
        _paper ??= new SimulatedExecutionVenue(Instrument.TaiwanIndexFutures, CostSchedule.None);
        SubmitNext(order, tick);
    }

    private void OnTick(Tick tick)
    {
        if (!_running || _gate.Killed || !string.Equals(tick.Symbol, _symbol, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (_sync)
        {
            if (_enforceHours && !InSession(tick.Timestamp))
            {
                _outOfHours++;
                _rejected++;
                _outsideStreak++;
                if (_outsideStreak == 1)
                {
                    _audit.Append("reject", $"outside Taiwan futures hours {tick.Timestamp:O}");
                }

                return;
            }

            FlushOutside();
            _ticks++;
            if (_feed.Status.Health == MarketFeedHealth.Stale)
            {
                _rejected++;
                _audit.Append("reject", "feed is stale");
                return;
            }

            if (_mode == TickRunMode.Paper && _paper is not null)
            {
                _paper.ProcessPrice(_lastPrice, tick.Price, tick.Timestamp, _ticks);
                ReportNewFills();
            }

            var closedBar = _bars.TryCloseBucket(tick.Timestamp, tick.Price, tick.Size, out var closed);
            if (closed && closedBar is not null && _pendingClose.Count > 0)
            {
                FillClose(_pendingClose.Values.ToArray(), closedBar, tick);
                _pendingClose.Clear();
            }

            if (_trigger == TickTrigger.BarClose)
            {
                if (closed && closedBar is not null)
                {
                    var orders = SafeOrders(() => _pine?.Bar(closedBar) ?? _power?.PushBar(closedBar) ?? []);
                    Route(orders, tick, closedBar);
                }
            }
            else
            {
                var orders = SafeOrders(() => _pine?.Tick(tick) ?? _power?.PushTick(tick) ?? []);
                Route(orders, tick, closed ? closedBar : null);
            }

            _lastPrice = tick.Price;
        }
    }

    private void Route(IReadOnlyList<DesiredOrder> orders, Tick tick, Bar? closedBar)
    {
        foreach (var original in orders)
        {
            var order = Adapt(original);
            if (order.Timing == OrderTiming.ThisBarOnClose)
            {
                if (closedBar is not null)
                {
                    FillClose([order], closedBar, tick);
                }
                else
                {
                    _pendingClose[Identity(order)] = order;
                }

                continue;
            }

            SubmitNext(order, tick);
        }
    }

    private void SubmitNext(DesiredOrder order, Tick tick)
    {
        var venue = Venue();
        if (IsDuplicate(order, tick))
        {
            return;
        }

        if (PyramidingBlocked(order, tick))
        {
            return;
        }

        if (venue.Working.Any(working => OrderIntentReconciler.SameIdentity(working.Spec, order)))
        {
            return;
        }

        if (!Accept(order, tick, checkDuplicate: false))
        {
            return;
        }

        venue.ApplyIntents([new OrderIntent(IntentChange.Submit, null, order)], tick.Timestamp, _ticks);
        _sent++;
        _audit.Append("route", $"{_mode} {order.Action} {order.Quantity} {order.SignalName}");
        if (_mode == TickRunMode.Paper && _paper is not null && _timeInForce is TimeInForce.Ioc or TimeInForce.Fok)
        {
            _paper.ProcessPrice(_lastPrice, tick.Price, tick.Timestamp, _ticks);
            ReportNewFills();
            var leftover = _paper.Working.Where(working => OrderIntentReconciler.SameIdentity(working.Spec, order)).ToArray();
            if (leftover.Length > 0)
            {
                _paper.ApplyIntents(
                    leftover.Select(working => new OrderIntent(IntentChange.Cancel, working.Id, working.Spec)).ToArray(),
                    tick.Timestamp,
                    _ticks);
                _audit.Append("cancel", $"{_timeInForce} unfilled {order.SignalName}");
            }
        }
    }

    private void FillClose(IReadOnlyList<DesiredOrder> orders, Bar bar, Tick tick)
    {
        var accepted = new List<DesiredOrder>();
        foreach (var order in orders)
        {
            if (!Accept(order, tick))
            {
                continue;
            }

            accepted.Add(order);
            _sent++;
            _audit.Append("route", $"{_mode} {order.Action} {order.Quantity} {order.SignalName} this bar on close");
        }

        if (accepted.Count == 0)
        {
            return;
        }

        if (_mode == TickRunMode.Paper && _paper is not null)
        {
            _paper.FillAtClose(accepted, bar, _ticks);
            ReportNewFills();
            return;
        }

        _fubon.ApplyIntents(
            accepted.Select(order => new OrderIntent(IntentChange.Submit, null, order)).ToArray(),
            tick.Timestamp,
            _ticks);
    }

    private bool PyramidingBlocked(DesiredOrder order, Tick tick)
    {
        if (order.Action is not (OrderAction.Buy or OrderAction.SellShort))
        {
            return false;
        }

        var position = Venue().Position;
        var sameDirection = order.Action == OrderAction.Buy
            ? position.Side == PositionSide.Long
            : position.Side == PositionSide.Short;
        if (position.IsFlat || !sameDirection)
        {
            return false;
        }

        var parked = Venue().Working.Where(working => working.Spec.Action == order.Action).ToArray();
        if (parked.Length > 0)
        {
            Venue().ApplyIntents(
                parked.Select(working => new OrderIntent(IntentChange.Cancel, working.Id, working.Spec)).ToArray(),
                tick.Timestamp,
                _ticks);
            _audit.Append("cancel", $"extra {order.Action} cancelled");
        }

        _rejected++;
        _audit.Append("reject", "max_entries");
        return true;
    }

    private bool IsDuplicate(DesiredOrder order, Tick tick)
    {
        var fingerprint = $"{order.SignalName}|{order.Action}|{order.Quantity}|{order.Price}";
        var window = TimeSpan.FromSeconds(_duplicateWindowSeconds);
        if (window > TimeSpan.Zero && _recent.TryGetValue(fingerprint, out var when) && tick.Timestamp - when < window)
        {
            _rejected++;
            _audit.Append("reject", $"duplicate {fingerprint}");
            return true;
        }

        return false;
    }

    private bool Accept(DesiredOrder order, Tick tick, bool checkDuplicate = true)
    {
        if (checkDuplicate && IsDuplicate(order, tick))
        {
            return false;
        }

        var fingerprint = $"{order.SignalName}|{order.Action}|{order.Quantity}|{order.Price}";
        var violations = _risk.ValidateSubmit(order, new RiskCheckContext(Venue().Position, 0, tick.Price, 1), tick.Timestamp);
        if (violations.Count > 0)
        {
            _rejected++;
            _audit.Append("reject", string.Join("; ", violations.Select(item => item.Code)));
            return false;
        }

        _recent[fingerprint] = tick.Timestamp;
        _risk.RecordSubmit(tick.Timestamp);
        return true;
    }

    private DesiredOrder Adapt(DesiredOrder order)
    {
        var quantity = order.Quantity;
        var entry = order.Action is OrderAction.Buy or OrderAction.SellShort;
        if (entry && _orderQuantity > 0)
        {
            quantity = _orderQuantity;
        }

        var type = _orderType ?? order.Type;
        double? price = order.Price;
        if (type == OrderType.Market)
        {
            price = null;
        }
        else if (type == OrderType.Limit && price is null)
        {
            price = _lastPrice ?? order.Price;
        }

        return order with { Quantity = Math.Max(1, quantity), Type = type, Price = price };
    }

    private void ReportNewFills()
    {
        if (_paper is null)
        {
            return;
        }

        for (; _fillsReported < _paper.Fills.Count; _fillsReported++)
        {
            var fill = _paper.Fills[_fillsReported];
            _power?.RecordPaperFill(fill.Time, fill.Price, fill.Quantity, fill.IntentId ?? "");
            _pine?.NotifyFill(fill);
            _audit.Append("fill", $"Paper {fill.Action} {fill.Quantity} {fill.SignalName} @ {fill.Price}");
        }
    }

    private void CancelPaperWorking(DateTimeOffset time)
    {
        if (_paper is null || _paper.Working.Count == 0)
        {
            return;
        }

        var cancelled = _paper.Working.Count;
        _paper.ApplyIntents(
            _paper.Working.Select(working => new OrderIntent(IntentChange.Cancel, working.Id, working.Spec)).ToArray(),
            time,
            _ticks);
        _audit.Append("cancel", $"paper working orders cancelled: {cancelled}");
    }

    private void FlattenOpenPosition(DateTimeOffset time)
    {
        if (!_flattenOnKill)
        {
            return;
        }

        var venue = _mode == TickRunMode.Live ? (IExecutionVenue)_fubon : _paper;
        if (venue is null || venue.Position.IsFlat)
        {
            return;
        }

        var position = venue.Position;
        var action = position.Side == PositionSide.Long ? OrderAction.Sell : OrderAction.BuyToCover;
        var price = _lastPrice ?? position.AveragePrice;
        var symbol = string.IsNullOrEmpty(_symbol) ? "TX" : _symbol;
        var tick = new Tick(time == default ? DateTimeOffset.UtcNow : time, symbol, price <= 0 ? 1 : price, 1);
        var order = new DesiredOrder("KillFlatten", action, OrderType.Market, OrderTiming.NextBar, position.Quantity, null);
        if (!Accept(order, tick))
        {
            _audit.Append("reject", "flatten blocked by risk");
            return;
        }

        venue.ApplyIntents([new OrderIntent(IntentChange.Submit, null, order)], tick.Timestamp, _ticks);
        _sent++;
        _audit.Append("flatten", $"{_mode} {action} {position.Quantity}");
        if (_mode == TickRunMode.Paper && _paper is not null)
        {
            _paper.ProcessPrice(_lastPrice, tick.Price, tick.Timestamp, _ticks);
            ReportNewFills();
        }
    }

    private IReadOnlyList<DesiredOrder> SafeOrders(Func<IReadOnlyList<DesiredOrder>> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is PineBridgeException or System.Text.Json.JsonException or InvalidOperationException)
        {
            _rejected++;
            _detail = ex.Message;
            _audit.Append("error", ex.Message);
            return [];
        }
    }

    private void FlushOutside()
    {
        if (_outsideStreak > 1)
        {
            _audit.Append("reject", $"outside Taiwan futures hours x{_outsideStreak}");
        }

        _outsideStreak = 0;
    }

    private bool InSession(DateTimeOffset time)
    {
        var local = time.ToOffset(TimeSpan.FromHours(8));
        var clock = TimeOnly.FromTimeSpan(local.TimeOfDay);
        var day = clock >= new TimeOnly(8, 45) && clock <= new TimeOnly(13, 45);
        var night = clock >= new TimeOnly(15, 0) || clock < new TimeOnly(5, 0);
        return _session switch
        {
            "day" => day,
            "night" => night,
            _ => day || night,
        };
    }

    private async Task<Pl2csHostedStrategy?> ResolvePowerAsync(TickLiveStart request, CancellationToken cancellationToken)
    {
        try
        {
            if (_catalog.CanRun(request.StrategyId) && _catalog.CreateFactory(request.StrategyId)(new Dictionary<string, double>()) is Pl2csHostedStrategy hosted)
            {
                return hosted;
            }
        }
        catch (InvalidOperationException)
        {
        }

        if (string.IsNullOrWhiteSpace(request.StudySource))
        {
            return null;
        }

        var source = request.StudySource;
        var compiled = await _compiler.CompileAsync(
            new PowerLanguageSource(request.StrategyId, source, request.StrategyId),
            cancellationToken).ConfigureAwait(false);
        return compiled.Success && compiled.CreateStrategy?.Invoke() is Pl2csHostedStrategy created ? created : null;
    }

    private IExecutionVenue Venue() => _mode == TickRunMode.Live ? _fubon : _paper!;

    private static string Identity(DesiredOrder order) =>
        $"{order.SignalName}|{order.Action}|{order.Type}|{order.Timing}";

    private TickLiveSnapshot Capture()
    {
        var venue = _mode == TickRunMode.Live ? (IExecutionVenue)_fubon : _paper;
        var broker = venue?.Position ?? Position.Flat;
        var theoretical = _mode == TickRunMode.Live ? _fubon.Theoretical : broker;
        var pnl = venue?.Trades.Sum(trade => trade.Profit) ?? 0;
        var working = venue?.Working.Select(order => new TickOrderRow(
            order.Id,
            order.Spec.SignalName,
            order.Spec.Action.ToString(),
            order.Spec.Type.ToString(),
            order.Spec.Quantity,
            order.Spec.Price)).ToArray() ?? [];
        var fills = _paper is null || _mode == TickRunMode.Live
            ? Array.Empty<TickFillRow>()
            : _paper.Fills.TakeLast(20).Select(fill => new TickFillRow(
                fill.SignalName,
                fill.Action.ToString(),
                fill.Price,
                fill.Quantity,
                fill.Time)).ToArray();
        var detail = _feed.Status.Detail == "replay complete" && _running ? $"{_detail} · replay complete" : _detail;
        return new TickLiveSnapshot(
            _running,
            _mode.ToString(),
            _trigger.ToString(),
            _symbol,
            _ticks,
            _outOfHours,
            _sent,
            _rejected,
            _gate.Killed,
            _feed.Status.Health.ToString(),
            detail,
            theoretical,
            broker,
            _fubon.Reconcile(),
            _strategyId,
            pnl,
            working,
            fills);
    }
}

/// <summary>The pine2py process reported a protocol error. The runner records it and keeps going.</summary>
public sealed class PineBridgeException : Exception
{
    public PineBridgeException(string message) : base(message)
    {
    }
}

/// <summary>Long-lived pine2py process. One JSON object per line. Missing Python leaves the bridge null.</summary>
internal sealed class PineTickBridge : IDisposable
{
    private readonly System.Diagnostics.Process _process;
    private readonly System.Text.StringBuilder _stderr = new();

    private PineTickBridge(System.Diagnostics.Process process)
    {
        _process = process;
        _process.ErrorDataReceived += (_, args) =>
        {
            if (!string.IsNullOrWhiteSpace(args.Data))
            {
                _stderr.AppendLine(args.Data);
            }
        };
        try
        {
            _process.BeginErrorReadLine();
        }
        catch (InvalidOperationException)
        {
        }
    }

    public int ProcessId => _process.Id;

    public string? LastError { get; private set; }

    private static string FindBridge()
    {
        var configured = Environment.GetEnvironmentVariable("ALGOTRADER_PINE_BRIDGE");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return configured;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "tools", "pine_live_bridge.py");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return "";
    }

    public static PineTickBridge? TryStart(TickLiveStart request)
    {
        var script = FindBridge();
        if (!File.Exists(script))
        {
            return null;
        }

        var start = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "python3",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(script);
        start.Environment["PYTHONPATH"] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(script)!, "..", "external", "pine2py"));
        System.Diagnostics.Process? process = null;
        try
        {
            process = System.Diagnostics.Process.Start(start);
            if (process is null)
            {
                return null;
            }

            process.StandardInput.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                op = "init",
                source = request.PineSource,
                symbol = request.Symbol,
                mode = request.Trigger == TickTrigger.Tick ? "Tick" : "BarClose",
                timezone = "Asia/Taipei",
                strategyId = request.StrategyId,
            }));
            process.StandardInput.Flush();
            var ready = process.StandardOutput.ReadLine();
            if (ready is null || ready.Contains("\"error\"", StringComparison.Ordinal) || !ready.Contains("\"ready\"", StringComparison.Ordinal))
            {
                var detail = ExtractDetail(ready) ?? "pine2py bridge did not become ready";
                TryKill(process);
                throw new PineBridgeException(detail);
            }

            var bridge = new PineTickBridge(process);
            if (request.WarmupBars is { Count: > 0 })
            {
                process.StandardInput.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    op = "warmup",
                    seriesId = "Data1",
                    bars = request.WarmupBars.Select(bar => new
                    {
                        time = bar.Timestamp.ToUnixTimeMilliseconds(),
                        open = bar.Open,
                        high = bar.High,
                        low = bar.Low,
                        close = bar.Close,
                        volume = bar.Volume,
                    }),
                }));
                process.StandardInput.Flush();
                var line = process.StandardOutput.ReadLine();
                if (line is not null && line.Contains("\"error\"", StringComparison.Ordinal))
                {
                    TryKill(process);
                    throw new PineBridgeException(ExtractDetail(line) ?? "pine2py warmup failed");
                }
            }

            return bridge;
        }
        catch (PineBridgeException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            if (process is not null)
            {
                TryKill(process);
            }

            return null;
        }
    }

    public IReadOnlyList<DesiredOrder> Tick(Tick tick)
    {
        Write(new
        {
            op = "tick",
            seriesId = "Data1",
            time = tick.Timestamp.ToUnixTimeMilliseconds(),
            price = tick.Price,
            volume = tick.Size,
        });
        return ReadOrders();
    }

    public IReadOnlyList<DesiredOrder> Bar(Bar bar)
    {
        Write(new
        {
            op = "bar",
            seriesId = "Data1",
            time = bar.Timestamp.ToUnixTimeMilliseconds(),
            open = bar.Open,
            high = bar.High,
            low = bar.Low,
            close = bar.Close,
            volume = bar.Volume,
        });
        return ReadOrders();
    }

    public void NotifyFill(Fill fill)
    {
        try
        {
            Write(new
            {
                op = "fill",
                intentId = fill.SignalName,
                price = fill.Price.ToString(System.Globalization.CultureInfo.InvariantCulture),
                qty = fill.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture),
                time = fill.Time.ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture),
            });
            _ = ReadOrders();
        }
        catch (PineBridgeException ex)
        {
            LastError = ex.Message;
        }
    }

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.StandardInput.WriteLine("{\"op\":\"stop\"}");
                _process.StandardInput.Flush();
                if (!_process.WaitForExit(500))
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.IO.IOException)
        {
        }

        _process.Dispose();
    }

    internal static IReadOnlyList<DesiredOrder> MapLine(string line, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(line))
        {
            return [];
        }

        using var document = System.Text.Json.JsonDocument.Parse(line);
        var root = document.RootElement;
        if (root.TryGetProperty("op", out var op) && string.Equals(op.GetString(), "error", StringComparison.OrdinalIgnoreCase))
        {
            error = root.TryGetProperty("detail", out var detail) ? detail.GetString() ?? "pine2py bridge error" : "pine2py bridge error";
            return [];
        }

        if (!root.TryGetProperty("intents", out var intents) || intents.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            return [];
        }

        var orders = new List<DesiredOrder>();
        foreach (var intent in intents.EnumerateArray())
        {
            var kind = intent.TryGetProperty("kind", out var kindElement) ? kindElement.GetString() : "order";
            if (!string.Equals(kind, "order", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (intent.TryGetProperty("replacesIntentId", out var replaces) && !string.IsNullOrEmpty(replaces.GetString()))
            {
                continue;
            }

            var name = intent.TryGetProperty("orderName", out var orderName) ? orderName.GetString() ?? "Pine" : "Pine";
            var action = (intent.TryGetProperty("action", out var actionElement) ? actionElement.GetString() : "Buy") switch
            {
                "Sell" => OrderAction.Sell,
                "SellShort" => OrderAction.SellShort,
                "BuyToCover" => OrderAction.BuyToCover,
                _ => OrderAction.Buy,
            };
            var quantity = 1;
            if (intent.TryGetProperty("qty", out var qtyElement))
            {
                var text = qtyElement.ValueKind == System.Text.Json.JsonValueKind.Number
                    ? qtyElement.GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : qtyElement.GetString();
                if (double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var qty))
                {
                    quantity = Math.Max(1, (int)Math.Round(qty));
                }
            }

            var type = (intent.TryGetProperty("orderType", out var typeElement) ? typeElement.GetString() : "Market") switch
            {
                "Stop" => OrderType.Stop,
                "Limit" => OrderType.Limit,
                _ => OrderType.Market,
            };
            var timingText = intent.TryGetProperty("timing", out var timingElement) ? timingElement.GetString() : "NextBar";
            var timing = timingText is "ThisBarClose" or "ThisBarOnClose"
                ? OrderTiming.ThisBarOnClose
                : OrderTiming.NextBar;
            double? price = null;
            if (type != OrderType.Market && intent.TryGetProperty(type == OrderType.Stop ? "stopPrice" : "price", out var priceElement))
            {
                var text = priceElement.ValueKind == System.Text.Json.JsonValueKind.Number
                    ? priceElement.GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : priceElement.GetString();
                if (double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
                {
                    price = parsed;
                }
            }

            orders.Add(new DesiredOrder(name, action, type, timing, quantity, price));
        }

        return orders;
    }

    private IReadOnlyList<DesiredOrder> ReadOrders()
    {
        if (_process.HasExited)
        {
            var exited = string.IsNullOrWhiteSpace(_stderr.ToString()) ? "pine2py bridge exited" : _stderr.ToString().Trim();
            LastError = exited;
            throw new PineBridgeException(exited);
        }

        var line = _process.StandardOutput.ReadLine();
        if (line is null)
        {
            var closed = string.IsNullOrWhiteSpace(_stderr.ToString()) ? "pine2py bridge closed its output" : _stderr.ToString().Trim();
            LastError = closed;
            throw new PineBridgeException(closed);
        }

        var orders = MapLine(line, out var error);
        if (error is not null)
        {
            LastError = error;
            throw new PineBridgeException(error);
        }

        LastError = null;
        return orders;
    }

    private void Write(object payload)
    {
        _process.StandardInput.WriteLine(System.Text.Json.JsonSerializer.Serialize(payload));
        _process.StandardInput.Flush();
    }

    private static string? ExtractDetail(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(line);
            if (document.RootElement.TryGetProperty("detail", out var detail))
            {
                return detail.GetString();
            }
        }
        catch (System.Text.Json.JsonException)
        {
            return line;
        }

        return line;
    }

    private static void TryKill(System.Diagnostics.Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }

        process.Dispose();
    }
}
