using System.Diagnostics;
using System.Globalization;
using System.Text;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Domain.Backtest;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Infrastructure.PineScript;

/// <summary>
/// Pine study. Bar close still runs the IR subset so paper trading can submit orders.
/// A full report runs <c>pine2py backtest</c> when the CLI is installed.
/// Live replay of the shared v1 contract is <c>pine2py live-replay</c>. This process does not send those intents to Fubon.
/// </summary>
public sealed class Pine2PyHostedStrategy : StrategyBase
{
    private readonly string _source;
    private readonly Pine2PyOptions _options;
    private readonly PineIrStrategy _ir;

    public Pine2PyHostedStrategy(string name, string source, Pine2PyOptions options, string irJson)
    {
        Name = name;
        _source = source;
        _options = options;
        _ir = new PineIrStrategy(name, System.Text.Json.JsonDocument.Parse(irJson).RootElement.Clone());
    }

    public override string Name { get; }

    public override string Description => "Pine Script strategy. Reports come from pine2py when the CLI is installed.";

    public override int MaxBarsBack(int dataStream) => _ir.MaxBarsBack(dataStream);

    public override void OnInit(IStrategyContext context) => _ir.OnInit(context);

    public override void OnBarClose(IStrategyContext context) => _ir.OnBarClose(context);

    public override void OnTick(IStrategyContext context, Tick tick) => _ir.OnTick(context, tick);

