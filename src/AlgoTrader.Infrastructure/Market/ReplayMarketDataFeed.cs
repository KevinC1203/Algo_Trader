using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Infrastructure.Market;

/// <summary>Plays a scripted tick list. Used by tests and paper mode. It does not open a socket.</summary>
public sealed class ReplayMarketDataFeed : IMarketDataFeed
{
    private readonly Lock _gate = new();
    private MarketFeedStatus _status = new(false, "", MarketFeedHealth.Idle, 0, null, "idle");
    private CancellationTokenSource? _run;
    private Task? _play;

    public MarketFeedStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public event Action<Tick>? TickReceived;

    public Task<MarketFeedStatus> StartAsync(MarketFeedRequest request, CancellationToken cancellationToken = default)
    {
        StopAsync(cancellationToken).GetAwaiter().GetResult();
        var script = request.Script ?? [];
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _run = cts;
        lock (_gate)
        {
            _status = new MarketFeedStatus(true, request.Symbol, MarketFeedHealth.Replay, 0, null, "replay");
        }

        void Play()
        {
            try
            {
                foreach (var tick in script)
                {
                    if (cts.IsCancellationRequested)
                    {
                        break;
                    }

                    var stamped = tick.Symbol == request.Symbol
                        ? tick
                        : new Tick(tick.Timestamp, request.Symbol, tick.Price, tick.Size, tick.Bid, tick.Ask, tick.Serial);
                    Note(stamped, script);
                    TickReceived?.Invoke(stamped);
                    if (request.PaceMs > 0)
                    {
                        try
                        {
                            Task.Delay(request.PaceMs, cts.Token).GetAwaiter().GetResult();
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    if (!cts.IsCancellationRequested)
                    {
                        _status = _status with { Running = false, Detail = "replay complete" };
                    }
                }
            }
        }

        if (request.PaceMs > 0)
        {
            _play = Task.Run(Play);
        }
        else
        {
            Play();
        }

        return Task.FromResult(Status);
    }

    public Task<MarketFeedStatus> StopAsync(CancellationToken cancellationToken = default)
    {
        _run?.Cancel();
        var play = _play;
        _play = null;
        if (play is not null)
        {
            try
            {
                play.Wait(TimeSpan.FromSeconds(2));
            }
            catch (OperationCanceledException)
            {
            }
            catch (AggregateException)
            {
            }
        }

        lock (_gate)
        {
            _status = _status with { Running = false, Health = MarketFeedHealth.Idle, Detail = "stopped" };
        }

        return Task.FromResult(Status);
    }

    private void Note(Tick tick, IReadOnlyList<Tick> script)
    {
        lock (_gate)
        {
            var health = MarketFeedHealth.Replay;
            if (tick.Serial is long serial && _status.Ticks > 0)
            {
                var previous = script.ElementAtOrDefault(_status.Ticks - 1)?.Serial;
                if (previous is long prior && serial > prior + 1)
                {
                    health = MarketFeedHealth.Gap;
                }
            }

            _status = _status with
            {
                Ticks = _status.Ticks + 1,
                LastTickTime = tick.Timestamp,
                Health = health,
            };
        }
    }
}
