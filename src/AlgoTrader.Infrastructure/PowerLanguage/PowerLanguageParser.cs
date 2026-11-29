namespace AlgoTrader.Infrastructure.PowerLanguage;

internal sealed class PowerLanguageParser
{
    private readonly List<Token> _tokens;
    private int _i;
    private int _onceId;

    public PowerLanguageParser(IReadOnlyList<Token> tokens)
    {
        _tokens = tokens.ToList();
    }

    public ElProgram Parse()
    {
        var body = new List<ElStmt>();
        while (!Check(TokKind.Eof))
        {
            SkipSeparators();
            if (Check(TokKind.Eof))
            {
                break;
            }

            body.Add(ParseStatement());
            SkipSeparators();
        }

        return new ElProgram(body);
    }

    private ElStmt ParseStatement()
    {
        SkipSeparators();
        if (Check(TokKind.Begin))
        {
            return ParseBlock();
        }

        if (Check(TokKind.If))
        {
            return ParseIf();
        }

        if (Check(TokKind.For))
        {
            return ParseFor();
        }

        if (Check(TokKind.Once))
        {
            Advance();
            return new OnceStmt(++_onceId, ParseStatement());
        }

        if (Check(TokKind.Abort))
        {
            Advance();
            return new AbortStmt();
        }

        if (Check(TokKind.Buy) || Check(TokKind.Sell) || Check(TokKind.SellShort) || Check(TokKind.BuyToCover))
        {
            return ParseOrder();
        }

        if (Check(TokKind.Ident) && IsDeclaration(Peek().Text))
        {
            return ParseDeclarations();
        }

        if (Check(TokKind.Ident) || Check(TokKind.CloseKw))
        {
            var name = Peek().Text;
            var checkpoint = _i;
            Advance();
            ElExpr? index = null;
            if (Check(TokKind.LBracket))
            {
                Advance();
                index = ParseExpression();
                Expect(TokKind.RBracket, "']'");
            }

            if (Check(TokKind.Eq) && index is null)
            {
                Advance();
                var value = ParseExpression();
                return new AssignStmt(name, null, value);
            }

            if (Check(TokKind.Eq) && index is not null)
            {
                Advance();
                return new AssignStmt(name, index, ParseExpression());
            }

            if (Check(TokKind.LParen))
            {
                _i = checkpoint;
                var call = ParseCall();
                return new ElCallBridge(call);
            }

            _i = checkpoint;
        }

        throw new PowerLanguageParseException($"Expected a statement on line {Peek().Line}, found '{Peek().Text}'.");
    }

    private ElStmt ParseDeclarations()
    {
        var keyword = Advance().Text;
        var isArray = keyword.StartsWith("array", StringComparison.OrdinalIgnoreCase);
        var isInput = keyword.Equals("input", StringComparison.OrdinalIgnoreCase) || keyword.Equals("inputs", StringComparison.OrdinalIgnoreCase);
        if (Check(TokKind.Colon))
        {
            Advance();
        }

        var persist = false;
        if (Check(TokKind.Ident) && Peek().Text.Equals("intrabarpersist", StringComparison.OrdinalIgnoreCase))
        {
            persist = true;
            Advance();
        }

        // Declarations are a comma-separated list. The caller stores them as a block.
        var decls = new List<ElStmt>();
        while (true)
        {
            var name = Expect(TokKind.Ident, "variable name").Text;
            ElExpr? length = null;
            if (isArray)
            {
                Expect(TokKind.LBracket, "'['");
                length = ParseExpression();
                Expect(TokKind.RBracket, "']'");
            }

            Expect(TokKind.LParen, "'('");
            var init = ParseExpression();
            Expect(TokKind.RParen, "')'");
            decls.Add(new VarDeclStmt(name, init, persist, isArray, length, isInput));
            if (Check(TokKind.Comma))
            {
                Advance();
                SkipSeparators();
                continue;
            }

            break;
        }

        return decls.Count == 1 ? decls[0] : new BlockStmt(decls);
    }

    private ElStmt ParseIf()
    {
        Expect(TokKind.If, "'if'");
        var condition = ParseExpression();
        if (Check(TokKind.Then))
        {
            Advance();
        }

        var then = ParseStatement();
        SkipSeparators();
        ElStmt? otherwise = null;
        if (Check(TokKind.Else))
        {
            Advance();
            otherwise = ParseStatement();
        }

        return new IfStmt(condition, then, otherwise);
    }

