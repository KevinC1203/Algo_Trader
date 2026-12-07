using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Application.Execution;

public static class LiveStrategySettingsValidator
{
    public static IReadOnlyList<SettingsIssue> Validate(LiveStrategySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var issues = new List<SettingsIssue>();
        if (string.IsNullOrWhiteSpace(settings.StrategyId))
        {
            issues.Add(new SettingsIssue("strategy", "需要策略。"));
        }

        if (string.IsNullOrWhiteSpace(settings.Symbol) || settings.Symbol.Length > 32)
        {
            issues.Add(new SettingsIssue("symbol", "商品代碼需為 1 到 32 個字。"));
        }

        if (settings.Trigger is not ("tick" or "bar"))
        {
            issues.Add(new SettingsIssue("trigger", "觸發只能是逐筆或收棒。"));
        }

        if (settings.Mode is not ("paper" or "replay" or "live"))
        {
            issues.Add(new SettingsIssue("mode", "模式只能是模擬、重播或富邦測試。"));
        }

        if (settings.OrderQuantity < 1 || settings.OrderQuantity > 100)
        {
            issues.Add(new SettingsIssue("quantity", "委託口數需介於 1 與 100。"));
        }

        if (settings.OrderType is not ("market" or "limit"))
        {
            issues.Add(new SettingsIssue("order_type", "委託種類只能是市價或限價。"));
        }

        if (settings.TimeInForce is not ("ROD" or "IOC" or "FOK"))
        {
            issues.Add(new SettingsIssue("tif", "效期只能是 ROD、IOC 或 FOK。"));
        }

        if (settings.SlippageTicks < 0 || settings.SlippageTicks > 100)
        {
            issues.Add(new SettingsIssue("slippage", "滑價點數需介於 0 與 100。"));
        }

        if (settings.Session is not ("day" or "night" or "both"))
        {
            issues.Add(new SettingsIssue("session", "時段只能是日盤、夜盤或全日。"));
        }

        if (settings.WarmupBars < 0 || settings.WarmupBars > 5000)
        {
            issues.Add(new SettingsIssue("warmup", "暖機棒數需介於 0 與 5000。"));
        }

        if (settings.MaxOrderQuantity < 1 || settings.MaxOrderQuantity > 100)
        {
            issues.Add(new SettingsIssue("max_order", "單筆口數上限需介於 1 與 100。"));
        }
        else if (settings.OrderQuantity > settings.MaxOrderQuantity)
        {
            issues.Add(new SettingsIssue("quantity", "委託口數不能大於單筆口數上限。"));
        }

        if (settings.MaxPosition < 1 || settings.MaxPosition > 100 || settings.MaxPosition < settings.OrderQuantity)
        {
            issues.Add(new SettingsIssue("max_position", "最大部位需不小於委託口數，且不超過 100。"));
        }

        if (settings.MaxOrdersPerMinute < 1 || settings.MaxOrdersPerMinute > 600)
        {
            issues.Add(new SettingsIssue("rate", "每分鐘委託上限需介於 1 與 600。"));
        }

        if (settings.MaxDailyLoss < 0 || !double.IsFinite(settings.MaxDailyLoss))
        {
            issues.Add(new SettingsIssue("loss", "單日虧損上限不能是負數。"));
        }

        if (settings.DuplicateWindowSeconds < 0 || settings.DuplicateWindowSeconds > 60)
        {
            issues.Add(new SettingsIssue("duplicate", "重複單間隔需介於 0 與 60 秒。"));
        }

        if (settings.Replay is not ("sample" or "csv" or "none"))
        {
            issues.Add(new SettingsIssue("replay", "重播來源只能是範例、CSV 或不重播。"));
        }

        if (settings.Mode == "replay" && settings.Replay == "none")
        {
            issues.Add(new SettingsIssue("replay", "重播模式需要範例或 CSV。"));
        }

        if (settings.Replay == "csv" && string.IsNullOrWhiteSpace(settings.Csv))
        {
            issues.Add(new SettingsIssue("csv", "請提供 CSV 逐筆內容。"));
        }

        if (settings.PaceMs < 0 || settings.PaceMs > 60_000)
        {
            issues.Add(new SettingsIssue("pace", "重播間隔需介於 0 與 60000 毫秒。"));
        }

        if (settings.Account.Length > 64 || settings.Account.Any(ch => char.IsWhiteSpace(ch)))
        {
            issues.Add(new SettingsIssue("account", "帳號不能含空白，且不超過 64 字。"));
        }

        return issues;
    }
}
