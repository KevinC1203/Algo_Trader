using System.Net;
using System.Net.Http.Json;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Market;
using AlgoTrader.Application.Strategies;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.Execution;
using AlgoTrader.Infrastructure.Monitoring;
using AlgoTrader.Infrastructure.SampleData;
using AlgoTrader.Infrastructure.Storage;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AlgoTrader.Tests;

public class SampleAndApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public SampleAndApiTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    public void Demo_hold_on_the_tx_session_produces_one_trade_and_chart_markers()
    {
        var text = File.ReadAllText(Path.Combine(FindSampleDirectory(), "tx-5min-20241029.csv"));
        var bars = MultiChartsBarParser.Parse(text);
        var data = new MultiDataSeries(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(5), bars, MaxBarsBack: 1),
        ]);
        var report = new BacktestEngine(new MultiDataSynchronizer()).Run(new DemoHoldStrategy(), data, new BacktestConfig());

        var trade = Assert.Single(report.Trades);
        Assert.Equal(bars[2].Open, trade.EntryPrice);
        Assert.Equal(bars[12].Close, trade.ExitPrice);
        Assert.Equal((bars[12].Close - bars[2].Open) * 200d, trade.Profit);
        Assert.Equal(2, report.Signals.Count);
        Assert.Contains(report.Signals, signal => signal.Kind == SignalMarkerKind.Entry && signal.Name == "LE");
        Assert.Contains(report.Signals, signal => signal.Kind == SignalMarkerKind.Exit && signal.Name == "LX");
        Assert.All(report.Signals, signal => Assert.Contains(bars, bar => bar.Timestamp == signal.Time));
    }

    [Fact]
    public void Catalog_exposes_native_and_multicharts_profiles()
    {
        var catalog = new SampleStrategyCatalog(new BacktestEngine(new MultiDataSynchronizer()), new SampleMarketLibrary(), []);
        var charts = catalog.List();
        Assert.Equal(["demo-hold", "ob", "tx-sx", "tx-ekel14"], charts.Select(c => c.Id).ToArray());

        var ob = catalog.Get("ob");
        Assert.Equal("powerlanguage", ob.Engine);
        Assert.Equal(1_684_400d, ob.ReportedNetProfit);
        Assert.Contains(ob.Markers, marker => marker.Name == "Lin1" && marker.Kind == SignalMarkerKind.Entry);
        Assert.Contains(ob.Markers, marker => marker.Name == "Stop Loss");
        Assert.Contains(ob.Bars, bar => bar.Timestamp == ob.Markers[0].Time);

        var sx = catalog.Get("tx-sx");
        Assert.Contains(sx.Markers, marker => marker.Name == "S2" && marker.Side == PositionSide.Short);
        Assert.Contains(sx.Bars, bar => bar.Timestamp == sx.Markers[0].Time);

        var ekel = catalog.Get("tx-ekel14");
        Assert.Contains(ekel.Markers, marker => marker.Name == "206");
        Assert.Contains(ekel.Bars, bar => bar.Timestamp == ekel.Markers[0].Time);

        Assert.Throws<InvalidOperationException>(() => catalog.RerunNative("ob"));
    }

    [Fact]
    public async Task Http_api_serves_charts_and_blocks_read_only_posts()
    {
        var client = _factory.CreateClient();
        var list = await client.GetFromJsonAsync<StrategyRow[]>("/api/strategies");
        Assert.NotNull(list);
        Assert.Contains(list, row => row.Id == "demo-hold" && row.Engine == "native");
        Assert.Contains(list, row => row.Id == "tx-ekel14" && row.Engine == "powerlanguage");

        var ob = await client.GetFromJsonAsync<StrategyBody>("/api/strategies/ob");
        Assert.NotNull(ob);
        Assert.NotEmpty(ob.Bars);
        Assert.Contains(ob.Markers, marker => marker.Name == "Lin1" && marker.Kind == "entry");

        var rerun = await client.PostAsJsonAsync("/api/backtests", new { strategyId = "demo-hold" });
        Assert.Equal(HttpStatusCode.OK, rerun.StatusCode);

        var pending = await client.PostAsJsonAsync("/api/backtests", new { strategyId = "ob" });
        Assert.Equal(HttpStatusCode.Conflict, pending.StatusCode);

        var readOnly = new HttpRequestMessage(HttpMethod.Post, "/api/backtests");
        readOnly.Headers.Add(HeaderMonitorAccessPolicy.HeaderName, HeaderMonitorAccessPolicy.ReadOnlyValue);
        readOnly.Content = JsonContent.Create(new { strategyId = "demo-hold" });
        var blocked = await client.SendAsync(readOnly);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);

        var session = await client.GetFromJsonAsync<SessionRow>("/api/session");
        Assert.NotNull(session);
        Assert.False(session.ReadOnly);
    }

    [Fact]
    public async Task Paper_broker_accepts_and_cancels_an_order()
    {
        var broker = new InMemoryOrderExecutionService();
        var order = new Order("1", "LE", OrderAction.Buy, OrderType.Market, OrderTiming.NextBar, 1, null, 0, DateTimeOffset.UnixEpoch);
        var ticket = await broker.SubmitAsync(order);
        Assert.Equal("1", Assert.Single(broker.OpenOrders).OrderId);
        await broker.CancelAsync(ticket.OrderId);
        Assert.Empty(broker.OpenOrders);
    }

    private static string FindSampleDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "AlgoTrader.Infrastructure", "SampleData");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("SampleData directory was not found.");
    }

    private sealed record StrategyRow(string Id, string Engine);

    private sealed record StrategyBody(MarkerRow[] Bars, MarkerRow[] Markers);

    private sealed record MarkerRow(string Name, string Kind);

    private sealed record SessionRow(bool ReadOnly);
}
