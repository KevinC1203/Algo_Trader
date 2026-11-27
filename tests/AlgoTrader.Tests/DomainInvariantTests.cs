using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Pricing;
using AlgoTrader.Domain.Sessions;
using AlgoTrader.Domain.State;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Tests;

public class DomainInvariantTests
{
    [Fact]
    public void Tx_instrument_matches_multicharts_point_value_and_tick()
    {
        var tx = Instrument.TaiwanIndexFutures;
        Assert.Equal("TX~", tx.Symbol);
        Assert.Equal(InstrumentKind.Futures, tx.Kind);
        Assert.Equal(1d, tx.TickSize);
        Assert.Equal(200d, tx.PointValue);
        Assert.Equal("TWD", tx.Currency);
        Assert.Equal("TAIFEX", tx.Exchange);
    }

    [Fact]
    public void Tick_rounding_uses_away_from_zero_and_rejects_bad_ticks()
    {
        Assert.Equal(22848d, PriceMath.RoundToTick(22848.05, 1));
        Assert.Equal(22848d, PriceMath.RoundToTick(22848.49, 1));
        Assert.Equal(22849d, PriceMath.RoundToTick(22848.5, 1));
        Assert.Equal(100.13d, PriceMath.RoundToTick(100.126, 0.01));
        Assert.Equal(100.12d, PriceMath.RoundToTick(100.124, 0.01));
        Assert.Equal(100.5d, PriceMath.RoundToTick(100.25, 0.5));
        Assert.Equal(-101d, PriceMath.RoundToTick(-100.5, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PriceMath.RoundToTick(100, 0));
    }

    [Fact]
    public void Atr_stop_amount_matches_decimal_oracle_and_lands_on_a_tx_tick()
    {
        // OB's protective amount is ATR(21) * 3.5 * pointValue. Decimal is the oracle;
        // the engine then tick-rounds the double price. float32 is not part of this path.
        const decimal atr = 21.7m;
        const decimal pointValue = 200m;
        const decimal entry = 22924m;
        var amount = atr * 3.5m * pointValue;
        var raw = entry - (amount / pointValue);
        var stop = Instrument.TaiwanIndexFutures.RoundToTick((double)raw);

        Assert.Equal(15190m, amount);
        Assert.Equal(22848.05m, raw);
        Assert.Equal(22848d, stop);
        Assert.True(PriceMath.IsOnTick(stop, 1));
    }

    [Fact]
    public void Ob_round_trip_profit_matches_the_multicharts_trade_list()
    {
        // First OB trade: Lin1 22924 -> Stop Loss 22638, 1 contract, point value 200.
        var profit = TradeMath.ProfitCurrency(PositionSide.Long, 22924, 22638, 1, 200);
        var percent = TradeMath.ProfitPercent(profit, 22924, 200, 1);

        Assert.Equal(-57200d, profit);
        Assert.Equal(-1.2476007677543186d, percent, precision: 8);
    }

    [Fact]
    public void Stocks_and_options_share_tick_rounding()
    {
        var stock = Instrument.Stock("2330", "TSMC", 0.5, "TWD", "TWSE");
        Assert.Equal(InstrumentKind.Stock, stock.Kind);
        Assert.Equal(601d, stock.RoundToTick(601.24));
        Assert.Equal(601.5d, stock.RoundToTick(601.26));

        var option = Instrument.Option("TXO", "TX call", 1, 50, "TWD", "TAIFEX", "TX", 23000, new DateOnly(2026, 12, 16), OptionRight.Call);
        Assert.Equal(InstrumentKind.Options, option.Kind);
        Assert.Equal(OptionRight.Call, option.Right);
        Assert.Throws<ArgumentException>(() => Instrument.Option("TXO", "bad", 1, 50, "TWD", "TAIFEX", " ", 1, new DateOnly(2026, 1, 1), OptionRight.Put));
    }

    [Fact]
    public void Bar_rejects_an_inconsistent_range()
    {
        Assert.Throws<ArgumentException>(() => new Bar(DateTimeOffset.UnixEpoch, 10, 9, 8, 10, 1));
    }

    [Fact]
    public void Per_bar_protection_is_not_active_on_the_next_bar()
    {
        var protection = new BarScopedProtection(4, 1000, null);
        Assert.True(protection.IsActiveOn(4));
        Assert.False(protection.IsActiveOn(5));
        Assert.True(protection.HasOrder);
        Assert.Throws<ArgumentOutOfRangeException>(() => new BarScopedProtection(1, -1, null));
    }

    [Fact]
    public void Pyramiding_defaults_to_one_entry_per_direction()
    {
        Assert.Equal(1, new PyramidingSettings().MaxEntriesPerDirection);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PyramidingSettings(0));
        Assert.Equal(1, new AlgoTrader.Domain.Backtest.BacktestConfig().MaxEntriesPerDirection);
    }

    [Fact]
    public void Taiwan_session_covers_day_night_and_the_gap_between_them()
    {
        var session = TradingSession.TaiwanIndexFutures;
        Assert.True(session.IsDay(new TimeOnly(8, 45)));
        Assert.True(session.IsDay(new TimeOnly(13, 45)));
        Assert.True(session.IsNight(new TimeOnly(15, 0)));
        Assert.True(session.IsNight(new TimeOnly(2, 48)));
        Assert.True(session.IsNight(new TimeOnly(5, 0)));
        Assert.False(session.Contains(new TimeOnly(14, 30)));
        Assert.False(session.Contains(new TimeOnly(6, 0)));
    }

    [Fact]
    public void Intrabarpersist_keeps_updates_that_a_normal_var_resets()
    {
        var persisted = new IntrabarVariable<int>(0, intrabarPersist: true);
        var normal = new IntrabarVariable<int>(0, intrabarPersist: false);

        persisted.BeginUpdate();
        normal.BeginUpdate();
        persisted.Value = 5;
        normal.Value = 5;

        persisted.BeginUpdate();
        normal.BeginUpdate();
        Assert.Equal(5, persisted.Value);
        Assert.Equal(0, normal.Value);

        persisted.Value = 7;
        normal.Value = 3;
        persisted.CommitBar();
        normal.CommitBar();

        persisted.BeginUpdate();
        normal.BeginUpdate();
        Assert.Equal(7, persisted.Value);
        Assert.Equal(3, normal.Value);
    }
}
