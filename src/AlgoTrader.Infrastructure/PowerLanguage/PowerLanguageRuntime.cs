using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.PowerLanguage;
using AlgoTrader.Domain.Market;
using AlgoTrader.Domain.Trading;

namespace AlgoTrader.Infrastructure.PowerLanguage;

/// <summary>
/// Bar-close evaluator for a parsed PowerLanguage study. One instance is one backtest:
/// series values, once-flags, and the abort latch live here and implement <see cref="IStrategy"/>.
/// </summary>
public sealed class InterpretedPowerLanguageStrategy : StrategyBase
{
    private readonly ElProgram _program;
    private readonly ICustomFunctionRegistry _functions;
    private readonly IReadOnlyDictionary<string, double> _inputs;
    private readonly Dictionary<string, SeriesSlot> _slots = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _once = [];
    private readonly Dictionary<(int Stream, int Length, int Count), double> _atr = [];
    private IStrategyContext _context = null!;
    private int _shift;
    private int _stream = 1;
    private bool _aborted;

    internal InterpretedPowerLanguageStrategy(
        string name,
        ElProgram program,
        ICustomFunctionRegistry functions,
        IReadOnlyDictionary<string, double>? inputs = null)
    {
        Name = name;
        _program = program;
        _functions = functions;
        _inputs = inputs ?? new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
    }

    public override string Name { get; }

    public override string Description => "PowerLanguage study evaluated bar by bar.";

    public override IReadOnlyList<StrategyParameter> Parameters =>
        PowerLanguageInputs.Read(_program)
            .Select(input => _inputs.TryGetValue(input.Name, out var value) ? input with { Value = value } : input)
            .ToArray();

    public override int MaxBarsBack(int dataStream) => 0;

    public override void OnBarClose(IStrategyContext context)
    {
        if (_aborted)
        {
            return;
        }

        _context = context;
        _shift = 0;
        _stream = 1;
        try
        {
            Exec(_program.Statements);
        }
        finally
        {
            foreach (var slot in _slots.Values.Where(slot => !slot.IsArray))
            {
                slot.History.Add(slot.Current);
            }
        }
    }

    private void Exec(IReadOnlyList<ElStmt> statements)
    {
        foreach (var statement in statements)
        {
            if (_aborted)
            {
                return;
            }

            Exec(statement);
        }
    }

    private void Exec(ElStmt statement)
    {
        switch (statement)
        {
            case BlockStmt block:
                Exec(block.Body);
                break;
            case IfStmt ifStmt:
                if (Truth(Eval(ifStmt.Condition)))
                {
                    Exec(ifStmt.Then);
                }
                else if (ifStmt.Otherwise is not null)
                {
                    Exec(ifStmt.Otherwise);
                }

                break;
            case ForStmt loop:
                var start = Eval(loop.From);
                var end = Eval(loop.To);
                for (var value = start; value <= end + 1e-9; value++)
                {
                    GetSlot(loop.Name).Current = value;
                    Exec(loop.Body);
                    if (_aborted)
                    {
                        return;
                    }
                }

                break;
            case AssignStmt assign:
                var target = GetSlot(assign.Name);
                if (assign.Index is not null)
                {
                    target.Set((int)Eval(assign.Index), Eval(assign.Value));
                }
                else
                {
                    target.Current = Eval(assign.Value);
                }

                break;
            case VarDeclStmt decl:
                var slot = GetSlot(decl.Name);
                if (!slot.Declared)
                {
                    slot.Declared = true;
                    slot.IntrabarPersist = decl.IntrabarPersist;
                    slot.IsArray = decl.IsArray;
                    var initial = decl.IsInput && _inputs.TryGetValue(decl.Name, out var overridden)
                        ? overridden
                        : Eval(decl.Initial);
                    if (decl.IsArray)
                    {
                        var length = Math.Max(1, (int)Eval(decl.Length!));
                        slot.Cells = new double[length + 1];
                        Array.Fill(slot.Cells, initial);
                    }
                    else
                    {
                        slot.Initial = initial;
                        slot.Current = initial;
                    }
                }

                break;
            case OnceStmt once:
                if (_once.Add(once.Id))
                {
                    Exec(once.Body);
                }

                break;
            case AbortStmt:
                _aborted = true;
                break;
            case OrderStmt order:
                Place(order);
                break;
            case ElCallBridge bridge:
                Eval(bridge.Call);
                break;
        }
    }

