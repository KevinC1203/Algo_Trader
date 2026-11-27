using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Application.Market;

public sealed class MultiDataSynchronizer : IMultiDataSynchronizer
{
    public IReadOnlyList<AlignedBar> Align(MultiDataSeries series)
    {
        ArgumentNullException.ThrowIfNull(series);
        var primary = series.Primary.Bars;
        var others = series.Streams.Where(s => s.Index != 1).ToArray();
        var pointers = others.ToDictionary(s => s.Index, _ => 0);
        var aligned = new List<AlignedBar>(primary.Count);

        for (var i = 0; i < primary.Count; i++)
        {
            var bar = primary[i];
            var snapshots = new Dictionary<int, DataStreamSnapshot>
            {
                [1] = new(1, i + 1, bar),
            };

            foreach (var stream in others)
            {
                var pointer = pointers[stream.Index];
                while (pointer < stream.Bars.Count && stream.Bars[pointer].Timestamp <= bar.Timestamp)
                {
                    pointer++;
                }

                pointers[stream.Index] = pointer;
                var latest = pointer == 0 ? null : stream.Bars[pointer - 1];
                snapshots[stream.Index] = new(stream.Index, pointer, latest);
            }

            aligned.Add(new AlignedBar(i, bar, snapshots));
        }

        return aligned;
    }
}
