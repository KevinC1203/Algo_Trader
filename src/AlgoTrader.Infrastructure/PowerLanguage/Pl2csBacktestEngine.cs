using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Infrastructure.PowerLanguage;

/// <summary>
/// Sends a <see cref="Pl2csHostedStrategy"/> through PL2CS's engine.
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

        return _barClose.Run(strategy, data, config);
    }
}
