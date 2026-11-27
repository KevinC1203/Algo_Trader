using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Abstractions;

public interface IBarAggregator
{
    IReadOnlyList<Bar> AggregateTime(IReadOnlyList<Tick> ticks, TimeSpan interval);

    IReadOnlyList<Bar> AggregateTick(IReadOnlyList<Tick> ticks, int ticksPerBar);

    IReadOnlyList<Bar> AggregateVolume(IReadOnlyList<Tick> ticks, double volumeThreshold);

    IReadOnlyList<Bar> AggregateRange(IReadOnlyList<Tick> ticks, double range);

    IReadOnlyList<Bar> ToHeikinAshi(IReadOnlyList<Bar> bars);

    IReadOnlyList<Bar> ToRenko(IReadOnlyList<Bar> bars, double brickSize);

    IReadOnlyList<Bar> ToKagi(IReadOnlyList<Bar> bars, double reversal);

    IReadOnlyList<Bar> ToLineBreak(IReadOnlyList<Bar> bars, int lines);

    IReadOnlyList<Bar> ToPointAndFigure(IReadOnlyList<Bar> bars, double boxSize, int reversalBoxes);
}

/// <summary>
/// Data2 (and DataN) values update only when that stream's bar has closed,
/// which is when its timestamp is less than or equal to the Data1 bar being calculated.
/// </summary>
public sealed record DataStreamSnapshot(int DataStream, int ClosedCount, Bar? Latest);

public sealed record AlignedBar(
    int PrimaryIndex,
    Bar Primary,
    IReadOnlyDictionary<int, DataStreamSnapshot> Streams);

public interface IMultiDataSynchronizer
{
    IReadOnlyList<AlignedBar> Align(MultiDataSeries series);
}