    private void Place(OrderStmt order)
    {
        var quantity = order.Quantity is null ? 1 : Math.Max(1, (int)Math.Round(Eval(order.Quantity)));
        OrderRequest request;
        if (order.ThisBarOnClose)
        {
            request = OrderRequest.ThisBarOnClose();
        }
        else if (order.Trigger.Equals("stop", StringComparison.OrdinalIgnoreCase) && order.Price is not null)
        {
            var price = Eval(order.Price);
            if (!double.IsFinite(price))
            {
                return;
            }

            request = OrderRequest.NextBarStop(price);
        }
        else if (order.Trigger.Equals("limit", StringComparison.OrdinalIgnoreCase) && order.Price is not null)
        {
            var price = Eval(order.Price);
            if (!double.IsFinite(price))
            {
                return;
            }

            request = OrderRequest.NextBarLimit(price);
        }
        else
        {
            request = OrderRequest.NextBarMarket();
        }

        var signal = string.IsNullOrWhiteSpace(order.Signal) ? order.Action : order.Signal;
        switch (order.Action)
        {
            case "buy":
                _context.Buy(signal, quantity, request);
                break;
            case "sell":
                _context.Sell(signal, quantity, request);
                break;
            case "sellshort":
                _context.SellShort(signal, quantity, request);
                break;
            default:
                _context.BuyToCover(signal, quantity, request);
                break;
        }
    }

    private double Eval(ElExpr expr) => expr switch
    {
        NumExpr number => number.Value,
        NameExpr name => ReadName(name.Name),
        OfDataExpr ofData => WithStream(ofData.Stream, () => Eval(ofData.Target)),
        IndexExpr index => ReadIndexed(index),
        CallExpr call => Call(call),
        BinExpr bin => Binary(bin),
        UnaryExpr unary => unary.Op switch
        {
            "-" => -Eval(unary.Operand),
            "not" => Truth(Eval(unary.Operand)) ? 0 : 1,
            _ => Eval(unary.Operand),
        },
        CrossExpr cross => Cross(cross),
        _ => double.NaN,
    };

    private double ReadIndexed(IndexExpr index)
    {
        if (index.Target is NameExpr name && _slots.TryGetValue(name.Name, out var arraySlot) && arraySlot.IsArray)
        {
            return arraySlot.At((int)Eval(index.Index));
        }

        var saved = _shift;
        _shift += (int)Eval(index.Index);
        var value = Eval(index.Target);
        _shift = saved;
        return value;
    }

    private double ReadName(string name)
    {
        if (_slots.ContainsKey(name))
        {
            return GetSlot(name).Read(_shift);
        }

        return name.ToLowerInvariant() switch
        {
            "c" or "close" => Price(static bar => bar.Close),
            "o" or "open" => Price(static bar => bar.Open),
            "h" or "high" => Price(static bar => bar.High),
            "l" or "low" => Price(static bar => bar.Low),
            "v" or "volume" => Price(static bar => bar.Volume),
            "d" or "date" => ElDate(_shift),
            "t" or "time" => ElTime(_shift),
            "currentbar" or "barnumber" => _context.CurrentBar,
            "currentdate" => ToElDate(DateOnly.FromDateTime(DateTime.Today)),
            "marketposition" => _context.MarketPosition switch
            {
                PositionSide.Long => 1,
                PositionSide.Short => -1,
                _ => 0,
            },
            "entryprice" => _context.EntryPrice,
            "openpositionprofit" => _context.OpenPositionProfit,
            "barssinceentry" => 0,
            _ => GetSlot(name).Read(_shift),
        };
    }

