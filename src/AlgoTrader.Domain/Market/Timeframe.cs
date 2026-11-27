namespace AlgoTrader.Domain.Market;

/// <summary>
/// Chart constructions AlgoTrader must be able to request. Time bars come from
/// the broker when supported. Every other transform is synthesized locally.
/// </summary>
public enum ChartTransformType
{
    Time,
    Tick,
    Volume,
    Renko,
    Range,
    HeikinAshi,
    Kagi,
    LineBreak,
    PointAndFigure,
}

public sealed record Timeframe(ChartTransformType Transform, int Interval, string Unit)
{
    public int Interval { get; init; } = Interval > 0
        ? Interval
        : throw new ArgumentOutOfRangeException(nameof(Interval), "Interval must be positive.");

    public string Unit { get; init; } = string.IsNullOrWhiteSpace(Unit)
        ? throw new ArgumentException("Unit is required.", nameof(Unit))
        : Unit.Trim();

    public static Timeframe Minutes(int minutes) => new(ChartTransformType.Time, minutes, "min");

    public string Label => Transform switch
    {
        ChartTransformType.Time => $"{Interval} {Unit}",
        ChartTransformType.Tick => $"{Interval} tick",
        ChartTransformType.Volume => $"{Interval} volume",
        ChartTransformType.Renko => $"Renko {Interval}",
        ChartTransformType.Range => $"Range {Interval}",
        ChartTransformType.HeikinAshi => $"Heikin-Ashi {Interval} {Unit}",
        ChartTransformType.Kagi => $"Kagi {Interval}",
        ChartTransformType.LineBreak => $"{Interval}-line break",
        ChartTransformType.PointAndFigure => $"P&F {Interval}",
        _ => Transform.ToString(),
    };
}
