using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.PowerLanguage;

internal static class PowerLanguageInputs
{
    public static IReadOnlyList<StrategyParameter> Read(ElProgram program)
    {
        var inputs = new List<StrategyParameter>();
        foreach (var statement in program.Statements)
        {
            Walk(statement, inputs);
        }

        return inputs;
    }

    private static void Walk(ElStmt statement, List<StrategyParameter> inputs)
    {
        switch (statement)
        {
            case BlockStmt block:
                foreach (var child in block.Body)
                {
                    Walk(child, inputs);
                }

                break;
            case VarDeclStmt decl when decl.IsInput && decl.Initial is NumExpr number:
                inputs.Add(new StrategyParameter(decl.Name, number.Value));
                break;
        }
    }
}
