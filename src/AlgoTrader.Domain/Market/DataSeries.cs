namespace AlgoTrader.Domain.Market;

/// <summary>
/// One PowerLanguage data stream (Data1, Data2, ... DataN).
/// <see cref="MaxBarsBack"/> is the largest bars-back index this stream must
/// satisfy before a strategy is allowed to calculate, independent of the strategy's own setting.
/// </summary>
public sealed record DataStream(
    int Index,
    Instrument Instrument,
    Timeframe Timeframe,
    IReadOnlyList<Bar> Bars,
    int MaxBarsBack = 0)
{
    public int Index { get; init; } = Index >= 1
        ? Index
        : throw new ArgumentOutOfRangeException(nameof(Index), "Data streams are 1-based (Data1..DataN).");

    public int MaxBarsBack { get; init; } = MaxBarsBack >= 0
        ? MaxBarsBack
        : throw new ArgumentOutOfRangeException(nameof(MaxBarsBack));

    public IReadOnlyList<Bar> Bars { get; init; } = ValidateBars(Bars);

    private static IReadOnlyList<Bar> ValidateBars(IReadOnlyList<Bar> bars)
    {
        ArgumentNullException.ThrowIfNull(bars);
        for (var i = 1; i < bars.Count; i++)
        {
            if (bars[i].Timestamp < bars[i - 1].Timestamp)
            {
                throw new ArgumentException("Bars must be ordered by timestamp ascending.");
            }
        }

        return bars;
    }
}

/// <summary>
/// Data1..DataN aligned on the primary stream's clock.
/// Ticks are optional and only consulted when intrabar callbacks are enabled.
/// </summary>
public sealed class MultiDataSeries
{
    public MultiDataSeries(IReadOnlyList<DataStream> streams, IReadOnlyList<Tick>? ticks = null)
    {
        ArgumentNullException.ThrowIfNull(streams);
        if (streams.Count == 0)
        {
            throw new ArgumentException("At least Data1 is required.", nameof(streams));
        }

        if (streams.Any(s => s.Index == 1) is false)
        {
            throw new ArgumentException("Data1 (index 1) is required.", nameof(streams));
        }

        var duplicate = streams.GroupBy(s => s.Index).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException($"Data stream {duplicate.Key} is declared more than once.");
        }

        Streams = streams.OrderBy(s => s.Index).ToArray();
        Ticks = ticks ?? [];
    }

    public IReadOnlyList<DataStream> Streams { get; }

    public IReadOnlyList<Tick> Ticks { get; }

    public DataStream Primary => Streams.First(s => s.Index == 1);

    public DataStream Require(int index) =>
        Streams.FirstOrDefault(s => s.Index == index)
        ?? throw new KeyNotFoundException($"Data{index} is not loaded.");
}
