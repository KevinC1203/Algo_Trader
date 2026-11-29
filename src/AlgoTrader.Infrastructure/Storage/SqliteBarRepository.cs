using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Market;
using Microsoft.Data.Sqlite;

namespace AlgoTrader.Infrastructure.Storage;

/// <summary>Local bar store. The primary key is symbol + timeframe + bar timestamp.</summary>
public sealed class SqliteBarRepository : IBarRepository, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Lock _gate = new();

    public SqliteBarRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connection = new SqliteConnection($"Data Source={databasePath}");
        _connection.Open();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS bars (
                symbol TEXT NOT NULL,
                timeframe TEXT NOT NULL,
                timestamp TEXT NOT NULL,
                open REAL NOT NULL,
                high REAL NOT NULL,
                low REAL NOT NULL,
                close REAL NOT NULL,
                volume REAL NOT NULL,
                PRIMARY KEY (symbol, timeframe, timestamp)
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public void Upsert(BarSeriesKey key, IReadOnlyList<Bar> bars) => Write(key, bars, replace: false);

    public void Replace(BarSeriesKey key, IReadOnlyList<Bar> bars) => Write(key, bars, replace: true);

    public IReadOnlyList<Bar> Get(BarSeriesKey key, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT timestamp, open, high, low, close, volume
                FROM bars
                WHERE symbol = $symbol AND timeframe = $timeframe
                  AND ($from IS NULL OR timestamp >= $from)
                  AND ($to IS NULL OR timestamp <= $to)
                ORDER BY timestamp;
                """;
            cmd.Parameters.AddWithValue("$symbol", key.Symbol);
            cmd.Parameters.AddWithValue("$timeframe", key.Timeframe);
            cmd.Parameters.AddWithValue("$from", from is null ? DBNull.Value : from.Value.ToString("O"));
            cmd.Parameters.AddWithValue("$to", to is null ? DBNull.Value : to.Value.ToString("O"));
            using var reader = cmd.ExecuteReader();
            var bars = new List<Bar>();
            while (reader.Read())
            {
                bars.Add(new Bar(
                    DateTimeOffset.Parse(reader.GetString(0)),
                    reader.GetDouble(1),
                    reader.GetDouble(2),
                    reader.GetDouble(3),
                    reader.GetDouble(4),
                    reader.GetDouble(5)));
            }

            return bars;
        }
    }

    public IReadOnlyList<BarSeriesKey> List()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT symbol, timeframe FROM bars ORDER BY symbol, timeframe;";
            using var reader = cmd.ExecuteReader();
            var keys = new List<BarSeriesKey>();
            while (reader.Read())
            {
                keys.Add(new BarSeriesKey(reader.GetString(0), reader.GetString(1)));
            }

            return keys;
        }
    }

    public void Dispose() => _connection.Dispose();

    private void Write(BarSeriesKey key, IReadOnlyList<Bar> bars, bool replace)
    {
        ArgumentNullException.ThrowIfNull(bars);
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            if (replace)
            {
                using var delete = _connection.CreateCommand();
                delete.Transaction = tx;
                delete.CommandText = "DELETE FROM bars WHERE symbol = $symbol AND timeframe = $timeframe;";
                delete.Parameters.AddWithValue("$symbol", key.Symbol);
                delete.Parameters.AddWithValue("$timeframe", key.Timeframe);
                delete.ExecuteNonQuery();
            }

            using var insert = _connection.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = """
                INSERT INTO bars (symbol, timeframe, timestamp, open, high, low, close, volume)
                VALUES ($symbol, $timeframe, $timestamp, $open, $high, $low, $close, $volume)
                ON CONFLICT(symbol, timeframe, timestamp) DO UPDATE SET
                    open = excluded.open,
                    high = excluded.high,
                    low = excluded.low,
                    close = excluded.close,
                    volume = excluded.volume;
                """;
            var symbol = insert.Parameters.Add("$symbol", SqliteType.Text);
            var timeframe = insert.Parameters.Add("$timeframe", SqliteType.Text);
            var timestamp = insert.Parameters.Add("$timestamp", SqliteType.Text);
            var open = insert.Parameters.Add("$open", SqliteType.Real);
            var high = insert.Parameters.Add("$high", SqliteType.Real);
            var low = insert.Parameters.Add("$low", SqliteType.Real);
            var close = insert.Parameters.Add("$close", SqliteType.Real);
            var volume = insert.Parameters.Add("$volume", SqliteType.Real);
            symbol.Value = key.Symbol;
            timeframe.Value = key.Timeframe;
            foreach (var bar in bars)
            {
                timestamp.Value = bar.Timestamp.ToString("O");
                open.Value = bar.Open;
                high.Value = bar.High;
                low.Value = bar.Low;
                close.Value = bar.Close;
                volume.Value = bar.Volume;
                insert.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }
}

public sealed class SqliteTickRecorder : ITickRecorder, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Lock _gate = new();

    public SqliteTickRecorder(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connection = new SqliteConnection($"Data Source={databasePath}");
        _connection.Open();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS ticks (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                symbol TEXT NOT NULL,
                timestamp TEXT NOT NULL,
                price REAL NOT NULL,
                size REAL NOT NULL,
                bid REAL NULL,
                ask REAL NULL,
                serial INTEGER NULL
            );
            CREATE INDEX IF NOT EXISTS ix_ticks_symbol_time ON ticks(symbol, timestamp);
            """;
        cmd.ExecuteNonQuery();
        EnsureSerialColumn();
    }

    public void Record(Tick tick)
    {
        ArgumentNullException.ThrowIfNull(tick);
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO ticks (symbol, timestamp, price, size, bid, ask, serial)
                VALUES ($symbol, $timestamp, $price, $size, $bid, $ask, $serial);
                """;
            cmd.Parameters.AddWithValue("$symbol", tick.Symbol);
            cmd.Parameters.AddWithValue("$timestamp", tick.Timestamp.ToString("O"));
            cmd.Parameters.AddWithValue("$price", tick.Price);
            cmd.Parameters.AddWithValue("$size", tick.Size);
            cmd.Parameters.AddWithValue("$bid", tick.Bid is null ? DBNull.Value : tick.Bid.Value);
            cmd.Parameters.AddWithValue("$ask", tick.Ask is null ? DBNull.Value : tick.Ask.Value);
            cmd.Parameters.AddWithValue("$serial", tick.Serial is null ? DBNull.Value : tick.Serial.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public bool HasSerial(string symbol, long serial)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM ticks WHERE symbol = $symbol AND serial = $serial LIMIT 1;";
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$serial", serial);
            return cmd.ExecuteScalar() is not null;
        }
    }

    public IReadOnlyList<Tick> Query(string symbol, DateTimeOffset from, DateTimeOffset to)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT timestamp, symbol, price, size, bid, ask, serial
                FROM ticks
                WHERE symbol = $symbol AND timestamp >= $from AND timestamp <= $to
                ORDER BY timestamp, id;
                """;
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$from", from.ToString("O"));
            cmd.Parameters.AddWithValue("$to", to.ToString("O"));
            using var reader = cmd.ExecuteReader();
            var ticks = new List<Tick>();
            while (reader.Read())
            {
                ticks.Add(new Tick(
                    DateTimeOffset.Parse(reader.GetString(0)),
                    reader.GetString(1),
                    reader.GetDouble(2),
                    reader.GetDouble(3),
                    reader.IsDBNull(4) ? null : reader.GetDouble(4),
                    reader.IsDBNull(5) ? null : reader.GetDouble(5),
                    reader.IsDBNull(6) ? null : reader.GetInt64(6)));
            }

            return ticks;
        }
    }

    public void Dispose() => _connection.Dispose();

    private void EnsureSerialColumn()
    {
        using var info = _connection.CreateCommand();
        info.CommandText = "PRAGMA table_info(ticks);";
        var hasSerial = false;
        using (var reader = info.ExecuteReader())
        {
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "serial", StringComparison.OrdinalIgnoreCase))
                {
                    hasSerial = true;
                }
            }
        }

        if (!hasSerial)
        {
            using var alter = _connection.CreateCommand();
            alter.CommandText = "ALTER TABLE ticks ADD COLUMN serial INTEGER NULL;";
            alter.ExecuteNonQuery();
        }

        using var index = _connection.CreateCommand();
        index.CommandText = """
            CREATE UNIQUE INDEX IF NOT EXISTS ix_ticks_symbol_serial
            ON ticks(symbol, serial) WHERE serial IS NOT NULL;
            """;
        index.ExecuteNonQuery();
    }
}

/// <summary>Loads a MultiCharts ASCII bar file into an <see cref="IBarRepository"/>.</summary>
public sealed class MultiChartsCsvImporter
{
    public int Import(IBarRepository repository, BarSeriesKey key, string text)
    {
        var bars = MultiChartsBarParser.Parse(text);
        repository.Upsert(key, bars);
        return bars.Count;
    }
}
