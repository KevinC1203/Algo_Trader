using AlgoTrader.Application.Abstractions;
using AlgoTrader.Infrastructure.FubonNeo;

namespace AlgoTrader.Tests;

public class FubonSdkActivatorTests
{
    [Fact]
    public void Test_environment_uses_int_int_string_constructor_with_30_and_2()
    {
        var (instance, error) = FubonSdkActivator.Create(
            typeof(FakeFubonSdk),
            FubonEnvironment.Test,
            new FubonNeoOptions { TestConstructorArg1 = 30, TestConstructorArg2 = 2 });
        Assert.Null(error);
        var typed = Assert.IsType<FakeFubonSdk>(instance);
        Assert.Equal(30, typed.First);
        Assert.Equal(2, typed.Second);
        Assert.Equal(FubonSdkGateway.TestSocket, typed.SocketUrl);
    }

    [Fact]
    public void Production_uses_parameterless_constructor()
    {
        var (instance, error) = FubonSdkActivator.Create(
            typeof(FakeFubonSdk),
            FubonEnvironment.Production,
            new FubonNeoOptions());
        Assert.Null(error);
        Assert.IsType<FakeFubonSdk>(instance);
    }

    public sealed class FakeFubonSdk
    {
        public FakeFubonSdk()
        {
        }

        public FakeFubonSdk(int first, int second, string socketUrl)
        {
            First = first;
            Second = second;
            SocketUrl = socketUrl;
        }

        public int First { get; }

        public int Second { get; }

        public string? SocketUrl { get; }
    }
}