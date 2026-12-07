using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.FubonNeo;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Tests;

public class FubonSdkGateTests
{
    private static readonly BrokerOrderRequest LimitBuy = new(
        "AT-1",
        "TXFA4",
        OrderAction.Buy,
        OrderType.Limit,
        1,
        17540,
        null,
        TimeInForce.Rod,
        BrokerSession.Day,
        "LE");

    [Fact]
    public void Switch_off_does_not_call_the_sdk()
    {
        var transport = new RecordingTransport();
        var gateway = Gateway(enabled: false, environment: "Test", url: FubonSdkCallGate.OfficialTestWebSocketUrl, transport);
        Assert.False(gateway.Login(TestLogin()).Success);
        gateway.PlaceFuturesOrder(LimitBuy, "1234567");
        gateway.CancelFuturesOrder("C0001", "1234567");
        gateway.SubscribeFutureTrades("TXFA4", false);
        gateway.Logout();
        Assert.Empty(transport.Operations);
    }

    [Fact]
    public void Invalid_test_url_and_unknown_environment_do_not_call_the_sdk()
    {
        var productionUrl = new RecordingTransport();
        Gateway(true, "Test", "wss://example.invalid/prod", productionUrl).PlaceFuturesOrder(LimitBuy, "1234567");
        Assert.Empty(productionUrl.Operations);

        var liveEnvironment = new RecordingTransport();
        Gateway(true, "Live", FubonSdkCallGate.OfficialTestWebSocketUrl, liveEnvironment).SubscribeFutureTrades("TXFA4", true);
        Assert.Empty(liveEnvironment.Operations);

        var mismatchedLogin = new RecordingTransport();
        var gateway = Gateway(true, "Test", FubonSdkCallGate.OfficialTestWebSocketUrl, mismatchedLogin);
        var outcome = gateway.Login(TestLogin() with { Environment = FubonEnvironment.Production });
        Assert.False(outcome.Success);
        Assert.Empty(mismatchedLogin.Operations);
    }

    [Fact]
    public void Production_environment_routes_without_test_socket()
    {
        var transport = new RecordingTransport();
        var gateway = Gateway(true, "Production", url: null, transport);
        var login = gateway.Login(TestLogin() with { Environment = FubonEnvironment.Production });
        Assert.True(login.Success);
        Assert.Single(transport.Operations);
        Assert.True(gateway.PlaceFuturesOrder(LimitBuy, "1234567").Success);
    }

    [Fact]
    public void Switch_on_routes_place_cancel_and_trades_subscribe()
    {
        var transport = new RecordingTransport();
        var gateway = Gateway(true, "Test", FubonSdkCallGate.OfficialTestWebSocketUrl, transport);
        var login = gateway.Login(TestLogin());
        Assert.True(login.Success);
        Assert.Contains("Login", transport.Operations);

        var placed = gateway.PlaceFuturesOrder(LimitBuy, "1234567");
        Assert.True(placed.Success);
        Assert.Equal("C0002", placed.BrokerOrderId);
        var spec = Assert.Single(transport.Orders);
        Assert.Equal("1234567", spec.Account);
        Assert.Equal("TXFA4", spec.Symbol);
        Assert.Equal("Buy", spec.BuySell);
        Assert.Equal("Limit", spec.PriceType);
        Assert.Equal("17540", spec.Price);
        Assert.Equal(1, spec.Lot);
        Assert.Equal("Rod", spec.TimeInForce);
        Assert.Equal("Future", spec.MarketType);
        Assert.Equal("Auto", spec.OrderType);
        Assert.Equal("AT1", spec.UserDef);

        var night = LimitBuy with { Action = OrderAction.SellShort, TimeInForce = TimeInForce.Ioc, Session = BrokerSession.Night, Type = OrderType.Market, LimitPrice = null };
        Assert.True(gateway.PlaceFuturesOrder(night, "1234567").Success);
        Assert.Equal("Sell", transport.Orders[1].BuySell);
        Assert.Equal("Ioc", transport.Orders[1].TimeInForce);
        Assert.Equal("FutureNight", transport.Orders[1].MarketType);
        Assert.Equal("Market", transport.Orders[1].PriceType);

        var cancelled = gateway.CancelFuturesOrder("C0002", "1234567");
        Assert.True(cancelled.Success);
        Assert.Equal(("1234567", "C0002"), transport.Cancels.Single());

        var subscribed = gateway.SubscribeFutureTrades("TXFA4", true);
        Assert.True(subscribed.Accepted);
        Assert.Equal(("TXFA4", true), transport.Subscriptions.Single());
    }

