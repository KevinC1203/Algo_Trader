using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Strategies;

/// <summary>
/// Native sample used by the chart and the regression test.
/// On the first bar the engine will calculate, buy one contract at the next bar's open.
/// Ten bars after that signal bar, exit at the close. Pyramiding stays at the default of one.
/// </summary>
public sealed class DemoHoldStrategy : StrategyBase
{
    public const string StrategyName = "Demo Hold";

    private readonly double _exitBar;
    private readonly double _contracts;

    public DemoHoldStrategy(double exitBar = 12, double contracts = 1)
    {
        if (exitBar < 1 || contracts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(exitBar));
        }

        _exitBar = exitBar;
        _contracts = contracts;
    }

    public override string Name => StrategyName;

    public override string Description =>
        "Native C# sample. Buys one TX contract on the next bar's open and exits this bar on close ten bars later. " +
        "MaxEntriesPerDirection stays at 1.";

    public override IReadOnlyList<StrategyParameter> Parameters =>
    [
        new("exitBar", _exitBar, 2, 30, 1),
        new("contracts", _contracts, 1, 3, 1),
    ];

    public override int MaxBarsBack(int dataStream) => dataStream == 1 ? 1 : 0;

    public override void OnBarClose(IStrategyContext context)
    {
        var quantity = Math.Max(1, (int)_contracts);
        if (context.MarketPosition == PositionSide.Flat && context.CurrentBarIndex == 1)
        {
            context.Buy("LE", quantity, OrderRequest.NextBarMarket());
        }

        if (context.MarketPosition == PositionSide.Long && context.CurrentBarIndex >= (int)_exitBar)
        {
            context.Sell("LX", quantity, OrderRequest.ThisBarOnClose());
        }
    }
}
