using AlgoTrader.Application.Execution;

namespace AlgoTrader.Tests;

public class LiveTradingGateTests
{
    [Fact]
    public void Production_environment_allows_broker_orders_when_enabled_and_confirmed()
    {
        var gate = new LiveTradingGate(new LiveTradingOptions { Enabled = true, Environment = LiveTradingEnvironments.Production });
        Assert.True(gate.AllowBrokerOrders(true, out var reason));
        Assert.Contains("Production", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Test_environment_allows_broker_orders_when_enabled_and_confirmed()
    {
        var gate = new LiveTradingGate(new LiveTradingOptions { Enabled = true, Environment = LiveTradingEnvironments.Test });
        Assert.True(gate.AllowBrokerOrders(true, out var reason));
        Assert.Contains("Test", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Unknown_environment_is_rejected()
    {
        var gate = new LiveTradingGate(new LiveTradingOptions { Enabled = true, Environment = "Live" });
        Assert.False(gate.AllowBrokerOrders(true, out var reason));
        Assert.Contains("Test", reason, StringComparison.Ordinal);
        Assert.Contains("Production", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Fubon_sdk_gate_requires_test_socket_only_for_test_environment()
    {
        var prod = new FubonSdkCallGate(
            new LiveTradingOptions { Enabled = true, Environment = LiveTradingEnvironments.Production },
            testWebSocketUrl: null);
        Assert.True(prod.Allow(out var prodReason));
        Assert.Contains("production", prodReason, StringComparison.OrdinalIgnoreCase);

        var testMissing = new FubonSdkCallGate(
            new LiveTradingOptions { Enabled = true, Environment = LiveTradingEnvironments.Test },
            testWebSocketUrl: "");
        Assert.False(testMissing.Allow(out var missingReason));
        Assert.Contains("TestWebSocketUrl", missingReason, StringComparison.Ordinal);

        var testOk = new FubonSdkCallGate(
            new LiveTradingOptions { Enabled = true, Environment = LiveTradingEnvironments.Test },
            FubonSdkCallGate.OfficialTestWebSocketUrl);
        Assert.True(testOk.Allow(out var testReason));
        Assert.Contains("test", testReason, StringComparison.OrdinalIgnoreCase);
    }
}