    [Fact]
    public void Stop_orders_are_rejected_without_an_sdk_call()
    {
        var transport = new RecordingTransport();
        var gateway = Gateway(true, "Test", FubonSdkCallGate.OfficialTestWebSocketUrl, transport);
        var outcome = gateway.PlaceFuturesOrder(LimitBuy with { Type = OrderType.Stop, LimitPrice = null, StopPrice = 17000 }, "1234567");
        Assert.False(outcome.Success);
        Assert.Contains("Stop", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(transport.Orders);
    }

    [Fact]
    public void Trade_print_parser_reads_the_documented_futures_payload_and_skips_trials()
    {
        const string payload = """
            {
              "event": "data",
              "data": {
                "symbol": "TXFA4",
                "trades": [{ "price": 17540, "size": 1, "bid": 17539, "ask": 17540 }],
                "time": 1702956487023000,
                "serial": 159250
              },
              "channel": "trades"
            }
            """;
        var tick = Assert.Single(FubonTradePrintParser.Parse(payload));
        Assert.Equal("TXFA4", tick.Symbol);
        Assert.Equal(17540, tick.Price);
        Assert.Equal(1, tick.Size);
        Assert.Equal(17539, tick.Bid);
        Assert.Equal(17540, tick.Ask);
        Assert.Equal(159250, tick.Serial);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1702956487023), tick.Timestamp);

        const string trial = """
            { "event": "data", "channel": "trades", "data": { "symbol": "TXFF6", "isTrial": true, "trades": [{ "price": 45380, "size": 1 }], "time": 1781506205000000, "serial": 3 } }
            """;
        Assert.Empty(FubonTradePrintParser.Parse(trial));
    }

    [Fact]
    public void Order_callback_reader_uses_futopt_order_result_fields()
    {
        var notice = FubonBrokerNoticeReader.Read("OnFutoptFilled", "200", new CallbackRow("C0002", "TXFA4", 50, 1));
        Assert.Equal("filled", notice.Kind);
        Assert.Equal("C0002", notice.OrderNo);
        Assert.Equal("TXFA4", notice.Symbol);
        Assert.Equal(50, notice.Status);
        Assert.Equal(1, notice.FilledLot);
    }

    private static FubonSdkGateway Gateway(bool enabled, string environment, string? url, RecordingTransport transport) =>
        new(
            Options.Create(new FubonNeoOptions { TestWebSocketUrl = url }),
            new LiveTradingOptions { Enabled = enabled, Environment = environment },
            transport);

    private static FubonLoginCredentials TestLogin() =>
        new(FubonLoginMethod.Password, FubonEnvironment.Test, "TEST-PERSONAL-ID", "/path/to/test-cert.pfx", "cert", "pw", null);

    private sealed class RecordingTransport : IFubonSdkTransport
    {
        public List<string> Operations { get; } = [];

        public List<FubonFuturesOrderSpec> Orders { get; } = [];

        public List<(string Account, string BrokerOrderId)> Cancels { get; } = [];

        public List<(string Symbol, bool AfterHours)> Subscriptions { get; } = [];

        public event Action<FubonBrokerNotice>? Notice;

        public event Action<Tick>? Trade;

        public FubonSdkLoginOutcome Login(FubonLoginCredentials credentials)
        {
            Operations.Add("Login");
            return new FubonSdkLoginOutcome(true, true, "ok", [new FubonTradingAccount("Tester", "1234567", "6460", "futopt")]);
        }

        public void Logout() => Operations.Add("Logout");

        public FubonTradeOutcome PlaceOrder(FubonFuturesOrderSpec spec)
        {
            Orders.Add(spec);
            Operations.Add("PlaceOrder");
            return new FubonTradeOutcome(true, true, "C0002", "ok");
        }

        public FubonTradeOutcome CancelOrder(string account, string brokerOrderId)
        {
            Cancels.Add((account, brokerOrderId));
            Operations.Add("CancelOrder");
            return new FubonTradeOutcome(true, true, brokerOrderId, "ok");
        }

        public FubonMarketSubscribeOutcome SubscribeTrades(string symbol, bool afterHours)
        {
            Subscriptions.Add((symbol, afterHours));
            Operations.Add("Subscribe");
            Notice?.Invoke(new FubonBrokerNotice("order", "200", "C0002", symbol, 10, 0, null));
            Trade?.Invoke(new Tick(DateTimeOffset.UnixEpoch, symbol, 1, 1));
            return new FubonMarketSubscribeOutcome(true, "subscribed");
        }
    }

    private sealed record CallbackRow(string OrderNo, string Symbol, int Status, int FilledLot);
}
