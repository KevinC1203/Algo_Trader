using System.Net;
using System.Net.Http.Json;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Market;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.Execution;
using AlgoTrader.Infrastructure.Monitoring;
using AlgoTrader.Infrastructure.SampleData;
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
    public void Catalog_exposes_the_powerlanguage_built_in()
    {
        var catalog = TestSupport.SampleCatalog();
        var charts = catalog.List();
        Assert.Single(charts);
        var builtIn = Assert.Single(charts, chart => chart.Id == BuiltInStrategies.DefaultId);
        Assert.Equal("powerlanguage", builtIn.Engine);
        Assert.Equal("Built-in", builtIn.Status);
        Assert.True(catalog.CanRun(builtIn.Id));
        Assert.NotEmpty(builtIn.Bars);
    }

    [Fact]
    public async Task Http_api_serves_the_built_in_and_blocks_read_only_posts()
    {
        var client = _factory.CreateClient();
        var list = await client.GetFromJsonAsync<StrategyRow[]>("/api/strategies");
        Assert.NotNull(list);
        Assert.Contains(list, row => row.Id == BuiltInStrategies.DefaultId && row.Engine == "powerlanguage");

        var chart = await client.GetFromJsonAsync<StrategyBody>($"/api/strategies/{BuiltInStrategies.DefaultId}");
        Assert.NotNull(chart);
        Assert.NotEmpty(chart.Bars);
        Assert.NotEmpty(chart.Markers);

        var rerun = await client.PostAsJsonAsync("/api/backtests", new { strategyId = BuiltInStrategies.DefaultId });
        Assert.Equal(HttpStatusCode.OK, rerun.StatusCode);

        var readOnly = new HttpRequestMessage(HttpMethod.Post, "/api/backtests");
        readOnly.Headers.Add(HeaderMonitorAccessPolicy.HeaderName, HeaderMonitorAccessPolicy.ReadOnlyValue);
        readOnly.Content = JsonContent.Create(new { strategyId = BuiltInStrategies.DefaultId });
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

    private sealed record StrategyRow(string Id, string Engine);

    private sealed record StrategyBody(MarkerRow[] Bars, MarkerRow[] Markers);

    private sealed record MarkerRow(string Name, string Kind);

    private sealed record SessionRow(bool ReadOnly);
}