using Microsoft.Extensions.Configuration;

namespace AlgoTrader.Tests;

public class LocalServerListenGuardTests
{
    [Fact]
    public void ParseListenUrls_reads_default_5188()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["urls"] = "http://127.0.0.1:5188" })
            .Build();
        var endpoints = AlgoTrader.Server.LocalServerListenGuard.ParseListenUrls(config);
        Assert.Single(endpoints);
        Assert.Equal(5188, endpoints[0].Port);
        Assert.True(endpoints[0].IsLoopback);
    }

    [Fact]
    public void Stop_flag_defaults_to_enabled()
    {
        var config = new ConfigurationBuilder().Build();
        Assert.True(AlgoTrader.Server.LocalServerListenGuard.ReadStopFlag(config));
    }

    [Fact]
    public void Stop_flag_can_be_disabled_via_configuration()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Server:StopExistingListenOnStart"] = "false" })
            .Build();
        Assert.False(AlgoTrader.Server.LocalServerListenGuard.ReadStopFlag(config));
    }
}