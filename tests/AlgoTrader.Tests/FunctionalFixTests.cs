using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Market;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.PowerLanguage;
using AlgoTrader.Infrastructure.SampleData;
using AlgoTrader.Infrastructure.Storage;
using AlgoTrader.Server;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AlgoTrader.Tests;

public class FunctionalFixTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public FunctionalFixTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Importing_ob_keeps_a_unique_id_and_lookup_stays_on_the_golden_profile()
    {
        var catalog = Catalog();
        var first = await catalog.ImportAsync(new StrategyImportRequest("OB.txt", "buy(\"LE\") next bar at market;"));
        var second = await catalog.ImportAsync(new StrategyImportRequest("OB.txt", "buy(\"LE\") next bar at market;"));

        Assert.True(first.Success);
        Assert.Equal("ob-import", first.StrategyId);
        Assert.Contains(first.Diagnostics, line => line.Contains("already in the catalog", StringComparison.Ordinal));
        Assert.Equal("ob-import-2", second.StrategyId);

        var ids = catalog.List().Select(chart => chart.Id).ToArray();
        Assert.Equal(1, ids.Count(id => id.Equals("ob", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("ob-import", ids);
        Assert.Contains("ob-import-2", ids);

        var golden = catalog.Get("ob");
        Assert.Equal("powerlanguage", golden.Engine);
        Assert.Equal(1_684_400d, golden.ReportedNetProfit);
        Assert.Equal("imported", catalog.Get("ob-import").Engine);
        Assert.Throws<InvalidOperationException>(() => catalog.CreateFactory("ob"));
        Assert.Throws<KeyNotFoundException>(() => catalog.Get("missing-strategy"));
        var missing = Assert.Throws<KeyNotFoundException>(() => catalog.Inputs("not-a-strategy"));
        Assert.Contains("Unknown strategy", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Selected_bar_file_is_what_the_imported_strategy_backtests()
    {
        var bars = new BacktestBarLibrary();
        var loader = new BarSourceLoader();
        var directory = Path.Combine(Path.GetTempPath(), "algotrader-bars-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var text = BarText(new DateTimeOffset(2020, 1, 6, 9, 0, 0, TimeSpan.FromHours(8)), 12, 20_000d);
            await File.WriteAllTextAsync(Path.Combine(directory, "TX~ 5 分鐘.txt"), text);
            await File.WriteAllTextAsync(Path.Combine(directory, "TX~ 14 分鐘.txt"), BarText(new DateTimeOffset(2020, 2, 3, 9, 0, 0, TimeSpan.FromHours(8)), 8, 21_000d));
            await File.WriteAllTextAsync(Path.Combine(directory, "TX~ 56 分鐘.txt"), BarText(new DateTimeOffset(2020, 2, 3, 9, 0, 0, TimeSpan.FromHours(8)), 4, 21_000d, 56));
            var registered = loader.RegisterSamples(bars, directory);
            Assert.Contains(registered, source => source.Id == "mc-tx-sx" && source.Streams == 1 && source.Bars == 12);
            var ekel = Assert.Single(registered, source => source.Id == "mc-tx-ekel14");
            Assert.Equal(2, ekel.Streams);

            var upload = loader.LoadText(bars, "custom.csv", text, 5, 1, null);
            Assert.StartsWith("upload-", upload.Id, StringComparison.Ordinal);

            var catalog = Catalog(bars);
            var imported = await catalog.ImportAsync(new StrategyImportRequest("OB.txt", "buy(\"LE\") next bar at market;"));
            Assert.Equal("ob-import", imported.StrategyId);
            bars.Select(imported.StrategyId!, upload.Id);
            var report = catalog.Run(imported.StrategyId!, new BacktestConfig());
            var chart = catalog.Get(imported.StrategyId!);
            Assert.Equal(new DateTimeOffset(2020, 1, 6, 9, 0, 0, TimeSpan.FromHours(8)), chart.Bars[0].Timestamp);
            Assert.Equal(upload.Bars, chart.Bars.Count);
            Assert.Equal(report.ClosedTradeNet, report.NetProfit);
            Assert.Equal(report.NetIncludingOpen, report.ClosedTradeNet + report.OpenPositionProfit);
            Assert.DoesNotContain(catalog.List(), item => item.Id.Equals("ob", StringComparison.OrdinalIgnoreCase) && item.Engine == "imported");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Open_position_profit_is_separate_from_closed_trade_net()
    {
        var start = new DateTimeOffset(2024, 1, 2, 9, 0, 0, TimeSpan.FromHours(8));
        var bars = Enumerable.Range(0, 6)
            .Select(i =>
            {
                var price = 100d + i;
                return new Bar(start.AddMinutes(i * 5), price, price, price, price, 1);
            })
            .ToArray();
        var strategy = new ScriptStrategy(context =>
        {
            if (context.MarketPosition == PositionSide.Flat)
            {
                context.Buy("LE", 1, OrderRequest.NextBarMarket());
            }
        });
        var report = TestSupport.Run(strategy, bars: bars);
        Assert.Empty(report.Trades);
        Assert.Equal(0d, report.NetProfit);
        Assert.Equal(0d, report.ClosedTradeNet);
        Assert.NotEqual(0d, report.OpenPositionProfit);
        Assert.Equal(report.OpenPositionProfit, report.NetIncludingOpen);
    }

    [Fact]
    public async Task Tx_ekel14_exposes_closed_trade_net_separately_from_the_open_position()
    {
        var profile = McGoldenStrategyCatalog.Require("tx-ekel14");
        Assert.Equal(-1_788_200d, profile.FullReportNetProfit);
        Assert.Equal(2_064_600d, profile.ClosedTradeNetProfit);
        Assert.Equal(-3_852_800d, profile.OpenPositionProfit);
        Assert.Equal(profile.FullReportNetProfit, profile.ClosedTradeNetProfit + profile.OpenPositionProfit);

        var client = _factory.CreateClient();
        var body = await client.GetFromJsonAsync<EkelBody>("/api/strategies/tx-ekel14");
        Assert.NotNull(body);
        Assert.Equal(-1_788_200d, body.NetProfit);
        Assert.Equal(2_064_600d, body.ClosedTradeNet);
        Assert.Equal(-3_852_800d, body.OpenPositionProfit);
        Assert.Equal(-1_788_200d, body.NetIncludingOpen);
        Assert.Contains("Closed-trade net", body.WindowNote, StringComparison.Ordinal);
        Assert.Contains("trade 61", body.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Unknown_strategy_backtest_is_a_404()
    {
        var client = _factory.CreateClient();
        var missing = await client.PostAsJsonAsync("/api/backtests", new { strategyId = "no-such-strategy" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var text = await missing.Content.ReadAsStringAsync();
        Assert.Contains("Unknown strategy 'no-such-strategy'", text, StringComparison.Ordinal);

        var inputs = await client.GetAsync("/api/strategies/no-such-strategy/inputs");
        Assert.Equal(HttpStatusCode.NotFound, inputs.StatusCode);

        var golden = await client.PostAsJsonAsync("/api/backtests", new { strategyId = "ob" });
        Assert.Equal(HttpStatusCode.Conflict, golden.StatusCode);
    }

    [Fact]
    public async Task Uploaded_bar_source_is_available_over_http_and_drives_the_backtest()
    {
        await using var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();
        using var import = new MultipartFormDataContent();
        var study = new ByteArrayContent("buy(\"LE\") next bar at market;"u8.ToArray());
        study.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        import.Add(study, "file", "OB.txt");
        var imported = await client.PostAsync("/api/strategies/import", import);
        var importedBody = await imported.Content.ReadFromJsonAsync<ImportBody>();
        Assert.Equal(HttpStatusCode.OK, imported.StatusCode);
        Assert.NotNull(importedBody);
        Assert.Equal("ob-import", importedBody.Id);

        using var bars = new MultipartFormDataContent();
        var csv = new ByteArrayContent(Encoding.UTF8.GetBytes(BarText(new DateTimeOffset(2019, 3, 4, 9, 0, 0, TimeSpan.FromHours(8)), 10, 19_000d)));
        csv.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        bars.Add(csv, "file", "custom.csv");
        bars.Add(new StringContent("5"), "interval");
        var uploaded = await client.PostAsync("/api/barsources", bars);
        var source = await uploaded.Content.ReadFromJsonAsync<SourceBody>();
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        Assert.NotNull(source);
        Assert.Equal(10, source.Bars);

        var ran = await client.PostAsJsonAsync("/api/backtests", new { strategyId = importedBody.Id, barSourceId = source.Id });
        Assert.Equal(HttpStatusCode.OK, ran.StatusCode);
        var chart = await client.GetFromJsonAsync<ChartBody>($"/api/strategies/{importedBody.Id}");
        Assert.NotNull(chart);
        Assert.Equal(10, chart.Bars.Length);
        Assert.Equal(new DateTimeOffset(2019, 3, 4, 9, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds(), chart.Bars[0].Time);

        var unknownSource = await client.PostAsJsonAsync("/api/backtests", new { strategyId = importedBody.Id, barSourceId = "missing-bars" });
        Assert.Equal(HttpStatusCode.NotFound, unknownSource.StatusCode);
        Assert.Contains("Unknown bar source", await unknownSource.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Health_reports_the_assembly_phase_and_api_misses_do_not_return_the_spa()
    {
        var client = _factory.CreateClient();
        var health = await client.GetFromJsonAsync<HealthBody>("/api/health");
        Assert.NotNull(health);
        Assert.Equal(ProductInfo.Phase, health.Phase);
        Assert.Equal(ProductInfo.Version, health.Version);
        Assert.True(health.Phase >= 5);
        Assert.StartsWith(health.Phase + ".", health.Version, StringComparison.Ordinal);

        var dist = Path.Combine(Path.GetTempPath(), "algotrader-dist-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dist);
        const string token = "spa-shell-token";
        await File.WriteAllTextAsync(Path.Combine(dist, "index.html"), $"<html><body>{token}</body></html>");
        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Frontend:DistPath"] = dist,
                    });
                });
            });
            var spa = factory.CreateClient();
            var missingApi = await spa.GetAsync("/api/nonexistent");
            Assert.Equal(HttpStatusCode.NotFound, missingApi.StatusCode);
            var apiBody = await missingApi.Content.ReadAsStringAsync();
            Assert.DoesNotContain(token, apiBody, StringComparison.Ordinal);
            Assert.DoesNotContain("<html", apiBody, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("No route matches", apiBody, StringComparison.Ordinal);

            var missingHub = await spa.GetAsync("/hubs/not-a-hub");
            Assert.Equal(HttpStatusCode.NotFound, missingHub.StatusCode);
            Assert.DoesNotContain(token, await missingHub.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var page = await spa.GetAsync("/strategies/demo-hold");
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Contains(token, await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            var stillHealthy = await spa.GetAsync("/api/health");
            Assert.Equal(HttpStatusCode.OK, stillHealthy.StatusCode);
        }
        finally
        {
            Directory.Delete(dist, recursive: true);
        }
    }

    [Fact]
    public void Parallel_hosts_do_not_share_a_duckdb_file()
    {
        Assert.True(StoragePaths.IsAutomatedTestHost());
        var config = new ConfigurationBuilder().Build();
        Assert.NotEqual(StoragePaths.ResearchRoot(config), StoragePaths.ResearchRoot(config));
        Assert.NotEqual(StoragePaths.SqliteDatabase(config), StoragePaths.SqliteDatabase(config));

        using var first = new WebApplicationFactory<Program>();
        using var second = new WebApplicationFactory<Program>();
        var storeA = first.Services.GetRequiredService<DuckDbResearchStore>();
        var storeB = second.Services.GetRequiredService<DuckDbResearchStore>();
        Assert.NotEqual(storeA.Root, storeB.Root);
        Assert.True(File.Exists(Path.Combine(storeA.Root, "research.duckdb")));
        Assert.True(File.Exists(Path.Combine(storeB.Root, "research.duckdb")));

        var trial = new ResearchTrial(new Dictionary<string, double> { ["x"] = 1 }, 5, 1, 5, 1);
        Parallel.Invoke(() => storeA.Append(trial), () => storeB.Append(trial));
        Assert.Equal(5d, Assert.Single(storeA.ReadAll()).NetProfit);
        Assert.Equal(5d, Assert.Single(storeB.ReadAll()).NetProfit);
    }

    private static SampleStrategyCatalog Catalog(IBacktestBarLibrary? bars = null) =>
        new(
            TestSupport.Engine(),
            new SampleMarketLibrary(),
            [new PowerLanguageStrategyImporter(new PowerLanguageCompiler(new CustomFunctionRegistry()))],
            bars);

    private static string BarText(DateTimeOffset start, int count, double price, int minutes = 5)
    {
        var lines = new string[count];
        for (var i = 0; i < count; i++)
        {
            var time = start.AddMinutes(i * minutes);
            var value = price + i;
            lines[i] = $"{time:yyyy-MM-dd}, {time:HH:mm:ss}, {value}, {value}, {value}, {value}, 1";
        }

        return string.Join('\n', lines);
    }

    private sealed record EkelBody(double NetProfit, double ClosedTradeNet, double OpenPositionProfit, double NetIncludingOpen, string WindowNote, string Description);

    private sealed record ImportBody(string Id);

    private sealed record SourceBody(string Id, int Bars);

    private sealed record ChartBody(BarPoint[] Bars);

    private sealed record BarPoint(long Time);

    private sealed record HealthBody(int Phase, string Version);
}
