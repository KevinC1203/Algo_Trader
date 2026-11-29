using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Domain.Market;
using AlgoTrader.Infrastructure.FubonNeo;

namespace AlgoTrader.Infrastructure.Market;

/// <summary>
/// Sample tick replay from stored one-minute bars, or a Fubon websocket when the SDK is linked.
/// </summary>
public sealed class LiveMarketStreamService : ILiveMarketStream, IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly IBarRepository _bars;
    private readonly IFubonMarketStreamClient _fubon;
    private CancellationTokenSource? _cts;
    private Task? _replay;
    private int _ticks;
    private int _barsEmitted;
    private DateTimeOffset? _last;
    private string? _symbol;
    private bool _running;
    private string _source = "idle";

    public LiveMarketStreamService(IBarRepository bars, IFubonMarketStreamClient fubon)
    {
        _bars = bars;
        _fubon = fubon;
    }

    public event Action<LiveMarketEvent>? EventReceived;

    public LiveStreamStatus Status
    {
        get
        {
            lock (_gate)
            {
                return new LiveStreamStatus(_running, _symbol, _source, _ticks, _barsEmitted, _last, Detail());
            }
        }
    }

    public Task<LiveStreamStatus> StartAsync(LiveStreamRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        StopReplay();
        lock (_gate)
        {
            _symbol = request.Symbol;
            _running = true;
            _ticks = 0;
            _barsEmitted = 0;
            _last = null;
            _source = request.ReplaySampleTicks || !_fubon.IsLinked ? "sample-replay" : "fubon-ws";
        }

        Emit(new LiveMarketEvent(LiveMarketEventKind.Status, request.Symbol, DateTimeOffset.UtcNow, null, null, null, $"Stream started ({_source})."));
        if (_source == "fubon-ws")
        {
            var outcome = _fubon.Subscribe(request.Symbol);
            if (!outcome.Success)
            {
                _source = "sample-replay";
                Emit(new LiveMarketEvent(LiveMarketEventKind.Status, request.Symbol, DateTimeOffset.UtcNow, null, null, null, outcome.Message));
            }
        }

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _replay = Task.Run(() => ReplayAsync(request.Symbol, _cts.Token), _cts.Token);
        return Task.FromResult(Status);
    }

    public async Task<LiveStreamStatus> StopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? symbol;
        lock (_gate)
        {
            symbol = _symbol;
            _running = false;
        }

        await StopReplayAsync().ConfigureAwait(false);
        if (symbol is not null)
        {
            _fubon.Unsubscribe(symbol);
            Emit(new LiveMarketEvent(LiveMarketEventKind.Status, symbol, DateTimeOffset.UtcNow, null, null, null, "Stream stopped."));
        }

        return Status;
    }

    private async Task ReplayAsync(string symbol, CancellationToken cancellationToken)
    {
        var series = _bars.Get(new BarSeriesKey(symbol, "1 min"));
        if (series.Count == 0)
        {
            Emit(new LiveMarketEvent(LiveMarketEventKind.Status, symbol, DateTimeOffset.UtcNow, null, null, null, "No one-minute bars to replay."));
            return;
        }

        var take = series.TakeLast(Math.Min(30, series.Count)).ToArray();
        long serial = 1;
        foreach (var bar in take)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var price in BarMagnifier.Path(bar))
            {
                var tick = new Tick(bar.Timestamp, symbol, price, 1, serial: serial++);
                Emit(new LiveMarketEvent(LiveMarketEventKind.Tick, symbol, bar.Timestamp, tick, null, null, null));
                lock (_gate)
                {
                    _ticks++;
                    _last = bar.Timestamp;
                }

                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }

            var bid = bar.Close - 1;
            var ask = bar.Close + 1;
            var book = new QuoteBookSnapshot(
                symbol,
                bar.Timestamp,
                Enumerable.Range(0, 5).Select(i => new QuoteBookLevel(bid - i, 2)).ToArray(),
                Enumerable.Range(0, 5).Select(i => new QuoteBookLevel(ask + i, 2)).ToArray());
            Emit(new LiveMarketEvent(LiveMarketEventKind.QuoteBook, symbol, bar.Timestamp, null, book, null, null));
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }
    }

    private void Emit(LiveMarketEvent evt) => EventReceived?.Invoke(evt);

    private void StopReplay()
    {
        _cts?.Cancel();
        _replay = null;
        _cts?.Dispose();
        _cts = null;
    }

    private async Task StopReplayAsync()
    {
        var task = _replay;
        StopReplay();
        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private string Detail()
    {
        lock (_gate)
        {
            return _running
                ? $"{_source} ticks={_ticks} bars={_barsEmitted}"
                : "idle";
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopReplayAsync().ConfigureAwait(false);
    }
}