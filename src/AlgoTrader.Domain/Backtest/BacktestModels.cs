using AlgoTrader.Domain.Sessions;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Domain.Backtest;

public enum FillAssumption
{
    /// <summary>
    /// MultiCharts 傳統模式: a stop or limit fills when price touches it.
    /// A gap through the trigger fills at the open. IOG / 細部資料 is off.
    /// </summary>
    TraditionalTouch,
}

public sealed record EquityPoint(DateTimeOffset Time, double Equity);

/// <summary>
/// Backtest assumptions mirrored from the MultiCharts 設定 sheet:
/// initial capital 100,000, zero commission, zero slippage, point value on the instrument.
/// <see cref="MaxEntriesPerDirection"/> defaults to 1 (no pyramiding).
/// </summary>
public sealed record BacktestConfig
{
    public double InitialCapital { get; init; } = 100_000d;

    public double CommissionPerContractPerSide { get; init; }

    public double SlippagePoints { get; init; }

    /// <summary>Fraction of price × point value × quantity, charged on the entry fill and the exit fill. Zero leaves existing reports unchanged.</summary>
    public double TransactionTaxRate { get; init; }

    public int MaxEntriesPerDirection { get; init; } = 1;

    /// <summary>
    /// When true the engine invokes <c>OnTick</c> so intrabarpersist state can update.
    /// Tick-level order fills are Phase 1 batch 2 and are not simulated.
    /// </summary>
    public bool IntrabarOrderGeneration { get; init; }

    public TradingSession Session { get; init; } = TradingSession.TaiwanIndexFutures;

    public FillAssumption FillAssumption { get; init; } = FillAssumption.TraditionalTouch;

    public BacktestConfig()
    {
        EnsureValid();
    }

    public void EnsureValid()
    {
        if (!double.IsFinite(InitialCapital) || InitialCapital < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialCapital));
        }

        if (CommissionPerContractPerSide < 0 || !double.IsFinite(CommissionPerContractPerSide))
        {
            throw new ArgumentOutOfRangeException(nameof(CommissionPerContractPerSide));
        }

        if (SlippagePoints < 0 || !double.IsFinite(SlippagePoints))
        {
            throw new ArgumentOutOfRangeException(nameof(SlippagePoints));
        }

        if (TransactionTaxRate < 0 || !double.IsFinite(TransactionTaxRate))
        {
            throw new ArgumentOutOfRangeException(nameof(TransactionTaxRate));
        }

        if (MaxEntriesPerDirection < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxEntriesPerDirection), "Default is 1. Raise it only to enable pyramiding.");
        }
    }
}

public sealed record BacktestReport(
    string StrategyName,
    BacktestConfig Config,
    IReadOnlyList<TradeRecord> Trades,
    IReadOnlyList<StrategySignal> Signals,
    IReadOnlyList<Order> Orders,
    IReadOnlyList<Fill> Fills,
    IReadOnlyList<EquityPoint> Equity,
    double NetProfit,
    double GrossProfit,
    double GrossLoss,
    double MaxDrawdown,
    double EndingEquity,
    int WinningTrades,
    int LosingTrades)
{
    public int TradeCount => Trades.Count;

    public double WinRate => TradeCount == 0 ? 0 : (double)WinningTrades / TradeCount;

    /// <summary>Sum of closed-trade profits. Same figure as <see cref="NetProfit"/>.</summary>
    public double ClosedTradeNet => NetProfit;

    /// <summary>Unrealized profit of a position still open on the last bar. Zero when the run ends flat.</summary>
    public double OpenPositionProfit { get; init; }

    /// <summary>Closed-trade net plus <see cref="OpenPositionProfit"/>.</summary>
    public double NetIncludingOpen => NetProfit + OpenPositionProfit;
}

/// <summary>Several single-strategy reports merged onto one equity timeline.</summary>
public sealed record CombinedPortfolioReport(
    IReadOnlyList<string> StrategyNames,
    IReadOnlyList<TradeRecord> TradesByExitTime,
    double NetProfit,
    IReadOnlyList<EquityPoint> Equity,
    double MaxDrawdown,
    double EndingEquity);
