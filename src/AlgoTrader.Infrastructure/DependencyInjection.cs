using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Backtesting;
using AlgoTrader.Application.Charts;
using AlgoTrader.Application.Execution;
using AlgoTrader.Application.Market;
using AlgoTrader.Application.Optimization;
using AlgoTrader.Application.Portfolio;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Infrastructure.Execution;
using AlgoTrader.Infrastructure.FubonNeo;
using AlgoTrader.Infrastructure.Monitoring;
using AlgoTrader.Infrastructure.Notifications;
using AlgoTrader.Infrastructure.SampleData;
using AlgoTrader.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AlgoTrader.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddAlgoTraderInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<FubonNeoOptions>(configuration.GetSection(FubonNeoOptions.SectionName));

        services.AddSingleton<IBarRepository, InMemoryBarRepository>();
        services.AddSingleton<ITickRecorder, InMemoryTickRecorder>();
        services.AddSingleton<IBarAggregator, BarAggregator>();
        services.AddSingleton<IMultiDataSynchronizer, MultiDataSynchronizer>();
        services.AddSingleton<IBacktestEngine, BacktestEngine>();
        services.AddSingleton<IParameterOptimizer, GridParameterOptimizer>();
        services.AddSingleton<IPortfolioReportCombiner, PortfolioReportCombiner>();
        services.AddSingleton<IPositionSynchronizer, PositionSynchronizer>();
        services.AddSingleton<IOrderExecutionService, InMemoryOrderExecutionService>();
        services.AddSingleton<INotificationService, LoggingNotificationService>();
        services.AddSingleton<TelegramNotificationService>();
        services.AddSingleton<IPowerLanguageCompiler, PowerLanguageCompiler>();
        services.AddSingleton<IMonitorAccessPolicy, HeaderMonitorAccessPolicy>();
        services.AddSingleton<SampleMarketLibrary>();
        services.AddSingleton<IMarketDataProvider, FubonNeoMarketDataProvider>();
        services.AddSingleton<IStrategyCatalog, SampleStrategyCatalog>();
        return services;
    }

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