    private double Call(CallExpr call)
    {
        var key = call.Name.ToLowerInvariant();
        switch (key)
        {
            case "setstoploss":
                var stopAmount = Eval(call.Args[0]);
                if (double.IsFinite(stopAmount) && stopAmount >= 0)
                {
                    _context.SetStopLoss(stopAmount);
                }

                return 0;
            case "setprofittarget":
                var targetAmount = Eval(call.Args[0]);
                if (double.IsFinite(targetAmount) && targetAmount >= 0)
                {
                    _context.SetProfitTarget(targetAmount);
                }

                return 0;
            case "average":
            case "sma":
                return Window(call.Args[0], (int)Eval(call.Args[1]), static values => values.Average());
            case "stddev":
                return Window(call.Args[0], (int)Eval(call.Args[1]), PopulationStdDev);
            case "highest":
                return Window(call.Args[0], (int)Eval(call.Args[1]), static values => values.Max());
            case "lowest":
                return Window(call.Args[0], (int)Eval(call.Args[1]), static values => values.Min());
            case "avgtruerange":
                return Atr(StreamOf(call.Args.Count > 1 ? call.Args[0] : new NameExpr("close")), (int)Eval(call.Args[0]));
            case "keltnerchannel":
                return Keltner(call);
            case "maxlist":
                return Finite(call.Args.Select(Eval)).DefaultIfEmpty(double.NaN).Max();
            case "minlist":
                return Finite(call.Args.Select(Eval)).DefaultIfEmpty(double.NaN).Min();
            case "iff":
                return Truth(Eval(call.Args[0])) ? Eval(call.Args[1]) : Eval(call.Args[2]);
            case "abs":
                return Math.Abs(Eval(call.Args[0]));
            case "mod":
                var divisor = Eval(call.Args[1]);
                return divisor == 0 ? double.NaN : Eval(call.Args[0]) % divisor;
            case "month":
                return Math.Abs((int)Eval(call.Args[0]) / 100 % 100);
            case "highd":
                return Safe(() => _context.HighD((int)Eval(call.Args[0])));
            case "lowd":
                return Safe(() => _context.LowD((int)Eval(call.Args[0])));
            case "closed":
                return Safe(() => _context.CloseD((int)Eval(call.Args[0])));
            case "exitstoday":
                return _context.ExitsToday();
            case "positionprofit":
                return _context.PositionProfit((int)Eval(call.Args[0]));
            case "openpositionprofit":
                return _context.OpenPositionProfit;
            default:
                if (_functions.TryGet(call.Name, out var function))
                {
                    try
                    {
                        return function(_context, call.Args.Select(Eval).ToArray());
                    }
                    catch (InvalidOperationException)
                    {
                        return double.NaN;
                    }
                }

                return double.NaN;
        }
    }

    private double Keltner(CallExpr call)
    {
        var length = (int)Eval(call.Args[1]);
        var multiple = Eval(call.Args[2]);
        var average = Window(call.Args[0], length, static values => values.Average());
        var atr = Atr(StreamOf(call.Args[0]), length);
        if (double.IsNaN(average) || double.IsNaN(atr))
        {
            return double.NaN;
        }

        return average + (multiple * atr);
    }

    private double Window(ElExpr series, int length, Func<double[], double> reduce)
    {
        if (length <= 0)
        {
            return double.NaN;
        }

        var values = new double[length];
        for (var back = 0; back < length; back++)
        {
            var saved = _shift;
            _shift += back;
            values[back] = Eval(series);
            _shift = saved;
            if (double.IsNaN(values[back]))
            {
                return double.NaN;
            }
        }

        return reduce(values);
    }