    private ElStmt ParseFor()
    {
        Expect(TokKind.For, "'for'");
        var name = Expect(TokKind.Ident, "loop variable").Text;
        Expect(TokKind.Eq, "'='");
        var from = ParseExpression();
        Expect(TokKind.To, "'to'");
        var to = ParseExpression();
        var body = ParseStatement();
        return new ForStmt(name, from, to, body);
    }

    private BlockStmt ParseBlock()
    {
        Expect(TokKind.Begin, "'begin'");
        var body = new List<ElStmt>();
        while (!Check(TokKind.End) && !Check(TokKind.Eof))
        {
            SkipSeparators();
            if (Check(TokKind.End) || Check(TokKind.Eof))
            {
                break;
            }

            body.Add(ParseStatement());
            SkipSeparators();
        }

        Expect(TokKind.End, "'end'");
        return new BlockStmt(body);
    }

    private OrderStmt ParseOrder()
    {
        var action = Advance().Kind switch
        {
            TokKind.Buy => "buy",
            TokKind.Sell => "sell",
            TokKind.SellShort => "sellshort",
            TokKind.BuyToCover => "buytocover",
            _ => "buy",
        };
        var signal = action;
        if (Check(TokKind.LParen))
        {
            Advance();
            signal = Peek().Kind switch
            {
                TokKind.String => Advance().Text,
                TokKind.Number => Advance().Text,
                TokKind.Ident => Advance().Text,
                _ => signal,
            };
            Expect(TokKind.RParen, "')'");
        }

        return ParseOrderRest(action, signal);
    }

    private OrderStmt ParseOrderRest(string action, string signal)
    {
        ElExpr? qty = null;
        if (!Check(TokKind.Next) && !Check(TokKind.This) && !Check(TokKind.Semicolon) && !Check(TokKind.End) && !Check(TokKind.Eof))
        {
            qty = ParseExpression();
            if (Check(TokKind.Contracts))
            {
                Advance();
            }
        }

        if (Check(TokKind.This))
        {
            Advance();
            Expect(TokKind.Bar, "'bar'");
            Expect(TokKind.On, "'on'");
            Expect(TokKind.CloseKw, "'close'");
            return new OrderStmt(action, signal, qty, true, "market", null);
        }

        if (Check(TokKind.Next))
        {
            Advance();
            Expect(TokKind.Bar, "'bar'");
        }

        if (Check(TokKind.At))
        {
            Advance();
            if (Check(TokKind.Market))
            {
                Advance();
                return new OrderStmt(action, signal, qty, false, "market", null);
            }

            var price = ParseExpression();
            var trigger = "stop";
            if (Check(TokKind.Stop) || Check(TokKind.Limit) || Check(TokKind.Market))
            {
                trigger = Advance().Text.ToLowerInvariant();
            }

            return new OrderStmt(action, signal, qty, false, trigger, price);
        }

        return new OrderStmt(action, signal, qty, false, "market", null);
    }

    private ElExpr ParseExpression() => ParseOr();

    private ElExpr ParseOr()
    {
        var left = ParseAnd();
        while (Check(TokKind.Or))
        {
            Advance();
            left = new BinExpr("or", left, ParseAnd());
        }

        return left;
    }

    private ElExpr ParseAnd()
    {
        var left = ParseNot();
        while (Check(TokKind.And))
        {
            Advance();
            left = new BinExpr("and", left, ParseNot());
        }

        return left;
    }

    private ElExpr ParseNot()
    {
        if (Check(TokKind.Not))
        {
            Advance();
            return new UnaryExpr("not", ParseNot());
        }

        return ParseCompare();
    }

    private ElExpr ParseCompare()
    {
        var left = ParseAdd();
        if (Check(TokKind.Eq) || Check(TokKind.Ne) || Check(TokKind.Lt) || Check(TokKind.Gt) || Check(TokKind.Le) || Check(TokKind.Ge))
        {
            var op = Advance().Text;
            return new BinExpr(op, left, ParseAdd());
        }

        if (Check(TokKind.Ident) && IsCrossWord(Peek().Text))
        {
            Advance();
            var direction = 0;
            if (Check(TokKind.Ident) && IsDirectionWord(Peek().Text))
            {
                direction = Peek().Text.Equals("below", StringComparison.OrdinalIgnoreCase) ? -1 : 1;
                Advance();
            }

            return new CrossExpr(left, ParseAdd(), direction);
        }

        return left;
    }

