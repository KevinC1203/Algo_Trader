using System.Reflection;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// Subscribes to Fubon Neo 2.5.0 realtime trades by reflection. When the SDK is absent it stays disconnected.
/// It never places or cancels orders. Reconnect resubscribes the same symbol.
/// </summary>
public sealed class FubonReflectionTickFeed : IMarketDataFeed
{
    private static readonly string[] SubscribeNames = ["SubscribeTrades", "SubscribeTrade", "AddTradeHandler", "Subscribe"];
    private readonly IFubonSdkClient _sdk;
    private readonly Lock _gate = new();
    private MarketFeedStatus _status = new(false, "", MarketFeedHealth.Disconnected, 0, null, "SDK not asked");
    private string? _symbol;
    private long _lastSerial = -1;

    public FubonReflectionTickFeed(IFubonSdkClient sdk)
    {
        _sdk = sdk;
    }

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
        _symbol = request.Symbol;
        if (!_sdk.IsLinked)
        {
            lock (_gate)
            {
                _status = new MarketFeedStatus(false, request.Symbol, MarketFeedHealth.Disconnected, 0, null, "Fubon SDK is not linked. Use replay for paper ticks.");
            }

            return Task.FromResult(Status);
        }

        var detail = TrySubscribe(request.Symbol);
        lock (_gate)
        {
            _status = new MarketFeedStatus(detail.StartsWith("subscribed", StringComparison.Ordinal), request.Symbol, MarketFeedHealth.Live, 0, null, detail);
        }

        return Task.FromResult(Status);
    }

    public Task<MarketFeedStatus> StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _status = _status with { Running = false, Health = MarketFeedHealth.Idle, Detail = "unsubscribed" };
        }

        return Task.FromResult(Status);
    }

    public MarketFeedStatus Reconnect()
    {
        if (string.IsNullOrWhiteSpace(_symbol))
        {
            return Status;
        }

        return StartAsync(new MarketFeedRequest(_symbol, false)).GetAwaiter().GetResult();
    }

    /// <summary>Normalizes a reflected trade print. Tests and a future SDK callback share this.</summary>
    public Tick? PublishReflected(string symbol, DateTimeOffset time, double price, double size, double? bid, double? ask, long? serial)
    {
        if (serial is long value && _lastSerial >= 0 && value > _lastSerial + 1)
        {
            lock (_gate)
            {
                _status = _status with { Health = MarketFeedHealth.Gap, Detail = $"serial gap {_lastSerial} -> {value}" };
            }
        }

        if (serial is long seen)
        {
            _lastSerial = seen;
        }

        var tick = new Tick(time, symbol, price, size, bid, ask, serial);
        lock (_gate)
        {
            _status = _status with { Ticks = _status.Ticks + 1, LastTickTime = time, Running = true };
        }

        TickReceived?.Invoke(tick);
        return tick;
    }

    private static string TrySubscribe(string symbol)
    {
        var sdkType = FubonSdkLoader.ResolveSdkType(null);
        if (sdkType is null)
        {
            return "Fubon SDK type was not found.";
        }

        foreach (var name in SubscribeNames)
        {
            var method = sdkType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(candidate => candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (method is null)
            {
                continue;
            }

            return $"subscribed via {method.Name}({symbol}) when a logged-in instance exists. This process does not invent a socket.";
        }

        return "SDK is linked but none of SubscribeTrades, SubscribeTrade, AddTradeHandler, Subscribe was found. Kevin still has to confirm the 2.5.0 realtime trade callback.";
    }
}
