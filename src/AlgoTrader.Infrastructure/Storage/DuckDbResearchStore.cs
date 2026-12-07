using System.Globalization;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Optimization;
using AlgoTrader.Domain.Trading;
using DuckDB.NET.Data;

namespace AlgoTrader.Infrastructure.Storage;

/// <summary>
/// Streams optimization trials into a DuckDB table and writes the unified trade list as Parquet.
/// </summary>
public sealed class DuckDbResearchStore : IOptimizationResultWriter, ITradeListStore, IDisposable
{
    private readonly string _root;
    private readonly DuckDBConnection _connection;
    private readonly Lock _gate = new();
    private static readonly Lock SchemaGate = new();

    public DuckDbResearchStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
        // DuckDB catalog creates are not safe across two connections to one file.
        // SchemaGate keeps a shared path from overlapping CREATE TABLE. Tests also
        // pass a distinct root per host so the files never alias.
        lock (SchemaGate)
        {
            _connection = new DuckDBConnection($"DataSource={Path.Combine(_root, "research.duckdb")}");
            _connection.Open();
            CreateSchema();
        }
    }

    private void CreateSchema()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS trials (
                parameters VARCHAR,
                net_profit DOUBLE,
                max_drawdown DOUBLE,
                score DOUBLE,
                trade_count INTEGER
            );
            CREATE TABLE IF NOT EXISTS trades (
                strategy VARCHAR,
                trade_number INTEGER,
                side VARCHAR,
                entry_signal VARCHAR,
                exit_signal VARCHAR,
                entry_time VARCHAR,
                exit_time VARCHAR,
                entry_price DOUBLE,
                exit_price DOUBLE,
                quantity INTEGER,
                profit DOUBLE
            );
            """;
        command.ExecuteNonQuery();
    }

    public string Root => _root;

    public void Append(ResearchTrial trial)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "INSERT INTO trials VALUES (?, ?, ?, ?, ?)";
            command.Parameters.Add(new DuckDBParameter(ResearchTrials.Canonical(trial.Parameters)));
            command.Parameters.Add(new DuckDBParameter(trial.NetProfit));
            command.Parameters.Add(new DuckDBParameter(trial.MaxDrawdown));
            command.Parameters.Add(new DuckDBParameter(trial.Score));
            command.Parameters.Add(new DuckDBParameter(trial.TradeCount));
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<ResearchTrial> ReadAll()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT parameters, net_profit, max_drawdown, score, trade_count FROM trials ORDER BY score DESC";
            using var reader = command.ExecuteReader();
            var trials = new List<ResearchTrial>();
            while (reader.Read())
            {
                trials.Add(new ResearchTrial(
                    ResearchTrials.Parse(reader.GetString(0)),
                    reader.GetDouble(1),
                    reader.GetDouble(2),
                    reader.GetDouble(3),
                    reader.GetInt32(4)));
            }

            return trials;
        }
    }

    public void Write(string strategy, IReadOnlyList<TradeRecord> trades)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(strategy);
        ArgumentNullException.ThrowIfNull(trades);
        lock (_gate)
        {
            using var delete = _connection.CreateCommand();
            delete.CommandText = "DELETE FROM trades WHERE strategy = ?";
            delete.Parameters.Add(new DuckDBParameter(strategy));
            delete.ExecuteNonQuery();
            using var insert = _connection.CreateCommand();
            insert.CommandText = "INSERT INTO trades VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)";
            foreach (var trade in trades)
            {
                insert.Parameters.Clear();
                insert.Parameters.Add(new DuckDBParameter(strategy));
                insert.Parameters.Add(new DuckDBParameter(trade.TradeNumber));
                insert.Parameters.Add(new DuckDBParameter(trade.Side.ToString()));
                insert.Parameters.Add(new DuckDBParameter(trade.EntrySignal));
                insert.Parameters.Add(new DuckDBParameter(trade.ExitSignal));
                insert.Parameters.Add(new DuckDBParameter(trade.EntryTime.ToString("O", CultureInfo.InvariantCulture)));
                insert.Parameters.Add(new DuckDBParameter(trade.ExitTime.ToString("O", CultureInfo.InvariantCulture)));
                insert.Parameters.Add(new DuckDBParameter(trade.EntryPrice));
                insert.Parameters.Add(new DuckDBParameter(trade.ExitPrice));
                insert.Parameters.Add(new DuckDBParameter(trade.Quantity));
                insert.Parameters.Add(new DuckDBParameter(trade.Profit));
                insert.ExecuteNonQuery();
            }

            var path = Path.Combine(_root, "trades-" + Sanitize(strategy) + ".parquet");
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            using var copy = _connection.CreateCommand();
            var literal = path.Replace('\\', '/').Replace("'", "''", StringComparison.Ordinal);
            var strategyLiteral = strategy.Replace("'", "''", StringComparison.Ordinal);
            copy.CommandText = $"COPY (SELECT * FROM trades WHERE strategy = '{strategyLiteral}') TO '{literal}' (FORMAT PARQUET)";
            copy.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<StoredTrade> Read()
    {
        lock (_gate)
        {
            var files = Directory.GetFiles(_root, "trades-*.parquet");
            if (files.Length == 0)
            {
                return [];
            }

            var list = string.Join(", ", files.Select(file => "'" + file.Replace('\\', '/').Replace("'", "''", StringComparison.Ordinal) + "'"));
            using var command = _connection.CreateCommand();
            command.CommandText = $"""
                SELECT strategy, trade_number, side, entry_signal, exit_signal, entry_time, exit_time,
                       entry_price, exit_price, quantity, profit
                FROM read_parquet([{list}])
                ORDER BY exit_time, strategy
                """;
            using var reader = command.ExecuteReader();
            var trades = new List<StoredTrade>();
            while (reader.Read())
            {
                var side = Enum.Parse<PositionSide>(reader.GetString(2));
                var trade = new TradeRecord(
                    reader.GetInt32(1),
                    0,
                    0,
                    side,
                    reader.GetString(3),
                    reader.GetString(4),
                    DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture),
                    DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
                    reader.GetDouble(7),
                    reader.GetDouble(8),
                    reader.GetInt32(9),
                    reader.GetDouble(10),
                    0,
                    0,
                    0,
                    0);
                trades.Add(new StoredTrade(reader.GetString(0), trade));
            }

            return trades;
        }
    }

    public void Dispose() => _connection.Dispose();

    private static string Sanitize(string strategy)
    {
        var cleaned = strategy.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_').ToArray();
        return cleaned.Length == 0 ? "strategy" : new string(cleaned);
    }
}
