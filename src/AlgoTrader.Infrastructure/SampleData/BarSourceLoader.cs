using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;
using AlgoTrader.Infrastructure.Storage;

namespace AlgoTrader.Infrastructure.SampleData;

/// <summary>
/// Reads MultiCharts ASCII bar files into <see cref="IBacktestBarLibrary"/>.
/// Known TX exports are bundled when <c>ALGOTRADER_MC_SAMPLES</c> (or a configured directory) is present.
/// </summary>
public sealed class BarSourceLoader
{
    public const string McSampleOrigin = "mc-sample";
    public const string UploadOrigin = "upload";
    public const string PathOrigin = "path";

    public static string? ResolveSamplesDirectory(string? configured)
    {
        foreach (var candidate in new[]
        {
            configured,
            Environment.GetEnvironmentVariable("ALGOTRADER_MC_SAMPLES"),
            "/tmp/mc-samples",
        })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    public IReadOnlyList<BarSourceSummary> RegisterSamples(IBacktestBarLibrary library, string directory)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Bar directory '{directory}' was not found.");
        }

        var added = new List<BarSourceSummary>();
        var consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        added.AddRange(RegisterBundle(
            library,
            directory,
            consumed,
            "mc-ob",
            "MC sample · OB · TX 14 min",
            [("TX~ 14 min.txt", 14, 1)]));
        added.AddRange(RegisterBundle(
            library,
            directory,
            consumed,
            "mc-tx-sx",
            "MC sample · TX_SX · TX 5 min",
            [("TX~ 5 分鐘.txt", 5, 1)]));
        added.AddRange(RegisterBundle(
            library,
            directory,
            consumed,
            "mc-tx-ekel14",
            "MC sample · TX_EKel14 · TX 14 min + 56 min",
            [("TX~ 14 分鐘.txt", 14, 1), ("TX~ 56 分鐘.txt", 56, 2)]));

        foreach (var file in Directory.EnumerateFiles(directory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(file);
            if (consumed.Contains(name) || !IsBarFile(name))
            {
                continue;
            }

            try
            {
                added.Add(LoadFile(library, file, GuessMinutes(name), 1, "file-" + Slug(name), $"MC sample · {name}", McSampleOrigin));
                consumed.Add(name);
            }
            catch (ArgumentException)
            {
                // A non-bar text file in the folder is skipped. An explicit path load still reports the error.
            }
        }

        return added;
    }

    public BarSourceSummary LoadText(
        IBacktestBarLibrary library,
        string fileName,
        string content,
        int intervalMinutes,
        int streamIndex,
        string? sourceId,
        string? label = null,
        string origin = UploadOrigin)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var bars = ParseBars(fileName, content);
        var id = string.IsNullOrWhiteSpace(sourceId) ? origin + "-" + Slug(fileName) : sourceId.Trim();
        var resolved = string.IsNullOrWhiteSpace(label)
            ? $"{Path.GetFileName(fileName)} · {intervalMinutes} min"
            : label.Trim();
        return library.UpsertStream(id, resolved, Stream(streamIndex, intervalMinutes, bars), origin);
    }

    public BarSourceSummary LoadFile(
        IBacktestBarLibrary library,
        string path,
        int intervalMinutes,
        int streamIndex,
        string? sourceId,
        string? label = null,
        string origin = PathOrigin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Bar file '{path}' was not found.", path);
        }

        var content = File.ReadAllText(path);
        return LoadText(library, Path.GetFileName(path), content, intervalMinutes, streamIndex, sourceId ?? "file-" + Slug(Path.GetFileName(path)), label, origin);
    }

    public static int GuessMinutes(string fileName)
    {
        foreach (var (token, minutes) in new (string Token, int Minutes)[]
        {
            ("56", 56),
            ("30", 30),
            ("15", 15),
            ("14", 14),
            ("60", 60),
            ("5", 5),
            ("1", 1),
        })
        {
            if (fileName.Contains(token, StringComparison.Ordinal))
            {
                return minutes;
            }
        }

        return 5;
    }

    private static IReadOnlyList<BarSourceSummary> RegisterBundle(
        IBacktestBarLibrary library,
        string directory,
        HashSet<string> consumed,
        string id,
        string label,
        IReadOnlyList<(string File, int Minutes, int Stream)> parts)
    {
        if (parts.Any(part => !File.Exists(Path.Combine(directory, part.File))))
        {
            return [];
        }

        BarSourceSummary? last = null;
        foreach (var part in parts.OrderBy(part => part.Stream))
        {
            last = LoadFileUnchecked(library, Path.Combine(directory, part.File), part.Minutes, part.Stream, id, label);
            consumed.Add(part.File);
        }

        return last is null ? [] : [last];
    }

    private static BarSourceSummary LoadFileUnchecked(
        IBacktestBarLibrary library,
        string path,
        int intervalMinutes,
        int streamIndex,
        string sourceId,
        string label)
    {
        var content = File.ReadAllText(path);
        var bars = ParseBars(path, content);
        return library.UpsertStream(sourceId, label, Stream(streamIndex, intervalMinutes, bars), McSampleOrigin);
    }

    private static DataStream Stream(int streamIndex, int intervalMinutes, IReadOnlyList<Bar> bars)
    {
        if (intervalMinutes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(intervalMinutes), "Interval minutes must be positive.");
        }

        if (streamIndex < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(streamIndex), "Data streams are 1-based.");
        }

        return new DataStream(streamIndex, Instrument.TaiwanIndexFutures, Timeframe.Minutes(intervalMinutes), bars);
    }

    private static IReadOnlyList<Bar> ParseBars(string fileName, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new ArgumentException($"'{fileName}' has no bars.");
        }

        IReadOnlyList<Bar> bars;
        try
        {
            bars = MultiChartsBarParser.Parse(content);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException($"'{fileName}' is not a MultiCharts bar file. {ex.Message}", ex);
        }

        if (bars.Count == 0)
        {
            throw new ArgumentException($"'{fileName}' has no bars. Use MultiCharts columns Date, Time, Open, High, Low, Close, Volume.");
        }

        return bars;
    }

    private static bool IsBarFile(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".csv", StringComparison.OrdinalIgnoreCase);
    }

    private static string Slug(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        var chars = name.Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-').ToArray();
        var slug = new string(chars).Trim('-');
        while (slug.Contains("--", StringComparison.Ordinal))
        {
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        }

        return slug.Length == 0 ? "bars" : slug;
    }
}
