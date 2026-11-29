using System.Globalization;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;
using DuckDB.NET.Data;

namespace AlgoTrader.Infrastructure.Storage;

/// <summary>
/// Bar store keyed by symbol and timeframe, with one Parquet file per symbol, timeframe, and
/// calendar date. DuckDB writes and reads the files; the directory layout is the partition.
/// </summary>
public sealed class DuckDbParquetBarStore : IBarRepository
{
    private readonly string _root;
    private readonly Lock _gate = new();

    public DuckDbParquetBarStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public void Upsert(BarSeriesKey key, IReadOnlyList<Bar> bars)
    {
        ArgumentNullException.ThrowIfNull(bars);
        if (bars.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            Merge(key, bars);
        }
    }

    public void Replace(BarSeriesKey key, IReadOnlyList<Bar> bars)
    {
        ArgumentNullException.ThrowIfNull(bars);
        lock (_gate)
        {
            var dir = TimeframeDirectory(key);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }

            if (bars.Count > 0)
            {
                Merge(key, bars);
            }
        }
    }

    public IReadOnlyList<Bar> Get(BarSeriesKey key, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        lock (_gate)
        {
            var files = PartitionFiles(key, from, to);
            if (files.Count == 0)
            {
                return [];
            }

            return ReadFiles(files)
                .Where(bar => (from is null || bar.Timestamp >= from) && (to is null || bar.Timestamp <= to))
                .OrderBy(bar => bar.Timestamp)
                .ToArray();
        }
    }

    public IReadOnlyList<BarSeriesKey> List()
    {
        lock (_gate)
        {
            if (!Directory.Exists(_root))
            {
                return [];
            }

            var keys = new List<BarSeriesKey>();
            foreach (var symbolDir in Directory.EnumerateDirectories(_root))
            {
                var symbol = Uri.UnescapeDataString(Path.GetFileName(symbolDir));
                foreach (var timeframeDir in Directory.EnumerateDirectories(symbolDir))
                {
                    if (!Directory.EnumerateFiles(timeframeDir, "*.parquet").Any())
                    {
                        continue;
                    }

                    keys.Add(new BarSeriesKey(symbol, Uri.UnescapeDataString(Path.GetFileName(timeframeDir))));
                }
            }

            return keys.OrderBy(key => key.Symbol, StringComparer.Ordinal).ThenBy(key => key.Timeframe, StringComparer.Ordinal).ToArray();
        }
    }

    private void Merge(BarSeriesKey key, IReadOnlyList<Bar> bars)
    {
        foreach (var group in bars.GroupBy(bar => DateOnly.FromDateTime(bar.Timestamp.DateTime)))
        {
            var merged = ReadPartition(key, group.Key).ToDictionary(bar => bar.Timestamp);
            foreach (var bar in group)
            {
                merged[bar.Timestamp] = bar;
            }

            WritePartition(key, group.Key, merged.Values.OrderBy(bar => bar.Timestamp).ToArray());
        }
    }

    private IReadOnlyList<Bar> ReadPartition(BarSeriesKey key, DateOnly date)
    {
        var path = PartitionPath(key, date);
        return File.Exists(path) ? ReadFiles([path]) : [];
    }

    private void WritePartition(BarSeriesKey key, DateOnly date, IReadOnlyList<Bar> bars)
    {
        var path = PartitionPath(key, date);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        if (File.Exists(temp))
        {
            File.Delete(temp);
        }

        using (var connection = Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE bars (
                    timestamp VARCHAR,
                    open DOUBLE,
                    high DOUBLE,
                    low DOUBLE,
                    close DOUBLE,
                    volume DOUBLE
                );
                """;
            command.ExecuteNonQuery();
            command.CommandText = "INSERT INTO bars VALUES (?, ?, ?, ?, ?, ?)";
            foreach (var bar in bars)
            {
                command.Parameters.Clear();
                command.Parameters.Add(new DuckDBParameter(bar.Timestamp.ToString("O", CultureInfo.InvariantCulture)));
                command.Parameters.Add(new DuckDBParameter(bar.Open));
                command.Parameters.Add(new DuckDBParameter(bar.High));
                command.Parameters.Add(new DuckDBParameter(bar.Low));
                command.Parameters.Add(new DuckDBParameter(bar.Close));
                command.Parameters.Add(new DuckDBParameter(bar.Volume));
                command.ExecuteNonQuery();
            }

            var copyPath = temp.Replace('\\', '/').Replace("'", "''", StringComparison.Ordinal);
            command.Parameters.Clear();
            command.CommandText = $"COPY bars TO '{copyPath}' (FORMAT PARQUET)";
            command.ExecuteNonQuery();
        }

        File.Move(temp, path, overwrite: true);
    }

    private List<Bar> ReadFiles(IReadOnlyList<string> files)
    {
        var list = string.Join(", ", files.Select(file => "'" + file.Replace('\\', '/').Replace("'", "''", StringComparison.Ordinal) + "'"));
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT timestamp, open, high, low, close, volume
            FROM read_parquet([{list}])
            ORDER BY timestamp
            """;
        using var reader = command.ExecuteReader();
        var bars = new List<Bar>();
        while (reader.Read())
        {
            bars.Add(new Bar(
                DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture),
                reader.GetDouble(1),
                reader.GetDouble(2),
                reader.GetDouble(3),
                reader.GetDouble(4),
                reader.GetDouble(5)));
        }

        return bars;
    }

    private List<string> PartitionFiles(BarSeriesKey key, DateTimeOffset? from, DateTimeOffset? to)
    {
        var dir = TimeframeDirectory(key);
        if (!Directory.Exists(dir))
        {
            return [];
        }

        var files = new List<string>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.parquet"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (!DateOnly.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                continue;
            }

            if (from is not null && date < DateOnly.FromDateTime(from.Value.DateTime))
            {
                continue;
            }

            if (to is not null && date > DateOnly.FromDateTime(to.Value.DateTime))
            {
                continue;
            }

            files.Add(file);
        }

        return files;
    }

    private string PartitionPath(BarSeriesKey key, DateOnly date) =>
        Path.Combine(TimeframeDirectory(key), date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".parquet");

    private string TimeframeDirectory(BarSeriesKey key) =>
        Path.Combine(_root, Uri.EscapeDataString(key.Symbol), Uri.EscapeDataString(key.Timeframe));

    private static DuckDBConnection Open()
    {
        var connection = new DuckDBConnection("DataSource=:memory:");
        connection.Open();
        return connection;
    }
}
