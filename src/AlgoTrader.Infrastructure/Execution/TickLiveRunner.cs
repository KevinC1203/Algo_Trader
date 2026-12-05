using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.Execution;
using AlgoTrader.Domain.Market;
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
    private bool _confirm;
    private string _symbol = "";
    private int _ticks;
    private int _sent;
    private int _rejected;
    private bool _running;
    private string _detail = "stopped";
    private readonly Dictionary<string, DateTimeOffset> _recent = new(StringComparer.Ordinal);
    private readonly List<Bar> _forming = [];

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

    public async Task<TickLiveSnapshot> StartAsync(TickLiveStart request, CancellationToken cancellationToken = default)
    {
        _mode = request.Mode;
        if (request.Mode == TickRunMode.Live && !_gate.AllowBrokerOrders(request.ConfirmLive, out var reason))
        {
            _running = false;
            _detail = reason;
            _audit.Append("reject", reason);
            return Capture();
        }

        await StopAsync(cancellationToken).ConfigureAwait(false);
        _gate.ResetKill();
        _symbol = request.Symbol;
        _mode = request.Mode;
        _trigger = request.Trigger;
        _confirm = request.ConfirmLive;
        _ticks = 0;
        _sent = 0;
        _rejected = 0;
        _recent.Clear();
        _paper = new SimulatedExecutionVenue(Instrument.TaiwanIndexFutures, CostSchedule.None);
        if (_mode == TickRunMode.Live)
        {
            _fubon.Arm(true, _options.Account, request.Symbol);
        }

        if (!string.IsNullOrWhiteSpace(request.PineSource))
        {
            _pine = PineTickBridge.TryStart(request);
            _detail = _pine is null ? "pine2py bridge unavailable; bar-close IR remains the fallback" : "pine tick bridge";
        }
        else
        {
            _power = await ResolvePowerAsync(request, cancellationToken).ConfigureAwait(false);
            if (_power is not null && request.Trigger == TickTrigger.Tick)
            {
                _power.ArmTicks(Instrument.TaiwanIndexFutures, TimeSpan.FromHours(8));
                if (request.WarmupBars is { Count: > 0 })
                {
                    _power.WarmupBars(request.WarmupBars);
                }
            }

            _detail = _trigger == TickTrigger.Tick ? "PL2CS tick session" : "PL2CS bar-close session";
        }

        _running = true;
        _audit.Append("start", $"{_mode} {_trigger} {request.Symbol}");
        await _feed.StartAsync(new MarketFeedRequest(request.Symbol, Replay: true, request.WarmupBars is null ? null : []), cancellationToken).ConfigureAwait(false);
        return Capture();
    }

    public Task<TickLiveSnapshot> StopAsync(CancellationToken cancellationToken = default)
    {
        _running = false;
        _pine?.Dispose();
        _pine = null;
        _power = null;
        _detail = "stopped";
        return _feed.StopAsync(cancellationToken).ContinueWith(_ => Capture(), cancellationToken);
    }

    public async Task<TickLiveSnapshot> KillAsync(CancellationToken cancellationToken = default)
    {
        _gate.Kill();
        _running = false;
        _fubon.CancelAll(DateTimeOffset.UtcNow);
        _audit.Append("kill", "cancelled working orders and stopped the runner");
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
        Apply(order, tick);
    }

    private void OnTick(Tick tick)
    {
        if (!_running || _gate.Killed || !string.Equals(tick.Symbol, _symbol, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (_sync)
        {
            _ticks++;
            if (_options.EnforceTradingHours && !LiveTradingGate.InTaiwanFuturesHours(tick.Timestamp))
            {
                _rejected++;
                _audit.Append("reject", $"outside Taiwan futures hours {tick.Timestamp:O}");
                return;
            }

            if (_feed.Status.Health == MarketFeedHealth.Stale)
            {
                _rejected++;
                _audit.Append("reject", "feed is stale");
                return;
            }

            IReadOnlyList<DesiredOrder> orders = _trigger == TickTrigger.BarClose
                ? CloseBucket(tick)
                : _pine?.Tick(tick) ?? _power?.PushTick(tick) ?? [];
            foreach (var order in orders)
            {
                Apply(order, tick);
            }
        }
    }

    private void Apply(DesiredOrder order, Tick tick)
    {
        var venue = Venue();
        var fingerprint = $"{order.SignalName}|{order.Action}|{order.Quantity}|{order.Price}";
        if (_recent.TryGetValue(fingerprint, out var when) && tick.Timestamp - when < TimeSpan.FromSeconds(1))
        {
            _rejected++;
            _audit.Append("reject", $"duplicate {fingerprint}");
            return;
        }

        var violations = _risk.ValidateSubmit(order, new RiskCheckContext(venue.Position, 0, tick.Price, 1), tick.Timestamp);
        if (violations.Count > 0)
        {
            _rejected++;
            _audit.Append("reject", string.Join("; ", violations.Select(item => item.Code)));
            return;
        }

        _recent[fingerprint] = tick.Timestamp;
        _risk.RecordSubmit(tick.Timestamp);
        venue.ApplyIntents([new OrderIntent(IntentChange.Submit, null, order)], tick.Timestamp, _ticks);
        _sent++;
        _audit.Append("route", $"{_mode} {order.Action} {order.Quantity} {order.SignalName}");
    }

    private IReadOnlyList<DesiredOrder> CloseBucket(Tick tick)
    {
        _forming.Add(new Bar(tick.Timestamp, tick.Price, tick.Price, tick.Price, tick.Price, tick.Size));
        if (_forming.Count < 2 || _forming[0].Timestamp.Minute == tick.Timestamp.Minute)
        {
            return [];
        }

        var closed = _forming[^2];
        return _power?.PushTick(new Tick(closed.Timestamp, tick.Symbol, closed.Close, closed.Volume)) ?? [];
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

        var compiled = await _compiler.CompileAsync(
            new PowerLanguageSource(request.StrategyId, "if close > open then buy(\"T\") 1 contracts next bar at market;", request.StrategyId),
            cancellationToken).ConfigureAwait(false);
        return compiled.Success && compiled.CreateStrategy?.Invoke() is Pl2csHostedStrategy created ? created : null;
    }

    private IExecutionVenue Venue() => _mode == TickRunMode.Live ? _fubon : _paper!;

    private TickLiveSnapshot Capture()
    {
        var venue = _mode == TickRunMode.Live ? (IExecutionVenue)_fubon : _paper;
        var broker = venue?.Position ?? Position.Flat;
        var theoretical = _fubon.Theoretical;
        return new TickLiveSnapshot(
            _running,
            _mode.ToString(),
            _trigger.ToString(),
            _symbol,
            _ticks,
            _sent,
            _rejected,
            _gate.Killed,
            _feed.Status.Health.ToString(),
            _detail,
            theoretical,
            broker,
            _fubon.Reconcile());
    }
}

/// <summary>Long-lived pine2py process. One JSON object per line. Missing Python leaves the bridge null.</summary>
internal sealed class PineTickBridge : IDisposable
{
    private readonly System.Diagnostics.Process _process;

    private PineTickBridge(System.Diagnostics.Process process) => _process = process;

    private static string FindBridge()
    {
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
        try
        {
            var process = System.Diagnostics.Process.Start(start);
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
            return new PineTickBridge(process);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            return null;
        }
    }

    public IReadOnlyList<DesiredOrder> Tick(Tick tick)
    {
        _process.StandardInput.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            op = "tick",
            seriesId = "Data1",
            time = tick.Timestamp.ToUnixTimeMilliseconds(),
            price = tick.Price,
            volume = tick.Size,
        }));
        _process.StandardInput.Flush();
        var line = _process.StandardOutput.ReadLine();
        if (string.IsNullOrWhiteSpace(line))
        {
            return [];
        }

        using var document = System.Text.Json.JsonDocument.Parse(line);
        if (!document.RootElement.TryGetProperty("intents", out var intents))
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

            var name = intent.TryGetProperty("orderName", out var orderName) ? orderName.GetString() ?? "Pine" : "Pine";
            orders.Add(new DesiredOrder(name, OrderAction.Buy, OrderType.Market, OrderTiming.NextBar, 1, null));
        }

        return orders;
    }

    public void Dispose()
    {
        try
        {
            _process.StandardInput.WriteLine("{\"op\":\"stop\"}");
            _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }

        _process.Dispose();
    }
}
