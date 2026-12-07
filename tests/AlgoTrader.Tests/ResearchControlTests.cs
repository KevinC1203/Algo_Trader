using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Application.Research;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Infrastructure.PowerLanguage;
using System.Net;
using System.Net.Http.Json;

namespace AlgoTrader.Tests;

public class ResearchControlTests
{
    [Fact]
    public void Input_grid_counts_ranges_and_rejects_a_bad_step()
    {
        var count = InputGrid.Count(
        [
            new InputSpec("exitBar", "range", null, 10, 12, 1),
            new InputSpec("contracts", "fixed", 1, null, null, null),
        ]);
        Assert.Equal(3, count);
        Assert.Equal(3, InputGrid.ToGrid(
        [
            new InputSpec("exitBar", "range", null, 10, 12, 1),
            new InputSpec("contracts", "fixed", 1, null, null, null),
        ])["exitBar"].Count);
        Assert.Throws<ArgumentException>(() => InputGrid.Count([new InputSpec("exitBar", "range", null, 10, 12, 0)]));
        Assert.Throws<ArgumentException>(() => StudySettings.ResolveSession("nope"));
    }

    [Fact]
    public async Task PowerLanguage_inputs_are_listed_and_can_be_overridden()
    {
        const string source = """
            input: length(10), factor(1.5);
            vars: x(0);
            x = length * factor;
            """;
        var compiled = await new PowerLanguageCompiler(new CustomFunctionRegistry()).CompileAsync(new PowerLanguageSource("Tiny", source));
        Assert.True(compiled.Success);
        Assert.Equal(["length", "factor"], compiled.Inputs!.Select(input => input.Name));
        var strategy = compiled.CreateWithInputs!(new Dictionary<string, double> { ["length"] = 4, ["factor"] = 2 });
        Assert.Equal(4d, strategy.Parameters.Single(input => input.Name == "length").Value);
    }

    [Fact]
    public void Zero_cost_keeps_the_demo_profit_and_a_commission_is_subtracted()
    {
        var bars = Enumerable.Range(0, 16)
            .Select(i =>
            {
                var price = 100d + i;
                var time = new DateTimeOffset(2024, 10, 29, 9, 0, 0, TimeSpan.FromHours(8)).AddMinutes(i * 5);
                return new AlgoTrader.Domain.Market.Bar(time, price, price, price, price, 1);
            })
            .ToArray();
        var data = TestSupport.Series(bars);
        var engine = TestSupport.Engine();
        var strategy = new ScriptStrategy(context =>
        {
            if (context.CurrentBar == 2)
            {
                context.Buy("LE", 1, OrderRequest.NextBarMarket());
            }

            if (context.MarketPosition == PositionSide.Long && context.CurrentBar == 12)
            {
                context.Sell("LX", 1, OrderRequest.NextBarMarket());
            }
        });
        var baseline = engine.Run(strategy, data, new BacktestConfig());
        var charged = engine.Run(strategy, data, new BacktestConfig { CommissionPerContractPerSide = 40, TransactionTaxRate = 2e-5 });
        var trade = Assert.Single(baseline.Trades);
        var taxed = Assert.Single(charged.Trades);
        Assert.Equal((trade.ExitPrice - trade.EntryPrice) * 200d, trade.Profit, 0);
        var tax = 2e-5 * 200d * (taxed.EntryPrice + taxed.ExitPrice);
        Assert.Equal(trade.Profit - 80d - tax, taxed.Profit, 6);
    }
}

public class ResearchApiTests : IClassFixture<Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>>
{
    private readonly Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> _factory;

    public ResearchApiTests(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Backtest_settings_change_profit_and_bad_input_is_rejected()
    {
        var client = _factory.CreateClient();
        var plain = await client.PostAsJsonAsync("/api/backtests", new { strategyId = "ema-trail-cross" });
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        var plainBody = await plain.Content.ReadFromJsonAsync<ProfitBody>();
        Assert.NotNull(plainBody);

        var charged = await client.PostAsJsonAsync("/api/backtests", new
        {
            strategyId = "ema-trail-cross",
            settings = new { commissionPerSide = 40, transactionTaxRate = 0, slippagePoints = 0, initialCapital = 100_000, maxEntriesPerDirection = 1, session = "taiwan-index" },
        });
        var chargedBody = await charged.Content.ReadFromJsonAsync<ProfitBody>();
        Assert.Equal(HttpStatusCode.OK, charged.StatusCode);
        Assert.NotNull(chargedBody);
        Assert.True(chargedBody!.NetProfit < plainBody!.NetProfit);

        var bad = await client.PostAsJsonAsync("/api/backtests", new
        {
            strategyId = "ema-trail-cross",
            settings = new { session = "nope" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var inputs = await client.GetFromJsonAsync<InputBody>("/api/strategies/ema-trail-cross/inputs");
        Assert.NotNull(inputs);
        Assert.True(inputs!.Runnable);
        Assert.Contains(inputs.Inputs, input => input.Name == "FastLen");

        var research = await client.PostAsJsonAsync("/api/research/run", new
        {
            strategyId = "ema-trail-cross",
            method = "grid",
            objective = "NetProfit",
            inputs = new object[]
            {
                new { name = "FastLen", mode = "range", start = 9, end = 10, step = 1 },
                new { name = "SlowLen", mode = "fixed", value = 21 },
            },
        });
        Assert.Equal(HttpStatusCode.OK, research.StatusCode);
        var body = await research.Content.ReadFromJsonAsync<ResearchBody>();
        Assert.Equal(2, body!.Combinations);
        Assert.Equal(2, body.Trials.Length);

        var step = await client.PostAsJsonAsync("/api/research/run", new
        {
            strategyId = "ema-trail-cross",
            inputs = new object[] { new { name = "FastLen", mode = "range", start = 1, end = 3, step = 0 } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, step.StatusCode);

        var readOnly = new HttpRequestMessage(HttpMethod.Post, "/api/research/run");
        readOnly.Headers.Add("X-AlgoTrader-Access", "read-only");
        readOnly.Content = JsonContent.Create(new { strategyId = "ema-trail-cross" });
        var blocked = await client.SendAsync(readOnly);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
    }

    private sealed record ProfitBody(double NetProfit);

    private sealed record InputBody(bool Runnable, NamedInput[] Inputs);

    private sealed record NamedInput(string Name);

    private sealed record ResearchBody(int Combinations, TrialBody[] Trials);

    private sealed record TrialBody(double NetProfit);
}
