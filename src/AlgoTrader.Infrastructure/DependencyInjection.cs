using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.Execution;
using AlgoTrader.Application.Market;
using AlgoTrader.Application.Optimization;
using AlgoTrader.Application.Portfolio;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Application.Research;
using AlgoTrader.Infrastructure.Execution;
using AlgoTrader.Infrastructure.Market;
using AlgoTrader.Infrastructure.FubonNeo;
using AlgoTrader.Infrastructure.Monitoring;
using AlgoTrader.Infrastructure.Notifications;
using AlgoTrader.Infrastructure.PineScript;
using AlgoTrader.Infrastructure.PowerLanguage;
using AlgoTrader.Infrastructure.SampleData;
using AlgoTrader.Infrastructure.Storage;
using System.Runtime.Versioning;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AlgoTrader.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddAlgoTraderInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<FubonNeoOptions>(configuration.GetSection(FubonNeoOptions.SectionName));
        services.Configure<Pine2PyOptions>(configuration.GetSection(Pine2PyOptions.SectionName));

        var databasePath = StoragePaths.SqliteDatabase(configuration);

        services.AddSingleton(new SqliteTickRecorder(databasePath));
        services.AddSingleton<ITickRecorder>(provider => provider.GetRequiredService<SqliteTickRecorder>());
        if (string.Equals(configuration["Storage:Provider"], "DuckDb", StringComparison.OrdinalIgnoreCase))
        {
            var parquetRoot = StoragePaths.ParquetRoot(configuration);

            services.AddSingleton<IBarRepository>(new DuckDbParquetBarStore(parquetRoot));
        }
        else
        {
            services.AddSingleton(new SqliteBarRepository(databasePath));
            services.AddSingleton<IBarRepository>(provider => provider.GetRequiredService<SqliteBarRepository>());
        }
        services.AddSingleton<MultiChartsCsvImporter>();
        services.AddSingleton<IBarAggregator, BarAggregator>();
        services.AddSingleton<IMultiDataSynchronizer, MultiDataSynchronizer>();
        services.AddSingleton<ChartSeriesBuilder>();
        services.AddSingleton<IRequestPacer, MinuteRequestPacer>();
        services.AddSingleton<HistoricalBarDownloader>();
        services.AddSingleton<ReconnectGapFiller>();
        services.AddSingleton<FubonConnectivitySmoke>();
        services.AddSingleton<IFubonSession, FubonNeoSession>();
        RegisterSecretStore(services);
        services.AddSingleton<IFubonSdkClient, FubonSdkGateway>();
        var fubon = configuration.GetSection(FubonNeoOptions.SectionName).Get<FubonNeoOptions>() ?? new FubonNeoOptions();
        var live = string.Equals(fubon.Mode, "Live", StringComparison.OrdinalIgnoreCase) && fubon.HasCredentials;
        if (live)
        {
            services.AddSingleton<FubonSdkCandleSource>();
            services.AddSingleton<IFubonHistoricalCandles>(provider => provider.GetRequiredService<FubonSdkCandleSource>());
            services.AddSingleton<IFubonIntradaySource>(provider => provider.GetRequiredService<FubonSdkCandleSource>());
        }
        else
        {
            services.AddSingleton<RepositoryFubonCandleSource>();
            services.AddSingleton<IFubonHistoricalCandles>(provider => provider.GetRequiredService<RepositoryFubonCandleSource>());
            services.AddSingleton<IFubonIntradaySource>(provider => provider.GetRequiredService<RepositoryFubonCandleSource>());
        }
        services.Configure<PowerLanguageEngineOptions>(configuration.GetSection(PowerLanguageEngineOptions.SectionName));
        services.AddSingleton<StudyOptimizer>();
        services.AddSingleton<BacktestEngine>();
        services.AddSingleton<IBacktestEngine>(provider =>
        {
            var barClose = provider.GetRequiredService<BacktestEngine>();
            var engine = provider.GetRequiredService<IOptions<PowerLanguageEngineOptions>>().Value.Engine;
            return PowerLanguageEngineOptions.UseLegacy(engine) ? barClose : new Pl2csBacktestEngine(barClose);
        });
        services.AddSingleton<EventBacktestEngine>();
        services.AddSingleton<ResearchOptimizer>();
        services.AddSingleton<IParameterOptimizer, GridParameterOptimizer>();
        var researchPath = StoragePaths.ResearchRoot(configuration);

        services.AddSingleton(new DuckDbResearchStore(researchPath));
        services.AddSingleton<IOptimizationResultWriter>(provider => provider.GetRequiredService<DuckDbResearchStore>());
        services.AddSingleton<ITradeListStore>(provider => provider.GetRequiredService<DuckDbResearchStore>());
        services.AddSingleton<IPortfolioReportCombiner, PortfolioReportCombiner>();
        services.AddSingleton<IPositionSynchronizer, PositionSynchronizer>();
        services.AddSingleton<PreTradeRiskGuard>();
        services.AddSingleton<InMemoryOrderExecutionService>();
        services.AddSingleton<IOrderExecutionService>(provider => provider.GetRequiredService<InMemoryOrderExecutionService>());
        services.AddSingleton<IFubonTradingClient, FubonTradingGateway>();
        services.AddSingleton<LiveOrderRouter>();
        services.AddSingleton<LiveTradingCoordinator>();
        services.AddSingleton<ILiveTradingCoordinator>(provider => provider.GetRequiredService<LiveTradingCoordinator>());
        services.AddSingleton<IFubonMarketStreamClient, FubonLiveMarketStreamGateway>();
        services.AddSingleton<LiveMarketStreamService>();
        services.AddSingleton<ILiveMarketStream>(provider => provider.GetRequiredService<LiveMarketStreamService>());
        services.AddSingleton<LiveStrategyRunner>();
        services.AddSingleton<ILiveStrategyRunner>(provider => provider.GetRequiredService<LiveStrategyRunner>());
        services.Configure<LiveTradingOptions>(configuration.GetSection(LiveTradingOptions.SectionName));
        services.AddSingleton(provider => provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<LiveTradingOptions>>().Value);
        services.AddSingleton<LiveTradingGate>();
        services.AddSingleton<ILiveAuditLog>(provider =>
        {
            var options = provider.GetRequiredService<LiveTradingOptions>();
            var path = options.AuditPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                path = Path.Combine(AppContext.BaseDirectory, "data", "live-audit.log");
            }

            var capacity = options.AuditCapacity > 0 ? options.AuditCapacity : 2000;
            return new LiveAuditLog(capacity, path);
        });
        services.AddSingleton<ReplayMarketDataFeed>();
        services.AddSingleton<FubonReflectionTickFeed>();
        services.AddSingleton<IMarketDataFeed>(provider => provider.GetRequiredService<ReplayMarketDataFeed>());
        services.AddSingleton<ILiveStrategySettingsStore>(provider =>
        {
            var options = provider.GetRequiredService<LiveTradingOptions>();
            var path = options.SettingsPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                path = Path.Combine(AppContext.BaseDirectory, "data", "live-settings");
            }

            return new FileLiveStrategySettingsStore(path);
        });
        services.AddSingleton<FubonVenue>();
        services.AddSingleton<TickLiveRunner>();
        services.AddSingleton<ITickLiveRunner>(provider => provider.GetRequiredService<TickLiveRunner>());
        services.AddSingleton<IBrokerPositionSource, NullBrokerPositionSource>();
        services.Configure<TelegramOptions>(configuration.GetSection(TelegramOptions.SectionName));
        services.AddHttpClient(TelegramNotificationService.HttpClientName);
        services.AddSingleton<LoggingNotificationService>();
        services.AddSingleton<TelegramNotificationService>(provider =>
            new TelegramNotificationService(
                provider.GetRequiredService<IHttpClientFactory>(),
                provider.GetRequiredService<IOptions<TelegramOptions>>().Value));
        services.AddSingleton<INotificationService, CompositeNotificationService>();
        services.AddSingleton<PaperFillSimulator>();
        services.AddSingleton<IPaperFillSimulator>(provider => provider.GetRequiredService<PaperFillSimulator>());
        services.AddSingleton<ICustomFunctionRegistry, CustomFunctionRegistry>();
        services.AddSingleton<IPowerLanguageCompiler>(provider =>
        {
            var engine = provider.GetRequiredService<IOptions<PowerLanguageEngineOptions>>().Value.Engine;
            if (PowerLanguageEngineOptions.UseLegacy(engine))
            {
                return new PowerLanguageCompiler(provider.GetRequiredService<ICustomFunctionRegistry>());
            }

            return new Pl2csPowerLanguageCompiler();
        });
        services.AddSingleton<Pine2PyScriptImporter>();
        services.AddSingleton<IPineScriptImporter>(provider => provider.GetRequiredService<Pine2PyScriptImporter>());
        services.AddSingleton<IStrategyImporter, PowerLanguageStrategyImporter>();
        services.AddSingleton<IStrategyImporter>(provider => provider.GetRequiredService<Pine2PyScriptImporter>());
        services.AddSingleton<IMonitorAccessPolicy, HeaderMonitorAccessPolicy>();
        services.AddSingleton<SampleMarketLibrary>();
        services.AddSingleton<IMarketDataProvider, FubonNeoMarketDataProvider>();
        services.AddSingleton<BarSourceLoader>();
        services.AddSingleton<IBacktestBarLibrary>(provider =>
        {
            var library = new BacktestBarLibrary();
            var directory = BarSourceLoader.ResolveSamplesDirectory(configuration["BarSources:Directory"]);
            if (directory is not null)
            {
                provider.GetRequiredService<BarSourceLoader>().RegisterSamples(library, directory);
            }

            return library;
        });
        services.AddSingleton<IStrategyCatalog, SampleStrategyCatalog>();
        return services;
    }

    private static void RegisterSecretStore(IServiceCollection services)
    {
#if WINDOWS_SECRETS
        if (OperatingSystem.IsWindows())
        {
            AddWindowsSecretStore(services);
            return;
        }
#endif
        services.AddSingleton<ISecretStore, InMemorySecretStore>();
    }

#if WINDOWS_SECRETS
    [SupportedOSPlatform("windows")]
    private static void AddWindowsSecretStore(IServiceCollection services) =>
        services.AddSingleton<ISecretStore, WindowsSecretStore>();
#endif

    public static void SeedSampleBars(this IServiceProvider services)
    {
        var library = services.GetRequiredService<SampleMarketLibrary>();
        var repository = services.GetRequiredService<IBarRepository>();
        foreach (var series in library.Series)
        {
            repository.Upsert(series.Key, series.Value);
        }
    }
}
