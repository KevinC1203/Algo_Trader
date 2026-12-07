using AlgoTrader.Application.Backtesting;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Infrastructure.SampleData;

/// <summary>
/// Expands the embedded TX day session into warmup bars plus an OHLC tick path.
/// Paper mode can replay this without a Fubon login.
/// </summary>
public static class SampleTickReplay
{
    public static (IReadOnlyList<Bar> Warmup, IReadOnlyList<Tick> Ticks) TaiwanIndexDay(string symbol, int warmupBars = 60)
    {
        var bars = SampleMarketLibrary.BuildTaiwanIndexOneMinute(new DateOnly(2024, 10, 29));
        var take = Math.Clamp(warmupBars, 0, Math.Max(0, bars.Count - 1));
        var warmup = bars.Take(take).ToArray();
        var ticks = new List<Tick>();
        long serial = 1;
        foreach (var bar in bars.Skip(take))
        {
            var path = BarMagnifier.Path(bar);
            var open = bar.Timestamp.AddMinutes(-1);
            for (var i = 0; i < path.Count; i++)
            {
                var stamp = open.AddSeconds(5 + (i * 12));
                if (stamp >= bar.Timestamp)
                {
                    stamp = bar.Timestamp.AddMilliseconds(-10);
                }

                ticks.Add(new Tick(stamp, symbol, path[i], 1, serial: serial++));
            }
        }

        return (warmup, ticks);
    }
}
