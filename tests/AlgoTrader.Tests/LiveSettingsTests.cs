using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;

namespace AlgoTrader.Tests;

public class LiveSettingsTests
{
    [Fact]
    public void Validator_rejects_a_replay_without_a_source_and_an_oversized_order()
    {
        var replay = LiveStrategySettings.Default("demo") with { Mode = "replay", Replay = "none" };
        Assert.Contains(LiveStrategySettingsValidator.Validate(replay), issue => issue.Code == "replay");
        var big = LiveStrategySettings.Default("demo") with { OrderQuantity = 8, MaxOrderQuantity = 2 };
        Assert.Contains(LiveStrategySettingsValidator.Validate(big), issue => issue.Code is "quantity" or "max_position");
        Assert.Empty(LiveStrategySettingsValidator.Validate(LiveStrategySettings.Default("demo")));
    }

    [Fact]
    public async Task Settings_round_trip_blocks_changes_while_running_and_live_stays_gated()
    {
        await using var factory = IsolatedWebApp.Create();
        var client = factory.CreateClient();
        var loaded = await client.GetFromJsonAsync<JsonElement>("/api/live/settings/ema-trail-cross");
        Assert.Equal("paper", loaded.GetProperty("mode").GetString());
        Assert.Equal("sample", loaded.GetProperty("replay").GetString());

        var bad = LiveStrategySettings.Default("ema-trail-cross") with { OrderQuantity = 0 };
        var rejected = await client.PutAsJsonAsync("/api/live/settings/ema-trail-cross", bad);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        var savedBody = LiveStrategySettings.Default("ema-trail-cross") with { Symbol = "TX", Account = "test-acct", Replay = "none" };
        var saved = await client.PutAsJsonAsync("/api/live/settings/ema-trail-cross", savedBody);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var again = await client.GetFromJsonAsync<JsonElement>("/api/live/settings/ema-trail-cross");
        Assert.Equal("TX", again.GetProperty("symbol").GetString());
        Assert.Equal("test-acct", again.GetProperty("account").GetString());

        var started = await client.PostAsJsonAsync("/api/live/tick/start", new
        {
            strategyId = "ema-trail-cross",
            symbol = "TX",
            mode = "paper",
            trigger = "tick",
            confirmLive = false,
            replay = "none",
            studySource = "vars: x(0);",
        });
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var running = await started.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(running.GetProperty("running").GetBoolean());

        var conflict = await client.PutAsJsonAsync("/api/live/settings/ema-trail-cross", savedBody with { OrderQuantity = 2 });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Contains("停止", await conflict.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var stopped = await client.PostAsync("/api/live/tick/stop", null);
        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        var afterStop = await client.PutAsJsonAsync("/api/live/settings/ema-trail-cross", savedBody with { OrderQuantity = 2, MaxPosition = 2, MaxOrderQuantity = 2 });
        Assert.Equal(HttpStatusCode.OK, afterStop.StatusCode);

        var live = await client.PostAsJsonAsync("/api/live/tick/start", new
        {
            strategyId = "ema-trail-cross",
            symbol = "TX",
            mode = "live",
            trigger = "tick",
            confirmLive = true,
        });
        Assert.Equal(HttpStatusCode.BadRequest, live.StatusCode);

        var readOnly = new HttpRequestMessage(HttpMethod.Put, "/api/live/settings/ema-trail-cross")
        {
            Content = JsonContent.Create(savedBody),
        };
        readOnly.Headers.Add("X-AlgoTrader-Access", "read-only");
        var blocked = await client.SendAsync(readOnly);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
    }

    [Fact]
    public async Task Start_without_a_study_is_a_client_error()
    {
        await using var factory = IsolatedWebApp.Create();
        var client = factory.CreateClient();
        var started = await client.PostAsJsonAsync("/api/live/tick/start", new
        {
            strategyId = "does-not-exist",
            symbol = "TX",
            mode = "paper",
            trigger = "tick",
            confirmLive = false,
            replay = "none",
        });
        Assert.Equal(HttpStatusCode.BadRequest, started.StatusCode);
        var body = await started.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("running").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("detail").GetString()));

        var invalid = await client.PostAsJsonAsync("/api/live/tick/start", new
        {
            strategyId = "does-not-exist",
            symbol = "TX",
            mode = "paper",
            trigger = "tick",
            confirmLive = false,
            replay = "none",
            studySource = "not_a_function();",
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var invalidBody = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(invalidBody.GetProperty("running").GetBoolean());
        Assert.Contains("compile", invalidBody.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
    }
}