    private ElExpr ParseAdd()
    {
        var left = ParseMul();
        while (Check(TokKind.Plus) || Check(TokKind.Minus))
        {
            var op = Advance().Text;
            left = new BinExpr(op, left, ParseMul());
        }

        return left;
    }

    private ElExpr ParseMul()
    {
        var left = ParseUnary();
        while (Check(TokKind.Star) || Check(TokKind.Slash))
        {
            var op = Advance().Text;
            left = new BinExpr(op, left, ParseUnary());
        }

        return left;
    }

    private ElExpr ParseUnary()
    {
        if (Check(TokKind.Minus))
        {
            Advance();
            return new UnaryExpr("-", ParseUnary());
        }

        if (Check(TokKind.Plus))
        {
            Advance();
            return ParseUnary();
        }

        return ParsePrimary();
    }

    private ElExpr ParsePrimary()
    {
        if (Check(TokKind.Number))
        {
            return new NumExpr(Advance().Number);
        }

        if (Check(TokKind.True))
        {
            Advance();
            return new NumExpr(1);
        }

        if (Check(TokKind.False))
        {
            Advance();
            return new NumExpr(0);
        }

        if (Check(TokKind.String))
        {
            return new NameExpr(Advance().Text);
        }

        if (Check(TokKind.LParen))
        {
            Advance();
            var inner = ParseExpression();
            Expect(TokKind.RParen, "')'");
            return MaybeOfData(inner);
        }

        if (Check(TokKind.Ident) || Check(TokKind.CloseKw))
        {
            var name = Advance().Text;
            if (Check(TokKind.LParen))
            {
                return MaybeOfData(FinishCall(name));
            }

            ElExpr expr = new NameExpr(name);
            if (Check(TokKind.LBracket))
            {
                Advance();
                var index = ParseExpression();
                Expect(TokKind.RBracket, "']'");
                expr = new IndexExpr(expr, index);
            }

            return MaybeOfData(expr);
        }

        throw new PowerLanguageParseException($"Expected an expression on line {Peek().Line}, found '{Peek().Text}'.");
    }

    private CallExpr ParseCall()
    {
        var name = Expect(Check(TokKind.CloseKw) ? TokKind.CloseKw : TokKind.Ident, "function name").Text;
        return FinishCall(name);
    }

    private CallExpr FinishCall(string name)
    {
        Expect(TokKind.LParen, "'('");
        var args = new List<ElExpr>();
        if (!Check(TokKind.RParen))
        {
            args.Add(ParseExpression());
            while (Check(TokKind.Comma))
            {
                Advance();
                args.Add(ParseExpression());
            }
        }

        Expect(TokKind.RParen, "')'");
        return new CallExpr(name, args);
    }

    private ElExpr MaybeOfData(ElExpr expr)
    {
        if (!Check(TokKind.Of))
        {
            return expr;
        }

        Advance();
        var data = Expect(TokKind.Ident, "'dataN'").Text;
        if (!data.StartsWith("data", StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(data[4..], out var stream))
        {
            throw new PowerLanguageParseException($"Expected data1..dataN, found '{data}'.");
        }

        return new OfDataExpr(expr, stream);
    }

    private static bool IsDeclaration(string text) =>
        text.Equals("vars", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("var", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("inputs", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("input", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("array", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("arrays", StringComparison.OrdinalIgnoreCase);

    private static bool IsCrossWord(string text) =>
        text.Equals("cross", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("crosses", StringComparison.OrdinalIgnoreCase);

    private static bool IsDirectionWord(string text) =>
        text.Equals("over", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("above", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("below", StringComparison.OrdinalIgnoreCase);

    private void SkipSeparators()
    {
        while (Check(TokKind.Semicolon))
        {
            Advance();
        }
    }

    private bool Check(TokKind kind) => Peek().Kind == kind;

    private Token Peek() => _i < _tokens.Count ? _tokens[_i] : Token.Eof;

    private Token Advance() => _tokens[_i++];

    private Token Expect(TokKind kind, string description)
    {
        if (!Check(kind))
        {
            throw new PowerLanguageParseException($"Expected {description} on line {Peek().Line}, found '{Peek().Text}'.");
        }

        return Advance();
    }
}

/// <summary>Statement wrapper so a bare function call can live in the statement list.</summary>
internal sealed class ElCallBridge(CallExpr call) : ElStmt
{
    public CallExpr Call { get; } = call;
}
