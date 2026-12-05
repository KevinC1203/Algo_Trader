using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Infrastructure.PineScript;

namespace AlgoTrader.Infrastructure.PowerLanguage;

/// <summary>
/// Sends a PL2CS study through PL2CS's engine and a Pine study through pine2py when the CLI is installed.
/// Every other <see cref="IStrategy"/> stays on <see cref="AlgoTrader.Application.Backtesting.BacktestEngine"/>.
/// </summary>
public sealed class Pl2csBacktestEngine : IBacktestEngine
{
    private readonly IBacktestEngine _barClose;

    public Pl2csBacktestEngine(IBacktestEngine barClose)
    {
        _barClose = barClose;
    }

    public BacktestReport Run(IStrategy strategy, MultiDataSeries data, BacktestConfig config)
    {
        if (strategy is Pl2csHostedStrategy hosted)
        {
            return hosted.RunPl2cs(data, config);
        }

        if (strategy is Pine2PyHostedStrategy pine && pine.TryRun(data, config, out var report))
        {
            return report;
        }

        return _barClose.Run(strategy, data, config);
    }
}
