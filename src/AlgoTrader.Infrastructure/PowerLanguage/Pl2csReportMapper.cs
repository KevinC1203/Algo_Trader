using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;
using AlgoTrader.Infrastructure.Storage;

namespace AlgoTrader.Infrastructure.PowerLanguage;

/// <summary>
/// Maps a PL2CS <see cref="PL2CS.Runtime.BacktestResult"/> onto <see cref="BacktestReport"/>.
/// Fill prices stay the engine's prices. Commission, tax, and slippage from
/// <see cref="BacktestConfig"/> are applied to the reported profit.
/// </summary>
internal static class Pl2csReportMapper
{
    public static BacktestReport Map(string strategyName, MultiDataSeries data, BacktestConfig config, PL2CS.Runtime.BacktestResult result)
    {
        var primary = data.Primary;
        var bars = primary.Bars;
        var point = primary.Instrument.PointValue;
        var offset = bars.Count == 0 ? MultiChartsBarParser.TaiwanOffset : bars[0].Timestamp.Offset;
        var trades = new List<TradeRecord>();
        var signals = new List<StrategySignal>();
        var orders = new List<Order>();
        var fills = new List<Fill>();
        var cumulative = 0d;
        var nextOrder = 1;
        foreach (var trade in result.Trades)
        {
            if (trade.ExitTime is not DateTime exitClock || trade.ExitPrice is not double exitPrice)
            {
                continue;
            }

            var quantity = trade.Quantity;
            if (quantity <= 0)
            {
                continue;
            }

            var side = trade.Direction >= 0 ? PositionSide.Long : PositionSide.Short;
            var entryTime = Stamp(trade.EntryTime, offset);
            var exitTime = Stamp(exitClock, offset);
            var entryIndex = IndexOf(bars, trade.EntryTime);
            var exitIndex = IndexOf(bars, exitClock);
            var gross = TradeMath.ProfitCurrency(side, trade.EntryPrice, exitPrice, quantity, point);
            var commission = config.CommissionPerContractPerSide * quantity * 2d;
            var tax = config.TransactionTaxRate * point * quantity * (trade.EntryPrice + exitPrice);
            var slippage = config.SlippagePoints * point * quantity * 2d;
            var profit = gross - commission - tax - slippage;
            cumulative += profit;
            var denominator = trade.EntryPrice * point * quantity;
            var fraction = denominator == 0d ? 0d : profit / denominator;
            var (favorable, adverse) = Excursion(bars, entryIndex, exitIndex, side, trade.EntryPrice, point);
            var entryNumber = nextOrder++;
            var exitNumber = nextOrder++;
            var entryAction = side == PositionSide.Long ? OrderAction.Buy : OrderAction.SellShort;
            var exitAction = side == PositionSide.Long ? OrderAction.Sell : OrderAction.BuyToCover;
            var entrySignal = trade.EntrySignal ?? string.Empty;
            var exitSignal = trade.ExitSignal ?? string.Empty;
            trades.Add(new TradeRecord(
                trades.Count + 1,
                entryNumber,
                exitNumber,
                side,
                entrySignal,
                exitSignal,
                entryTime,
                exitTime,
                trade.EntryPrice,
                exitPrice,
                quantity,
                profit,
                fraction,
                cumulative,
                favorable,
                adverse));
            orders.Add(OrderOf(entryNumber, entrySignal, entryAction, OrderTiming.NextBar, quantity, trade.EntryPrice, entryIndex, entryTime));
            orders.Add(OrderOf(exitNumber, exitSignal, exitAction, OrderTiming.ThisBarOnClose, quantity, exitPrice, exitIndex, exitTime));
            var fillCommission = config.CommissionPerContractPerSide * quantity;
            fills.Add(new Fill(entryNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), entrySignal, entryAction, entryTime, trade.EntryPrice, quantity, fillCommission, entryIndex));
            fills.Add(new Fill(exitNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), exitSignal, exitAction, exitTime, exitPrice, quantity, fillCommission, exitIndex));
            signals.Add(new StrategySignal(entrySignal, SignalMarkerKind.Entry, side, entryTime, trade.EntryPrice, entryIndex));
            signals.Add(new StrategySignal(exitSignal, SignalMarkerKind.Exit, side, exitTime, exitPrice, exitIndex));
        }

        var equity = BuildEquity(bars, trades, config.InitialCapital);
        var grossProfit = trades.Where(trade => trade.Profit > 0).Sum(trade => trade.Profit);
        var grossLoss = trades.Where(trade => trade.Profit < 0).Sum(trade => -trade.Profit);
        var net = trades.Sum(trade => trade.Profit);
        return new BacktestReport(
            strategyName,
            config,
            trades,
            signals,
            orders,
            fills,
            equity,
            net,
            grossProfit,
            grossLoss,
            MaxDrawdown(equity),
            config.InitialCapital + net,
            trades.Count(trade => trade.Profit > 0),
            trades.Count(trade => trade.Profit < 0));
    }

    private static Order OrderOf(
        int number,
        string signal,
        OrderAction action,
        OrderTiming timing,
        int quantity,
        double price,
        int barIndex,
        DateTimeOffset time) =>
        new(
            number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            signal,
            action,
            OrderType.Market,
            timing,
            quantity,
            price,
            barIndex,
            time);

    private static DateTimeOffset Stamp(DateTime clock, TimeSpan offset) =>
        new(DateTime.SpecifyKind(clock, DateTimeKind.Unspecified), offset);

    private static int IndexOf(IReadOnlyList<Bar> bars, DateTime clock)
    {
        for (var i = 0; i < bars.Count; i++)
        {
            if (bars[i].Timestamp.DateTime == clock)
            {
                return i;
            }
        }

        return 0;
    }

    private static (double Favorable, double Adverse) Excursion(
        IReadOnlyList<Bar> bars,
        int entryIndex,
        int exitIndex,
        PositionSide side,
        double entry,
        double point)
    {
        var high = entry;
        var low = entry;
        var start = Math.Clamp(Math.Min(entryIndex, exitIndex), 0, Math.Max(0, bars.Count - 1));
        var end = Math.Clamp(Math.Max(entryIndex, exitIndex), 0, Math.Max(0, bars.Count - 1));
        for (var i = start; i <= end && i < bars.Count; i++)
        {
            high = Math.Max(high, bars[i].High);
            low = Math.Min(low, bars[i].Low);
        }

        if (side == PositionSide.Long)
        {
            return (Math.Max(0d, (high - entry) * point), Math.Min(0d, (low - entry) * point));
        }

        return (Math.Max(0d, (entry - low) * point), Math.Min(0d, (entry - high) * point));
    }

    private static List<EquityPoint> BuildEquity(IReadOnlyList<Bar> bars, IReadOnlyList<TradeRecord> trades, double initialCapital)
    {
        var equity = new List<EquityPoint>();
        if (bars.Count > 0)
        {
            equity.Add(new EquityPoint(bars[0].Timestamp, initialCapital));
        }

        var running = initialCapital;
        foreach (var trade in trades)
        {
            running += trade.Profit;
            equity.Add(new EquityPoint(trade.ExitTime, running));
        }

        return equity;
    }

    private static double MaxDrawdown(IReadOnlyList<EquityPoint> equity)
    {
        var peak = double.NegativeInfinity;
        var max = 0d;
        foreach (var point in equity)
        {
            peak = Math.Max(peak, point.Equity);
            max = Math.Max(max, peak - point.Equity);
        }

        return max < 0 || double.IsNegativeInfinity(peak) ? 0 : max;
    }
}
