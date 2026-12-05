using AlgoTrader.Application.Abstractions;
using PL2CS.Core;
using PlBlockStmt = PL2CS.Core.BlockStmt;
using PlBoolExpr = PL2CS.Core.BoolExpr;
using PlExpr = PL2CS.Core.Expr;
using PlForStmt = PL2CS.Core.ForStmt;
using PlIfStmt = PL2CS.Core.IfStmt;
using PlNumberExpr = PL2CS.Core.NumberExpr;
using PlOnceStmt = PL2CS.Core.OnceStmt;
using PlStmt = PL2CS.Core.Stmt;
using PlUnaryExpr = PL2CS.Core.UnaryExpr;
using PlVarDeclStmt = PL2CS.Core.VarDeclStmt;

namespace AlgoTrader.Infrastructure.PowerLanguage;

/// <summary>Reads <c>input:</c> / <c>inputs:</c> defaults from a study the PL2CS parser accepts.</summary>
internal static class Pl2csInputReader
{
    public static IReadOnlyList<StrategyParameter> Read(string source)
    {
        var diagnostics = new DiagnosticBag();
        var program = new Parser(new Lexer(source, diagnostics).Lex(), diagnostics).ParseProgram();
        var inputs = new List<StrategyParameter>();
        foreach (var statement in program.Body)
        {
            Walk(statement, inputs);
        }

        return inputs;
    }

    private static void Walk(PlStmt statement, List<StrategyParameter> inputs)
    {
        switch (statement)
        {
            case PlVarDeclStmt decl when decl.Section.StartsWith("input", StringComparison.OrdinalIgnoreCase):
                foreach (var variable in decl.Decls)
                {
                    inputs.Add(new StrategyParameter(variable.Name, Const(variable.Init)));
                }

                break;
            case PlBlockStmt block:
                foreach (var child in block.Body)
                {
                    Walk(child, inputs);
                }

                break;
            case PlIfStmt ifStmt:
                Walk(ifStmt.Then, inputs);
                if (ifStmt.Else is not null)
                {
                    Walk(ifStmt.Else, inputs);
                }

                break;
            case PlForStmt loop:
                Walk(loop.Body, inputs);
                break;
            case PlOnceStmt once:
                Walk(once.Body, inputs);
                break;
        }
    }

    private static double Const(PlExpr? expression) => expression switch
    {
        PlNumberExpr number => number.Value,
        PlBoolExpr boolean => boolean.Value ? 1d : 0d,
        PlUnaryExpr { Op: "-", Inner: PlNumberExpr number } => -number.Value,
        _ => 0d,
    };
}
