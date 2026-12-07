using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Infrastructure.FubonNeo;

namespace AlgoTrader.Tests;

public class FubonSdkActivatorTests
{
    [Fact]
    public void Test_environment_uses_string_url_constructor_when_available()
    {
        var (instance, error) = FubonSdkActivator.Create(
            typeof(FakeFubonSdkV25),
            FubonEnvironment.Test,
            OfficialTestOptions());
        Assert.Null(error);
        var typed = Assert.IsType<FakeFubonSdkV25>(instance);
        Assert.Equal("url", typed.Mode);
        Assert.Equal(FubonSdkCallGate.OfficialTestWebSocketUrl, typed.SocketUrl);
    }

    [Fact]
    public void Test_environment_uses_ulong_long_string_when_that_is_the_only_triple()
    {
        var (instance, error) = FubonSdkActivator.Create(
            typeof(FakeFubonSdkPing),
            FubonEnvironment.Test,
            OfficialTestOptions(30, 2));
        Assert.Null(error);
        var typed = Assert.IsType<FakeFubonSdkPing>(instance);
        Assert.Equal(30ul, typed.PongInterval);
        Assert.Equal(2L, typed.MissedCount);
        Assert.Equal(FubonSdkCallGate.OfficialTestWebSocketUrl, typed.SocketUrl);
    }

    [Fact]
    public void Empty_or_production_url_does_not_construct()
    {
        var empty = FubonSdkActivator.Create(typeof(FakeFubonSdkV25), FubonEnvironment.Test, new FubonNeoOptions());
        Assert.Null(empty.Instance);
        Assert.Contains("TestWebSocketUrl", empty.Error, StringComparison.Ordinal);

        var productionUrl = FubonSdkActivator.Create(
            typeof(FakeFubonSdkV25),
            FubonEnvironment.Test,
            new FubonNeoOptions { TestWebSocketUrl = "wss://example.invalid/prod" });
        Assert.Null(productionUrl.Instance);
        Assert.Contains("TestWebSocketUrl", productionUrl.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Production_environment_uses_parameterless_constructor()
    {
        var (instance, error) = FubonSdkActivator.Create(
            typeof(FakeFubonSdkV25),
            FubonEnvironment.Production,
            OfficialTestOptions());
        Assert.Null(error);
        var typed = Assert.IsType<FakeFubonSdkV25>(instance);
        Assert.Equal("default", typed.Mode);
    }

    private static FubonNeoOptions OfficialTestOptions(int arg1 = 30, int arg2 = 2) =>
        new()
        {
            TestWebSocketUrl = FubonSdkCallGate.OfficialTestWebSocketUrl,
            TestConstructorArg1 = arg1,
            TestConstructorArg2 = arg2,
        };

    public sealed class FakeFubonSdkV25
    {
        public FakeFubonSdkV25()
        {
            Mode = "default";
        }

        public FakeFubonSdkV25(string socketUrl)
        {
            Mode = "url";
            SocketUrl = socketUrl;
        }

        public FakeFubonSdkV25(ulong pongInterval, long missedCount, string socketUrl)
        {
            Mode = "ping";
            SocketUrl = socketUrl;
        }

        public string Mode { get; }

        public string? SocketUrl { get; }
    }

    public sealed class FakeFubonSdkPing
    {
        public FakeFubonSdkPing(ulong pongInterval, long missedCount, string socketUrl)
        {
            PongInterval = pongInterval;
            MissedCount = missedCount;
            SocketUrl = socketUrl;
        }

        public ulong PongInterval { get; }

        public long MissedCount { get; }

        public string SocketUrl { get; }
    }
}
