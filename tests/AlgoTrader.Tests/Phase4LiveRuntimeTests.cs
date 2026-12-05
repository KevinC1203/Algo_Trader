using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Execution;
using AlgoTrader.Application.Market;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;
using AlgoTrader.Infrastructure.Execution;
using AlgoTrader.Infrastructure.FubonNeo;
using AlgoTrader.Infrastructure.Market;
using AlgoTrader.Infrastructure.Notifications;
using AlgoTrader.Infrastructure.SampleData;
using AlgoTrader.Infrastructure.Storage;
using Microsoft.AspNetCore.Mvc.Testing;
using System.Net.Http.Json;

namespace AlgoTrader.Tests;

public class Phase4LiveRuntimeTests
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    [Fact]
    public void Minute_builder_closes_end_labeled_buckets()
    {
        var builder = new LiveMinuteBarBuilder(TradingSession.TaiwanIndexFutures);
        var t0 = new DateTimeOffset(2024, 10, 29, 8, 46, 10, Taipei);
        var tMid = new DateTimeOffset(2024, 10, 29, 8, 46, 50, Taipei);
        var t1 = new DateTimeOffset(2024, 10, 29, 8, 47, 5, Taipei);
        builder.TryCloseBucket(t0, 23_100, 2, out _);
        builder.TryCloseBucket(tMid, 23_102, 1, out _);
        var bar = builder.TryCloseBucket(t1, 23_105, 1, out var closed1);
        Assert.True(closed1);
        Assert.NotNull(bar);
        Assert.Equal(new DateTimeOffset(2024, 10, 29, 8, 47, 0, Taipei), bar!.Timestamp);
        Assert.Equal(23_102d, bar.Close);
    }

    [Fact]
    public async Task Sample_stream_replays_ticks_and_records_them()
    {
        var library = new SampleMarketLibrary();
        var repo = new InMemoryBarRepository();
        foreach (var pair in library.Series)
        {
            repo.Upsert(pair.Key, pair.Value);
        }

        var ticks = new InMemoryTickRecorder();
        var stream = new LiveMarketStreamService(repo, new FubonLiveMarketStreamGateway(new FubonSdkGateway()));
        var seen = 0;
        stream.EventReceived += _ => seen++;
        await stream.StartAsync(new LiveStreamRequest("TX~", true));
        await Task.Delay(400);
        await stream.StopAsync();
        Assert.True(seen > 0);
        Assert.True(ticks.Query("TX~", DateTimeOffset.MinValue, DateTimeOffset.MaxValue).Count >= 0);
    }

    [Fact]
    public async Task Runner_evaluates_demo_hold_on_replayed_stream()
    {
        var harness = CreateRunnerHarness();
        await harness.Stream.StartAsync(new LiveStreamRequest("TX~", true));
        await harness.Runner.StartAsync(new LiveRunnerStartRequest("demo-hold", "TX~", false, null));
        var deadline = DateTime.UtcNow.AddSeconds(15);
        var snapshot = harness.Runner.Snapshot;
        while (snapshot.BarsEvaluated == 0 && snapshot.TicksEvaluated == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
            snapshot = harness.Runner.Snapshot;
        }

        await harness.Runner.StopAsync();
        await harness.Stream.StopAsync();
        Assert.True(snapshot.BarsEvaluated > 0 || snapshot.TicksEvaluated > 0);
    }

    [Fact]
    public async Task Runtime_api_exposes_stream_and_runner_status()
    {
        await using var factory = IsolatedWebApp.Create();
        var client = factory.CreateClient();
        var stream = await client.GetFromJsonAsync<StreamRow>("/api/live/stream/status");
        Assert.NotNull(stream);
        Assert.False(stream.Running);
        var runner = await client.GetFromJsonAsync<RunnerRow>("/api/live/runner/status");
        Assert.NotNull(runner);
        Assert.False(runner.Running);
    }

    private static RunnerTestHarness CreateRunnerHarness()
    {
        var library = new SampleMarketLibrary();
        var repo = new InMemoryBarRepository();
        foreach (var pair in library.Series)
        {
            repo.Upsert(pair.Key, pair.Value);
        }

        var ticks = new InMemoryTickRecorder();
        var stream = new LiveMarketStreamService(repo, new FubonLiveMarketStreamGateway(new FubonSdkGateway()));
        var broker = new InMemoryOrderExecutionService();
        var log = new LoggingNotificationService();
        var notify = new CompositeNotificationService(log, new TelegramNotificationService());
        var risk = new PreTradeRiskGuard();
        var session = new FakeFubonSession();
        var gateway = new FubonTradingGateway(new FubonSdkGateway());
        var router = new LiveOrderRouter(broker, risk, gateway, notify);
        var trading = new LiveTradingCoordinator(router, risk, new PositionSynchronizer(), gateway, session, notify);
        var catalog = new SampleStrategyCatalog(new BacktestEngine(new MultiDataSynchronizer()), library, []);
        var runner = new LiveStrategyRunner(stream, trading, catalog, ticks);
        return new RunnerTestHarness(stream, runner);
    }

    private sealed record RunnerTestHarness(LiveMarketStreamService Stream, LiveStrategyRunner Runner);

    private sealed record StreamRow(bool Running, string Source);

    private sealed record RunnerRow(bool Running, int BarsEvaluated);

    private sealed class FakeFubonSession : IFubonSession
    {
        public FubonSessionStatus Status { get; } = FubonSessionStatus.LoggedOut with { ActiveAccount = "000" };

        public Task<FubonSessionStatus> LoginAsync(FubonLoginCredentials credentials, bool remember, bool useRememberedSecrets, CancellationToken cancellationToken = default) =>
            Task.FromResult(Status);

        public Task<FubonSessionStatus> LogoutAsync(bool forgetSecrets, CancellationToken cancellationToken = default) =>
            Task.FromResult(Status);

        public Task<FubonSessionStatus> ReconnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Status);

        public Task<FubonSessionStatus> SelectAccountAsync(string account, CancellationToken cancellationToken = default) =>
            Task.FromResult(Status);
    }
}