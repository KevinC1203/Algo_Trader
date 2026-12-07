using Microsoft.AspNetCore.Mvc.Testing;

namespace AlgoTrader.Tests;

internal static class IsolatedWebApp
{
    public static WebApplicationFactory<Program> Create()
    {
        var root = Path.Combine(Path.GetTempPath(), "algotrader-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Storage:SqlitePath", Path.Combine(root, "bars.db"));
            builder.UseSetting("Storage:ResearchPath", Path.Combine(root, "research"));
            builder.UseSetting("LiveTrading:AuditPath", Path.Combine(root, "audit.log"));
            builder.UseSetting("LiveTrading:SettingsPath", Path.Combine(root, "settings"));
            builder.UseSetting("Server:StopExistingListenOnStart", "false");
            // Integration tests opt out of broker/SDK calls regardless of repo appsettings defaults.
            builder.UseSetting("LiveTrading:Enabled", "false");
            builder.UseSetting("LiveTrading:Environment", "Test");
            builder.UseSetting("FubonNeo:TestWebSocketUrl", "");
        });
    }
}
