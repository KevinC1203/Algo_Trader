using AlgoTrader.Application.Abstractions;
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
            new FubonNeoOptions());
        Assert.Null(error);
        var typed = Assert.IsType<FakeFubonSdkV25>(instance);
        Assert.Equal("url", typed.Mode);
        Assert.Equal(FubonSdkGateway.TestSocket, typed.SocketUrl);
    }

    [Fact]
    public void Test_environment_uses_ulong_long_string_when_that_is_the_only_triple()
    {
        var (instance, error) = FubonSdkActivator.Create(
            typeof(FakeFubonSdkPing),
            FubonEnvironment.Test,
            new FubonNeoOptions { TestConstructorArg1 = 30, TestConstructorArg2 = 2 });
        Assert.Null(error);
        var typed = Assert.IsType<FakeFubonSdkPing>(instance);
        Assert.Equal(30ul, typed.PongInterval);
        Assert.Equal(2L, typed.MissedCount);
        Assert.Equal(FubonSdkGateway.TestSocket, typed.SocketUrl);
    }

    [Fact]
    public void Production_uses_parameterless_constructor()
    {
        var (instance, error) = FubonSdkActivator.Create(
            typeof(FakeFubonSdkV25),
            FubonEnvironment.Production,
            new FubonNeoOptions());
        Assert.Null(error);
        Assert.IsType<FakeFubonSdkV25>(instance);
    }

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