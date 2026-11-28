namespace AlgoTrader.Infrastructure.PowerLanguage;

internal abstract class ElExpr;

internal sealed class NumExpr(double value) : ElExpr
{
    public double Value { get; } = value;
}

internal sealed class NameExpr(string name) : ElExpr
{
    public string Name { get; } = name;
}

internal sealed class IndexExpr(ElExpr target, ElExpr index) : ElExpr
{
    public ElExpr Target { get; } = target;
    public ElExpr Index { get; } = index;
}

internal sealed class OfDataExpr(ElExpr target, int stream) : ElExpr
{
    public ElExpr Target { get; } = target;
    public int Stream { get; } = stream;
}

internal sealed class CallExpr(string name, IReadOnlyList<ElExpr> args) : ElExpr
{
    public string Name { get; } = name;
    public IReadOnlyList<ElExpr> Args { get; } = args;
}

internal sealed class BinExpr(string op, ElExpr left, ElExpr right) : ElExpr
{
    public string Op { get; } = op;
    public ElExpr Left { get; } = left;
    public ElExpr Right { get; } = right;
}

internal sealed class UnaryExpr(string op, ElExpr operand) : ElExpr
{
    public string Op { get; } = op;
    public ElExpr Operand { get; } = operand;
}

/// <summary>Direction: 1 crosses over, -1 crosses below, 0 crosses either way.</summary>
internal sealed class CrossExpr(ElExpr left, ElExpr right, int direction) : ElExpr
{
    public ElExpr Left { get; } = left;
    public ElExpr Right { get; } = right;
    public int Direction { get; } = direction;
}

internal abstract class ElStmt;

internal sealed class BlockStmt(IReadOnlyList<ElStmt> body) : ElStmt
{
    public IReadOnlyList<ElStmt> Body { get; } = body;
}

internal sealed class IfStmt(ElExpr condition, ElStmt then, ElStmt? otherwise) : ElStmt
{
    public ElExpr Condition { get; } = condition;
    public ElStmt Then { get; } = then;
    public ElStmt? Otherwise { get; } = otherwise;
}

internal sealed class ForStmt(string name, ElExpr from, ElExpr to, ElStmt body) : ElStmt
{
    public string Name { get; } = name;
    public ElExpr From { get; } = from;
    public ElExpr To { get; } = to;
    public ElStmt Body { get; } = body;
}

internal sealed class AssignStmt(string name, ElExpr? index, ElExpr value) : ElStmt
{
    public string Name { get; } = name;
    public ElExpr? Index { get; } = index;
    public ElExpr Value { get; } = value;
}

internal sealed class VarDeclStmt(string name, ElExpr initial, bool intrabarPersist, bool isArray, ElExpr? length, bool isInput = false) : ElStmt
{
    public string Name { get; } = name;
    public ElExpr Initial { get; } = initial;
    public bool IntrabarPersist { get; } = intrabarPersist;
    public bool IsArray { get; } = isArray;
    public ElExpr? Length { get; } = length;
    public bool IsInput { get; } = isInput;
}

internal sealed class OnceStmt(int id, ElStmt body) : ElStmt
{
    public int Id { get; } = id;
    public ElStmt Body { get; } = body;
}

internal sealed class AbortStmt : ElStmt;

internal sealed class OrderStmt(string action, string signal, ElExpr? quantity, bool thisBarOnClose, string trigger, ElExpr? price) : ElStmt
{
    public string Action { get; } = action;
    public string Signal { get; } = signal;
    public ElExpr? Quantity { get; } = quantity;
    public bool ThisBarOnClose { get; } = thisBarOnClose;
    public string Trigger { get; } = trigger;
    public ElExpr? Price { get; } = price;
}

internal sealed class ElProgram(IReadOnlyList<ElStmt> statements)
{
    public IReadOnlyList<ElStmt> Statements { get; } = statements;
}
