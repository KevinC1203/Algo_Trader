using System.Net;
using System.Net.Http.Json;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.Market;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Sessions;
using AlgoTrader.Infrastructure.FubonNeo;
using AlgoTrader.Infrastructure.SampleData;
using AlgoTrader.Infrastructure.Storage;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Tests;

public class Phase1DataTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);
    private readonly WebApplicationFactory<Program> _factory;

    public Phase1DataTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    public void Session_minutes_match_a_known_one_minute_input_and_native_periods()
    {
        var bars = SampleMarketLibrary.BuildTaiwanIndexOneMinute(new DateOnly(2024, 10, 29));
        var aggregator = new BarAggregator();
        var session = TradingSession.TaiwanIndexFutures;

        Assert.Equal(300, aggregator.AggregateSessionMinutes(bars, 1, session).Count);
        var five = aggregator.AggregateSessionMinutes(bars, 5, session);
        var ten = aggregator.AggregateSessionMinutes(bars, 10, session);
        var fifteen = aggregator.AggregateSessionMinutes(bars, 15, session);
        var thirty = aggregator.AggregateSessionMinutes(bars, 30, session);
        var sixty = aggregator.AggregateSessionMinutes(bars, 60, session);

        Assert.Equal(60, five.Count);
        Assert.Equal(30, ten.Count);
        Assert.Equal(20, fifteen.Count);
        Assert.Equal(10, thirty.Count);
        Assert.Equal(5, sixty.Count);

        Assert.Equal(At(8, 50), five[0].Timestamp);
        Assert.Equal(bars[0].Open, five[0].Open);
        Assert.Equal(bars[4].Close, five[0].Close);
        Assert.Equal(bars.Take(5).Max(bar => bar.High), five[0].High);
        Assert.Equal(bars.Take(5).Min(bar => bar.Low), five[0].Low);
        Assert.Equal(bars.Take(5).Sum(bar => bar.Volume), five[0].Volume);
        Assert.Equal(At(13, 45), five[^1].Timestamp);
        Assert.Equal(bars[^1].Close, five[^1].Close);

        Assert.Equal(At(9, 45), sixty[0].Timestamp);
        Assert.Equal(bars[0].Open, sixty[0].Open);
        Assert.Equal(bars[59].Close, sixty[0].Close);
        Assert.Equal(bars.Take(60).Sum(bar => bar.Volume), sixty[0].Volume);
        Assert.Equal(At(13, 45), sixty[^1].Timestamp);
        Assert.Equal(bars[^1].Close, sixty[^1].Close);
        Assert.Equal(bars.Skip(240).Sum(bar => bar.Volume), sixty[^1].Volume);

        var fourteen = aggregator.AggregateSessionMinutes(bars, 14, session);
        Assert.Equal(At(8, 59), fourteen[0].Timestamp);
        Assert.Equal(At(13, 45), fourteen[^1].Timestamp);
        Assert.Equal(22, fourteen.Count);
    }

    [Fact]
    public void Night_session_grid_does_not_restart_at_midnight()
    {
        var bars = new[]
        {
            BarAt(new DateOnly(2024, 10, 29), 23, 58, 10),
            BarAt(new DateOnly(2024, 10, 29), 23, 59, 11),
            BarAt(new DateOnly(2024, 10, 30), 0, 0, 12),
            BarAt(new DateOnly(2024, 10, 30), 0, 1, 13),
            BarAt(new DateOnly(2024, 10, 30), 0, 2, 14),
            BarAt(new DateOnly(2024, 10, 30), 8, 45, 99),
            BarAt(new DateOnly(2024, 10, 30), 13, 50, 98),
        };
        var aggregated = new BarAggregator().AggregateSessionMinutes(bars, 5, TradingSession.TaiwanIndexFutures);

        Assert.Equal(2, aggregated.Count);
        Assert.Equal(new DateTimeOffset(2024, 10, 30, 0, 0, 0, Taipei), aggregated[0].Timestamp);
        Assert.Equal(10d, aggregated[0].Open);
        Assert.Equal(12d, aggregated[0].Close);
        Assert.Equal(3d, aggregated[0].Volume);
        Assert.Equal(new DateTimeOffset(2024, 10, 30, 0, 5, 0, Taipei), aggregated[1].Timestamp);
        Assert.Equal(13d, aggregated[1].Open);
        Assert.Equal(14d, aggregated[1].Close);
        Assert.Equal(2d, aggregated[1].Volume);
    }

    [Fact]
    public void DataN_does_not_reveal_a_bar_that_closes_after_data1()
    {
        var primary = new[]
        {
            Flat("2024-10-29T10:14:00+08:00", 1),
            Flat("2024-10-29T10:15:00+08:00", 2),
        };
        var secondary = new[]
        {
            Flat("2024-10-29T10:10:00+08:00", 10),
            Flat("2024-10-29T10:15:00+08:00", 20),
            Flat("2024-10-29T10:20:00+08:00", 30),
        };
        var tertiary = new[]
        {
            Flat("2024-10-29T10:15:00+08:00", 40),
        };
        var aligned = new MultiDataSynchronizer().Align(new MultiDataSeries(
        [
            new DataStream(1, Instrument.TaiwanIndexFutures, Timeframe.Minutes(1), primary),
            new DataStream(2, Instrument.TaiwanIndexFutures, Timeframe.Minutes(5), secondary),
            new DataStream(3, Instrument.TaiwanIndexFutures, Timeframe.Minutes(15), tertiary),
        ]));

        Assert.Equal(10d, aligned[0].Streams[2].Latest!.Close);
        Assert.Equal(1, aligned[0].Streams[2].ClosedCount);
        Assert.Null(aligned[0].Streams[3].Latest);
        Assert.Equal(20d, aligned[1].Streams[2].Latest!.Close);
        Assert.Equal(2, aligned[1].Streams[2].ClosedCount);
        Assert.Equal(40d, aligned[1].Streams[3].Latest!.Close);
        Assert.DoesNotContain(aligned, row => row.Streams[2].Latest?.Close == 30d);
    }

    [Fact]
    public void Download_plan_splits_day_and_night_and_stays_under_one_year()
    {
        var session = TradingSession.TaiwanIndexFutures;
        var day = HistoryDownloadPlanner.Plan(At(8, 45), At(13, 45), session);
        var onlyDay = Assert.Single(day);
        Assert.Equal(SessionPhase.Day, onlyDay.Phase);

        var from = new DateTimeOffset(2024, 1, 1, 8, 45, 0, Taipei);
        var to = from.AddDays(400);
        var planned = HistoryDownloadPlanner.Plan(from, to, session);
        Assert.All(planned, segment => Assert.True(segment.To - segment.From < TimeSpan.FromDays(364)));
        Assert.Equal(2, planned.Count(segment => segment.Phase == SessionPhase.Day));
        Assert.Equal(2, planned.Count(segment => segment.Phase == SessionPhase.Night));
        Assert.Contains(planned, segment => segment.Phase == SessionPhase.Day);
        Assert.Contains(planned, segment => segment.Phase == SessionPhase.Night);
    }

    [Fact]
    public async Task Downloader_throttles_each_segment_and_drops_bars_outside_it()
    {
        var repository = new InMemoryBarRepository();
        var source = new RecordingCandles();
        var pacer = new CountingPacer();
        var downloader = new HistoricalBarDownloader(source, repository, pacer);
        var from = At(8, 45);
        var to = At(13, 45);
        source.Bars =
        [
            Flat("2024-10-29T08:44:00+08:00", 1),
            Flat("2024-10-29T08:46:00+08:00", 2),
            Flat("2024-10-29T15:01:00+08:00", 3),
        ];

        var result = await downloader.DownloadAsync(new HistoricalDownloadRequest("TX~", from, to, TradingSession.TaiwanIndexFutures));

        Assert.Equal(1, result.Requests);
        Assert.Equal(1, pacer.Calls);
        Assert.Equal(SessionPhase.Day, Assert.Single(source.Phases));
        var stored = repository.Get(new BarSeriesKey("TX~", "1 min"));
        Assert.Equal(2d, Assert.Single(stored).Close);
    }

    [Fact]
    public async Task Pacer_waits_once_the_minute_budget_is_spent()
    {
        var now = DateTimeOffset.UnixEpoch;
        var waits = 0;
        var pacer = new MinuteRequestPacer(2, () => now, (span, _) =>
        {
            waits++;
            now += span;
            return Task.CompletedTask;
        });

        await pacer.PaceAsync();
        await pacer.PaceAsync();
        await pacer.PaceAsync();

        Assert.Equal(1, waits);
    }

    [Fact]
    public async Task Gap_fill_pages_trades_dedupes_serials_and_reconciles_after_1730()
    {
        var repository = new InMemoryBarRepository();
        var ticks = new InMemoryTickRecorder();
        var source = new FakeIntraday();
        var date = new DateOnly(2024, 10, 29);
        repository.Upsert(new BarSeriesKey("TX~", "1 min"), [BarAt(date, 20, 0, 50)]);
        var filler = new ReconnectGapFiller(repository, ticks, source);

        var before = await filler.FillAsync(new GapFillRequest("TX~", date, At(17, 29)));

        Assert.False(before.HistoricalReconcile);
        Assert.False(source.HistoricalCalled);
        Assert.Equal(3, before.NewPrints);
        Assert.Equal(2, before.TailBars);
        var key = new BarSeriesKey("TX~", "1 min");
        var bars = repository.Get(key);
        Assert.Equal(11d, bars.Single(bar => bar.Timestamp == At(9, 1)).Close);
        Assert.Equal(13d, bars.Single(bar => bar.Timestamp == At(9, 2)).Close);
        Assert.Equal(3d, bars.Single(bar => bar.Timestamp == At(9, 2)).Volume);
        Assert.Equal(3, ticks.Query("TX~", At(9, 0), At(9, 2)).Count);

        var again = await filler.FillAsync(new GapFillRequest("TX~", date, At(17, 30)));

        Assert.True(again.HistoricalReconcile);
        Assert.True(source.HistoricalCalled);
        Assert.Equal(0, again.NewPrints);
        var reconciled = repository.Get(key);
        Assert.Equal(99d, reconciled.Single(bar => bar.Timestamp == At(9, 0)).Close);
        Assert.DoesNotContain(reconciled, bar => bar.Timestamp == At(9, 1));
        Assert.Equal(50d, reconciled.Single(bar => bar.Timestamp == At(20, 0)).Close);
    }

    [Fact]
    public void Roll_table_can_leave_or_remove_the_contract_gap()
    {
        var bars = new[]
        {
            BarAt(new DateOnly(2024, 10, 1), 13, 45, 100),
            BarAt(new DateOnly(2024, 10, 2), 8, 46, 111),
        };
        var rolls = new[] { new ContractRoll(new DateOnly(2024, 10, 2), 11) };

        var unchanged = ContinuousContractAdjuster.Adjust(bars, rolls, PriceAdjustment.None);
        Assert.Equal(100d, unchanged[0].Close);
        Assert.Equal(111d, unchanged[1].Close);

        var back = ContinuousContractAdjuster.Adjust(bars, rolls, PriceAdjustment.BackAdjust);
        Assert.Equal(111d, back[0].Close);
        Assert.Equal(111d, back[1].Close);

        var forward = ContinuousContractAdjuster.Adjust(bars, rolls, PriceAdjustment.ForwardAdjust);
        Assert.Equal(100d, forward[0].Close);
        Assert.Equal(100d, forward[1].Close);
    }

    [Fact]
    public void DuckDb_parquet_store_is_partitioned_by_symbol_and_date()
    {
        var root = Path.Combine(Path.GetTempPath(), "algotrader-parquet-" + Guid.NewGuid().ToString("N"));
        var store = new DuckDbParquetBarStore(root);
        var key = new BarSeriesKey("TX/F", "1 min");
        store.Upsert(key,
        [
            BarAt(new DateOnly(2024, 10, 29), 9, 0, 10),
            BarAt(new DateOnly(2024, 10, 30), 9, 0, 12),
        ]);
        store.Upsert(key, [BarAt(new DateOnly(2024, 10, 29), 9, 0, 11)]);

        var symbolDir = Uri.EscapeDataString("TX/F");
        Assert.True(File.Exists(Path.Combine(root, symbolDir, Uri.EscapeDataString("1 min"), "2024-10-29.parquet")));
        Assert.True(File.Exists(Path.Combine(root, symbolDir, Uri.EscapeDataString("1 min"), "2024-10-30.parquet")));
        Assert.Equal(11d, store.Get(key)[0].Close);
        Assert.Equal(12d, store.Get(key)[1].Close);
        Assert.Equal(key, Assert.Single(store.List()));

        store.Replace(key, [BarAt(new DateOnly(2024, 10, 30), 9, 1, 13)]);
        var replaced = Assert.Single(store.Get(key));
        Assert.Equal(13d, replaced.Close);
        Assert.Equal(At(9, 1, new DateOnly(2024, 10, 30)), replaced.Timestamp);
    }

    [Fact]
    public void Tick_recorder_ignores_a_repeated_serial()
    {
        var root = Path.Combine(Path.GetTempPath(), "algotrader-serial-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var ticks = new SqliteTickRecorder(Path.Combine(root, "ticks.db"));
        var stamp = At(9, 0);
        ticks.Record(new Tick(stamp, "TX~", 10, 1, serial: 7));
        ticks.Record(new Tick(stamp.AddSeconds(1), "TX~", 99, 1, serial: 7));
        ticks.Record(new Tick(stamp.AddSeconds(2), "TX~", 11, 1));

        Assert.True(ticks.HasSerial("TX~", 7));
        var stored = ticks.Query("TX~", stamp.AddMinutes(-1), stamp.AddMinutes(1));
        Assert.Equal(2, stored.Count);
        Assert.Equal(10d, stored[0].Price);
        Assert.Equal(7, stored[0].Serial);
    }

    [Fact]
    public async Task Fubon_smoke_reports_sample_one_minute_bars_without_a_live_login()
    {
        var session = new FubonNeoSession(new InMemorySecretStore(), new FubonSdkGateway());
        Assert.Equal(FubonLinkState.LoggedOut, session.Status.State);
        await Assert.ThrowsAsync<ArgumentException>(() => session.LoginAsync(
            new FubonLoginCredentials(FubonLoginMethod.Password, FubonEnvironment.Test, "TEST-PERSONAL-ID", "cert.p12", "cert-pass", "", null),
            remember: false,
            useRememberedSecrets: false));

        var unlinked = await session.LoginAsync(
            new FubonLoginCredentials(FubonLoginMethod.Password, FubonEnvironment.Test, "TEST-PERSONAL-ID", "cert.p12", "cert-pass", "secret", null),
            remember: false,
            useRememberedSecrets: false);
        Assert.Equal(FubonLinkState.Error, unlinked.State);
        Assert.Contains("SDK", unlinked.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", unlinked.Message, StringComparison.Ordinal);

        await Assert.ThrowsAsync<FubonAdapterUnavailableException>(() =>
            new FubonSdkCandleSource().GetIntradayCandlesAsync("TX~", new DateOnly(2024, 10, 29)));
    }

    [Fact]
    public async Task Market_api_shows_session_aligned_bars_from_the_one_minute_sample()
    {
        var client = _factory.CreateClient();
        var smoke = await client.GetFromJsonAsync<SmokeBody>("/api/market/smoke");
        Assert.NotNull(smoke);
        Assert.False(smoke.Authenticated);
        Assert.Equal(300, smoke.OneMinuteBars);

        var one = await client.GetFromJsonAsync<MarketBody>("/api/market/bars?symbol=TX~&transform=Time&interval=1");
        Assert.NotNull(one);
        Assert.False(one.ApproximatedFromMinuteBars);
        Assert.Equal(300, one.Bars.Length);
        Assert.Equal(At(8, 46).ToUnixTimeSeconds(), one.Bars[0].Time);
        Assert.Equal(At(13, 45).ToUnixTimeSeconds(), one.Bars[^1].Time);

        var five = await client.GetFromJsonAsync<MarketBody>("/api/market/bars?symbol=TX~&transform=Time&interval=5");
        Assert.NotNull(five);
        Assert.Equal(60, five.Bars.Length);
        var sample = SampleMarketLibrary.BuildTaiwanIndexOneMinute(new DateOnly(2024, 10, 29));
        Assert.Equal(sample[0].Open, five.Bars[0].Open);
        Assert.Equal(sample[4].Close, five.Bars[0].Close);
        Assert.Equal(At(13, 45).ToUnixTimeSeconds(), five.Bars[^1].Time);

        var renko = await client.GetFromJsonAsync<MarketBody>("/api/market/bars?symbol=TX~&transform=Renko&interval=8");
        Assert.NotNull(renko);
        Assert.NotEmpty(renko.Bars);

        var bad = await client.GetAsync("/api/market/bars?symbol=TX~&transform=Nope&interval=1");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    private static DateTimeOffset At(int hour, int minute, DateOnly? date = null) =>
        new(date ?? new DateOnly(2024, 10, 29), new TimeOnly(hour, minute), Taipei);

    private static Bar BarAt(DateOnly date, int hour, int minute, double price) =>
        new(At(hour, minute, date), price, price, price, price, 1);

    private static Bar Flat(string iso, double price)
    {
        var time = DateTimeOffset.Parse(iso);
        return new Bar(time, price, price, price, price, 1);
    }

    private sealed class CountingPacer : IRequestPacer
    {
        public int Calls { get; private set; }

        public Task PaceAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingCandles : IFubonHistoricalCandles
    {
        public List<Bar> Bars { get; set; } = [];

        public List<SessionPhase> Phases { get; } = [];

        public Task<IReadOnlyList<Bar>> GetHistoricalCandlesAsync(
            string symbol,
            DateTimeOffset from,
            DateTimeOffset to,
            SessionPhase phase,
            CancellationToken cancellationToken = default)
        {
            Phases.Add(phase);
            return Task.FromResult<IReadOnlyList<Bar>>(Bars);
        }
    }

    private sealed class FakeIntraday : IFubonIntradaySource
    {
        public bool HistoricalCalled { get; private set; }

        public Task<IReadOnlyList<Bar>> GetIntradayCandlesAsync(string symbol, DateOnly tradingDate, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<Bar> bars = [new Bar(At(9, 0), 10, 10, 10, 10, 4)];
            return Task.FromResult(bars);
        }

        public Task<IntradayTradePage> GetIntradayTradesAsync(
            string symbol,
            DateOnly tradingDate,
            string? cursor,
            CancellationToken cancellationToken = default)
        {
            if (cursor is null)
            {
                return Task.FromResult(new IntradayTradePage(
                [
                    new IntradayTrade(1, At(9, 0).AddSeconds(30), 11, 1),
                    new IntradayTrade(2, At(9, 1).AddSeconds(10), 12, 1),
                ], "next"));
            }

            return Task.FromResult(new IntradayTradePage(
            [
                new IntradayTrade(2, At(9, 1).AddSeconds(10), 12, 1),
                new IntradayTrade(3, At(9, 1).AddSeconds(20), 13, 2),
            ], null));
        }

        public Task<IReadOnlyList<Bar>> GetHistoricalCandlesAsync(string symbol, DateOnly tradingDate, CancellationToken cancellationToken = default)
        {
            HistoricalCalled = true;
            IReadOnlyList<Bar> bars = [new Bar(At(9, 0), 99, 99, 99, 99, 8)];
            return Task.FromResult(bars);
        }
    }

    private sealed record SmokeBody(bool Authenticated, int OneMinuteBars, string Detail);

    private sealed record MarketBody(bool ApproximatedFromMinuteBars, MarketBar[] Bars);

    private sealed record MarketBar(long Time, double Open, double High, double Low, double Close, double Volume);
}
