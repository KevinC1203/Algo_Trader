using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// The only place that talks to the Fubon Neo SDK. Calls are refused unless
/// <see cref="FubonSdkCallGate"/> allows the configured Test or Production environment.
/// </summary>
public sealed class FubonSdkGateway : IFubonSdkClient
{
    public const string TestSocket = FubonSdkCallGate.OfficialTestWebSocketUrl;

    private readonly FubonSdkCallGate _gate;
    private readonly LiveTradingOptions _live;
    private readonly IFubonSdkTransport _transport;
    private readonly List<FubonBrokerNotice> _notices = [];

    public FubonSdkGateway(IOptions<FubonNeoOptions> options, LiveTradingOptions live)
        : this(options, live, null)
    {
    }

    public FubonSdkGateway(IOptions<FubonNeoOptions> options)
        : this(options, new LiveTradingOptions(), null)
    {
    }

    public FubonSdkGateway()
        : this(Options.Create(new FubonNeoOptions()), new LiveTradingOptions(), null)
    {
    }

    internal FubonSdkGateway(IOptions<FubonNeoOptions> options, LiveTradingOptions live, IFubonSdkTransport? transport)
    {
        _live = live;
        _gate = new FubonSdkCallGate(live, options.Value.TestWebSocketUrl);
        _transport = transport ?? new FubonSdkReflection(options.Value);
        _transport.Notice += notice =>
        {
            lock (_notices)
            {
                _notices.Add(notice);
            }

            BrokerNoticeReceived?.Invoke(notice);
        };
        _transport.Trade += tick => TradeReceived?.Invoke(tick);
        var sdkType = FubonSdkLoader.ResolveSdkType(options.Value.SdkAssemblyPath);
        IsLinked = sdkType is not null;
        LinkDetail = sdkType is null
            ? "Fubon SDK (FubonNeo) assembly not found. Install the 2.5.0 nupkg or set FubonNeo:SdkAssemblyPath."
            : $"Fubon SDK linked: {sdkType.Assembly.GetName().Name}.";
    }

    public bool IsLinked { get; }

    public string? LinkDetail { get; }

    public IReadOnlyList<FubonBrokerNotice> BrokerNotices
    {
        get
        {
            lock (_notices)
            {
                return _notices.ToArray();
            }
        }
    }

    public event Action<Tick>? TradeReceived;

    public event Action<FubonBrokerNotice>? BrokerNoticeReceived;

    public FubonSdkLoginOutcome Login(FubonLoginCredentials credentials)
    {
        if (!_gate.Allow(out var reason))
        {
            return new FubonSdkLoginOutcome(false, false, IsLinked ? reason : LinkDetail, []);
        }

        if (!LiveTradingEnvironments.TryParse(_live.Environment, out var configured))
        {
            return new FubonSdkLoginOutcome(false, false, $"LiveTrading:Environment '{_live.Environment}' is not valid.", []);
        }

        var expected = LiveTradingEnvironments.ToFubonEnvironment(configured);
        if (credentials.Environment != expected)
        {
            return new FubonSdkLoginOutcome(
                false,
                false,
                $"Login environment must be {configured} to match LiveTrading:Environment.",
                []);
        }

        return _transport.Login(credentials);
    }

    public void Logout()
    {
        if (!_gate.Allow(out _))
        {
            return;
        }

        _transport.Logout();
    }

    public FubonTradeOutcome PlaceFuturesOrder(BrokerOrderRequest request, string account)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_gate.Allow(out var reason))
        {
            return new FubonTradeOutcome(false, false, null, reason);
        }

        if (!FubonFuturesOrderMap.TryPlace(request, account, out var spec, out var error))
        {
            return new FubonTradeOutcome(IsLinked, false, null, error);
        }

        return _transport.PlaceOrder(spec);
    }

    public FubonTradeOutcome CancelFuturesOrder(string brokerOrderId, string account)
    {
        if (!_gate.Allow(out var reason))
        {
            return new FubonTradeOutcome(false, false, null, reason);
        }

        if (string.IsNullOrWhiteSpace(brokerOrderId))
        {
            return new FubonTradeOutcome(IsLinked, false, null, "A broker order id is required.");
        }

        return _transport.CancelOrder(account, brokerOrderId);
    }

    public FubonMarketSubscribeOutcome SubscribeFutureTrades(string symbol, bool afterHours)
    {
        if (!_gate.Allow(out var reason))
        {
            return new FubonMarketSubscribeOutcome(false, reason);
        }

        if (string.IsNullOrWhiteSpace(symbol))
        {
            return new FubonMarketSubscribeOutcome(false, "Symbol is required.");
        }

        return _transport.SubscribeTrades(symbol.Trim(), afterHours);
    }
}
