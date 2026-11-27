namespace AlgoTrader.Infrastructure.PowerLanguage;

internal enum TokKind
{
    Eof,
    Ident,
    Number,
    String,
    Plus,
    Minus,
    Star,
    Slash,
    Eq,
    Ne,
    Lt,
    Gt,
    Le,
    Ge,
    LParen,
    RParen,
    LBracket,
    RBracket,
    Comma,
    Semicolon,
    Colon,
    And,
    Or,
    Not,
    If,
    Then,
    Else,
    Begin,
    End,
    For,
    To,
    Once,
    Abort,
    Buy,
    Sell,
    SellShort,
    BuyToCover,
    Next,
    Bar,
    At,
    Market,
    Stop,
    Limit,
    This,
    On,
    CloseKw,
    Contracts,
    Of,
    True,
    False,
}

internal readonly record struct Token(TokKind Kind, string Text, double Number, int Line)
{
    public static Token Eof { get; } = new(TokKind.Eof, string.Empty, 0, 0);
}

internal static class PowerLanguageLexer
{
    private static readonly Dictionary<string, TokKind> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["and"] = TokKind.And,
        ["or"] = TokKind.Or,
        ["not"] = TokKind.Not,
        ["if"] = TokKind.If,
        ["then"] = TokKind.Then,
        ["else"] = TokKind.Else,
        ["begin"] = TokKind.Begin,
        ["end"] = TokKind.End,
        ["for"] = TokKind.For,
        ["to"] = TokKind.To,
        ["once"] = TokKind.Once,
        ["abort"] = TokKind.Abort,
        ["buy"] = TokKind.Buy,
        ["sell"] = TokKind.Sell,
        ["sellshort"] = TokKind.SellShort,
        ["buytocover"] = TokKind.BuyToCover,
        ["next"] = TokKind.Next,
        ["bar"] = TokKind.Bar,
        ["at"] = TokKind.At,
        ["market"] = TokKind.Market,
        ["stop"] = TokKind.Stop,
        ["limit"] = TokKind.Limit,
        ["this"] = TokKind.This,
        ["on"] = TokKind.On,
        ["close"] = TokKind.CloseKw,
        ["contracts"] = TokKind.Contracts,
        ["contract"] = TokKind.Contracts,
        ["shares"] = TokKind.Contracts,
        ["share"] = TokKind.Contracts,
        ["of"] = TokKind.Of,
        ["true"] = TokKind.True,
        ["false"] = TokKind.False,
    };

    public static List<Token> Tokenize(string source)
    {
        var tokens = new List<Token>();
        var i = 0;
        var line = 1;
        while (i < source.Length)
        {
            var c = source[i];
            if (c is '\n')
            {
                line++;
                i++;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n')
                {
                    i++;
                }

                continue;
            }

            if (c == '{')
            {
                i++;
                while (i < source.Length && source[i] != '}')
                {
                    if (source[i] == '\n')
                    {
                        line++;
                    }

                    i++;
                }

                if (i < source.Length)
                {
                    i++;
                }

                continue;
            }

            if (c == '"')
            {
                var start = ++i;
                while (i < source.Length && source[i] != '"')
                {
                    i++;
                }

                tokens.Add(new Token(TokKind.String, source[start..i], 0, line));
                if (i < source.Length)
                {
                    i++;
                }

                continue;
            }

            if (char.IsDigit(c) || (c == '.' && i + 1 < source.Length && char.IsDigit(source[i + 1])))
            {
                var start = i;
                while (i < source.Length && (char.IsDigit(source[i]) || source[i] == '.'))
                {
                    i++;
                }

                var text = source[start..i];
                tokens.Add(new Token(TokKind.Number, text, double.Parse(text, System.Globalization.CultureInfo.InvariantCulture), line));
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_'))
                {
                    i++;
                }

                var text = source[start..i];
                var kind = Keywords.TryGetValue(text, out var keyword) ? keyword : TokKind.Ident;
                tokens.Add(new Token(kind, text, 0, line));
                continue;
            }

            if (c == '<' && i + 1 < source.Length && source[i + 1] == '>')
            {
                tokens.Add(new Token(TokKind.Ne, "<>", 0, line));
                i += 2;
                continue;
            }

            if (c == '<' && i + 1 < source.Length && source[i + 1] == '=')
            {
                tokens.Add(new Token(TokKind.Le, "<=", 0, line));
                i += 2;
                continue;
            }

            if (c == '>' && i + 1 < source.Length && source[i + 1] == '=')
            {
                tokens.Add(new Token(TokKind.Ge, ">=", 0, line));
                i += 2;
                continue;
            }

            tokens.Add(c switch
            {
                '+' => new Token(TokKind.Plus, "+", 0, line),
                '-' => new Token(TokKind.Minus, "-", 0, line),
                '*' => new Token(TokKind.Star, "*", 0, line),
                '/' => new Token(TokKind.Slash, "/", 0, line),
                '=' => new Token(TokKind.Eq, "=", 0, line),
                '<' => new Token(TokKind.Lt, "<", 0, line),
                '>' => new Token(TokKind.Gt, ">", 0, line),
                '(' => new Token(TokKind.LParen, "(", 0, line),
                ')' => new Token(TokKind.RParen, ")", 0, line),
                '[' => new Token(TokKind.LBracket, "[", 0, line),
                ']' => new Token(TokKind.RBracket, "]", 0, line),
                ',' => new Token(TokKind.Comma, ",", 0, line),
                ';' => new Token(TokKind.Semicolon, ";", 0, line),
                ':' => new Token(TokKind.Colon, ":", 0, line),
                _ => throw new PowerLanguageParseException($"Unexpected character '{c}' on line {line}."),
            });
            i++;
        }

        tokens.Add(Token.Eof);
        return tokens;
    }
}

internal sealed class PowerLanguageParseException : Exception
{
    public PowerLanguageParseException(string message) : base(message)
    {
    }
}