    internal bool TryRun(MultiDataSeries data, BacktestConfig config, out BacktestReport report)
    {
        report = null!;
        if (!Pine2PyCli.IsAvailable(_options))
        {
            return false;
        }

        var directory = Path.Combine(Path.GetTempPath(), "algotrader-pine-bt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var sourcePath = Path.Combine(directory, "strategy.pine");
            var dataPath = Path.Combine(directory, "bars.csv");
            var tradesPath = Path.Combine(directory, "trades.csv");
            File.WriteAllText(sourcePath, _source);
            File.WriteAllText(dataPath, BarsCsv(data.Primary.Bars));
            var args = new List<string>
            {
                "backtest", sourcePath,
                "--data", dataPath,
                "--trades", tradesPath,
                "--format", "flat",
                "--symbol", data.Primary.Instrument.Symbol,
                "--timezone", "Asia/Taipei",
                "--mintick", data.Primary.Instrument.TickSize.ToString(CultureInfo.InvariantCulture),
                "--timeframe", Math.Max(1, data.Primary.Timeframe.Interval).ToString(CultureInfo.InvariantCulture),
            };
            var (code, _, error) = Pine2PyCli.Run(_options, args);
            if (code != 0 || !File.Exists(tradesPath))
            {
                return false;
            }

            _ = error;
            report = Map(Name, config, data.Primary.Bars, File.ReadAllLines(tradesPath));
            return true;
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    internal static string BarsCsv(IReadOnlyList<Bar> bars)
    {
        var builder = new StringBuilder("time,open,high,low,close,volume\n");
        foreach (var bar in bars)
        {
            builder.Append(bar.Timestamp.ToString("O", CultureInfo.InvariantCulture)).Append(',')
                .Append(bar.Open.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(bar.High.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(bar.Low.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(bar.Close.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(bar.Volume.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        return builder.ToString();
    }

    private static BacktestReport Map(string name, BacktestConfig config, IReadOnlyList<Bar> bars, string[] lines)
    {
        var trades = new List<TradeRecord>();
        var signals = new List<StrategySignal>();
        var cumulative = 0d;
        if (lines.Length > 1)
        {
            var header = lines[0].Split(',');
            int Col(string column) => Array.FindIndex(header, item => item.Equals(column, StringComparison.OrdinalIgnoreCase));
            var number = Col("trade_no");
            var direction = Col("direction");
            var entrySignal = Col("entry_signal");
            var entryTime = Col("entry_time_utc");
            var entryPrice = Col("entry_price");
            var exitSignal = Col("exit_signal");
            var exitTime = Col("exit_time_utc");
            var exitPrice = Col("exit_price");
            var qty = Col("qty");
            var profit = Col("net_pnl");
            for (var i = 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i]))
                {
                    continue;
                }

                var cell = lines[i].Split(',');
                string At(int index) => index >= 0 && index < cell.Length ? cell[index] : "";
                var side = At(direction).Contains("short", StringComparison.OrdinalIgnoreCase) ? PositionSide.Short : PositionSide.Long;
                var entry = DateTime.Parse(At(entryTime), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                var exit = DateTime.Parse(At(exitTime), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                var entryPx = double.Parse(At(entryPrice), CultureInfo.InvariantCulture);
                var exitPx = double.Parse(At(exitPrice), CultureInfo.InvariantCulture);
                var quantity = Math.Max(1, (int)Math.Round(double.Parse(At(qty), CultureInfo.InvariantCulture)));
                var net = double.Parse(At(profit), CultureInfo.InvariantCulture);
                cumulative += net;
                var tradeNumber = int.TryParse(At(number), out var parsed) ? parsed : trades.Count + 1;
                trades.Add(new TradeRecord(
                    tradeNumber,
                    tradeNumber * 2 - 1,
                    tradeNumber * 2,
                    side,
                    At(entrySignal),
                    At(exitSignal),
                    entry,
                    exit,
                    entryPx,
                    exitPx,
                    quantity,
                    net,
                    0,
                    cumulative,
                    0,
                    0));
                signals.Add(new StrategySignal(At(entrySignal), SignalMarkerKind.Entry, side, entry, entryPx, 0));
                signals.Add(new StrategySignal(At(exitSignal), SignalMarkerKind.Exit, side, exit, exitPx, 0));
            }
        }

        var grossProfit = trades.Where(trade => trade.Profit > 0).Sum(trade => trade.Profit);
        var grossLoss = trades.Where(trade => trade.Profit < 0).Sum(trade => -trade.Profit);
        var netProfit = trades.Sum(trade => trade.Profit);
        var equity = new List<EquityPoint>();
        if (bars.Count > 0)
        {
            equity.Add(new EquityPoint(bars[0].Timestamp, config.InitialCapital));
        }

        var running = config.InitialCapital;
        foreach (var trade in trades)
        {
            running += trade.Profit;
            equity.Add(new EquityPoint(trade.ExitTime, running));
        }

        return new BacktestReport(
            name,
            config,
            trades,
            signals,
            [],
            [],
            equity,
            netProfit,
            grossProfit,
            grossLoss,
            0,
            config.InitialCapital + netProfit,
            trades.Count(trade => trade.Profit > 0),
            trades.Count(trade => trade.Profit < 0));
    }
}

internal static class Pine2PyCli
{
    public static bool IsAvailable(Pine2PyOptions options)
    {
        try
        {
            var (code, _, _) = Run(options, ["--version"]);
            return code == 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            return false;
        }
    }

    public static (int Code, string Output, string Error) Run(Pine2PyOptions options, IReadOnlyList<string> arguments)
    {
        var failures = new List<string>();
        foreach (var command in Candidates(options))
        {
            try
            {
                return Start(command, arguments);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or FileNotFoundException)
            {
                failures.Add(ex.Message);
            }
        }

        throw new FileNotFoundException(failures.Count == 0 ? "Pine2Py:Command is empty." : string.Join("; ", failures));
    }

    private static IEnumerable<string[]> Candidates(Pine2PyOptions options)
    {
        var configured = options.Command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (configured.Length > 0)
        {
            yield return configured;
        }

        yield return ["python3", "-m", "pine2py"];
        yield return ["python", "-m", "pine2py"];
    }

    private static (int Code, string Output, string Error) Start(string[] command, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo
        {
            FileName = command[0],
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (var part in command.Skip(1).Concat(arguments))
        {
            start.ArgumentList.Add(part);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start '{command[0]}'.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }
}