    private double Atr(int stream, int length)
    {
        if (length <= 0)
        {
            return double.NaN;
        }

        var bars = SafeBars(stream);
        var key = (stream, length, bars.Count);
        if (_atr.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (bars.Count < length)
        {
            return double.NaN;
        }

        double seed = 0;
        for (var i = 0; i < length; i++)
        {
            seed += TrueRange(bars, i);
        }

        var atr = seed / length;
        for (var i = length; i < bars.Count; i++)
        {
            atr = ((atr * (length - 1)) + TrueRange(bars, i)) / length;
        }

        _atr[key] = atr;
        return atr;
    }

    private static double TrueRange(IReadOnlyList<Bar> bars, int index)
    {
        var range = bars[index].High - bars[index].Low;
        if (index == 0)
        {
            return range;
        }

        var previous = bars[index - 1].Close;
        return Math.Max(range, Math.Max(Math.Abs(bars[index].High - previous), Math.Abs(bars[index].Low - previous)));
    }

    private static double PopulationStdDev(double[] values)
    {
        var mean = values.Average();
        var variance = values.Sum(value => (value - mean) * (value - mean)) / values.Length;
        return Math.Sqrt(variance);
    }

    private double Cross(CrossExpr cross)
    {
        var saved = _shift;
        _shift = saved + 1;
        var leftPrev = Eval(cross.Left);
        var rightPrev = Eval(cross.Right);
        _shift = saved;
        var left = Eval(cross.Left);
        var right = Eval(cross.Right);
        var over = leftPrev <= rightPrev && left > right;
        var below = leftPrev >= rightPrev && left < right;
        var hit = cross.Direction switch
        {
            1 => over,
            -1 => below,
            _ => over || below,
        };
        return hit ? 1 : 0;
    }

    private double Binary(BinExpr bin)
    {
        if (bin.Op.Equals("and", StringComparison.Ordinal))
        {
            return Truth(Eval(bin.Left)) && Truth(Eval(bin.Right)) ? 1 : 0;
        }

        if (bin.Op.Equals("or", StringComparison.Ordinal))
        {
            return Truth(Eval(bin.Left)) || Truth(Eval(bin.Right)) ? 1 : 0;
        }

        var left = Eval(bin.Left);
        var right = Eval(bin.Right);
        if (double.IsNaN(left) || double.IsNaN(right))
        {
            return bin.Op is "+" or "-" or "*" or "/" ? double.NaN : 0;
        }

        return bin.Op switch
        {
            "+" => left + right,
            "-" => left - right,
            "*" => left * right,
            "/" => right == 0 ? double.NaN : left / right,
            "=" => left == right ? 1 : 0,
            "<>" => left != right ? 1 : 0,
            "<" => left < right ? 1 : 0,
            ">" => left > right ? 1 : 0,
            "<=" => left <= right ? 1 : 0,
            ">=" => left >= right ? 1 : 0,
            _ => double.NaN,
        };
    }

    private double Price(Func<Bar, double> select)
    {
        try
        {
            return select(_context.Bar(_stream, _shift));
        }
        catch (InvalidOperationException)
        {
            return double.NaN;
        }
    }

    private double ElDate(int barsBack)
    {
        try
        {
            return ToElDate(_context.Bar(_stream, barsBack).CalendarDate);
        }
        catch (InvalidOperationException)
        {
            return double.NaN;
        }
    }

    private double ElTime(int barsBack)
    {
        try
        {
            var time = _context.Bar(_stream, barsBack).ClockTime;
            return (time.Hour * 100) + time.Minute;
        }
        catch (InvalidOperationException)
        {
            return double.NaN;
        }
    }

    private IReadOnlyList<Bar> SafeBars(int stream)
    {
        try
        {
            return _context.Bars(stream);
        }
        catch (KeyNotFoundException)
        {
            return [];
        }
    }

    private static int StreamOf(ElExpr expr) => expr is OfDataExpr ofData ? ofData.Stream : 1;

    private double WithStream(int stream, Func<double> read)
    {
        var saved = _stream;
        _stream = stream;
        var value = read();
        _stream = saved;
        return value;
    }

    private static double Safe(Func<double> read)
    {
        try
        {
            return read();
        }
        catch (InvalidOperationException)
        {
            return double.NaN;
        }
    }

    private static bool Truth(double value) => double.IsFinite(value) && value != 0;

    private static IEnumerable<double> Finite(IEnumerable<double> values) => values.Where(double.IsFinite);

    private static int ToElDate(DateOnly date) => ((date.Year - 1900) * 10000) + (date.Month * 100) + date.Day;

    private SeriesSlot GetSlot(string name)
    {
        if (!_slots.TryGetValue(name, out var slot))
        {
            slot = new SeriesSlot();
            _slots[name] = slot;
        }

        return slot;
    }

    private sealed class SeriesSlot
    {
        public double Current { get; set; }

        public double Initial { get; set; }

        public List<double> History { get; } = [];

        public bool Declared { get; set; }

        public bool IntrabarPersist { get; set; }

        public bool IsArray { get; set; }

        public double[] Cells { get; set; } = [];

        public double Read(int barsBack)
        {
            if (IsArray)
            {
                return At(barsBack);
            }

            if (barsBack <= 0)
            {
                return Current;
            }

            var index = History.Count - barsBack;
            return index >= 0 && index < History.Count ? History[index] : Initial;
        }

        public double At(int index)
        {
            if ((uint)index >= (uint)Cells.Length)
            {
                return double.NaN;
            }

            return Cells[index];
        }

        public void Set(int index, double value)
        {
            if ((uint)index < (uint)Cells.Length)
            {
                Cells[index] = value;
            }
        }
    }
}
