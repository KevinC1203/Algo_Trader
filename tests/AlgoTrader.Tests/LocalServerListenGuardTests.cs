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
        using (new EnvironmentVariableScope("ALGOTRADER_STOP_EXISTING_LISTEN", null))
        {
            var config = new ConfigurationBuilder().Build();
            Assert.True(AlgoTrader.Server.LocalServerListenGuard.ReadStopFlag(config));
        }
    }

    [Fact]
    public void Stop_flag_reads_the_environment_variable_without_leaking_it()
    {
        var config = new ConfigurationBuilder().Build();
        var original = Environment.GetEnvironmentVariable("ALGOTRADER_STOP_EXISTING_LISTEN");
        using (new EnvironmentVariableScope("ALGOTRADER_STOP_EXISTING_LISTEN", "0"))
        {
            Assert.False(AlgoTrader.Server.LocalServerListenGuard.ReadStopFlag(config));
        }

        using (new EnvironmentVariableScope("ALGOTRADER_STOP_EXISTING_LISTEN", null))
        {
            Assert.True(AlgoTrader.Server.LocalServerListenGuard.ReadStopFlag(config));
        }

        Assert.Equal(original, Environment.GetEnvironmentVariable("ALGOTRADER_STOP_EXISTING_LISTEN"));
    }

    [Fact]
    public void Stop_flag_can_be_disabled_via_configuration()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Server:StopExistingListenOnStart"] = "false" })
            .Build();
        Assert.False(AlgoTrader.Server.LocalServerListenGuard.ReadStopFlag(config));
    }

    private sealed class EnvironmentVariableScope : IDisposable
    {
        private static readonly object Gate = new();
        private readonly string _name;
        private readonly string? _previous;
        private bool _disposed;

        public EnvironmentVariableScope(string name, string? value)
        {
            _name = name;
            Monitor.Enter(Gate);
            _previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            Environment.SetEnvironmentVariable(_name, _previous);
            _disposed = true;
            Monitor.Exit(Gate);
        }
    }
}