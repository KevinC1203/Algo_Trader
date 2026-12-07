using AlgoTrader.Domain.Pricing;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Application.Execution;

/// <summary>
/// Platform defaults: TX futures 40 TWD per side, stock futures 25 TWD per side per lot,
/// futures transaction tax 0.00002 of price × point value × lots, charged per fill.
/// Slippage is in points and is adverse.
/// </summary>
public sealed record CostSchedule
{
    public CostSchedule(double commissionPerSidePerLot, double transactionTaxRate, double slippagePoints)
    {
        if (commissionPerSidePerLot < 0 || !double.IsFinite(commissionPerSidePerLot))
        {
            throw new ArgumentOutOfRangeException(nameof(commissionPerSidePerLot));
        }

        if (transactionTaxRate < 0 || !double.IsFinite(transactionTaxRate))
        {
            throw new ArgumentOutOfRangeException(nameof(transactionTaxRate));
        }

        if (slippagePoints < 0 || !double.IsFinite(slippagePoints))
        {
            throw new ArgumentOutOfRangeException(nameof(slippagePoints));
        }

        CommissionPerSidePerLot = commissionPerSidePerLot;
        TransactionTaxRate = transactionTaxRate;
        SlippagePoints = slippagePoints;
    }

    public static CostSchedule None { get; } = new(0, 0, 0);

    public static CostSchedule TaiwanIndexFutures { get; } = new(40d, 2e-5, 0);

    public static CostSchedule StockFutures { get; } = new(25d, 2e-5, 0);

    public double CommissionPerSidePerLot { get; }

    public double TransactionTaxRate { get; }

    public double SlippagePoints { get; }

    public double Commission(int lots) => CommissionPerSidePerLot * lots;

    public double Tax(double fillPrice, double pointValue, int lots) =>
        fillPrice * pointValue * lots * TransactionTaxRate;

    public double SideTotal(double fillPrice, double pointValue, int lots) =>
        Commission(lots) + Tax(fillPrice, pointValue, lots);

    public double Slip(OrderAction action, double price, double tickSize)
    {
        var slipped = action is OrderAction.Buy or OrderAction.BuyToCover
            ? price + SlippagePoints
            : price - SlippagePoints;
        return PriceMath.RoundToTick(slipped, tickSize);
    }
}
