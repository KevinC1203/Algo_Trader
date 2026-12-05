using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace AlgoTrader.Tests;

public class StrategyImportApiTests
{
    [Fact]
    public async Task PowerLanguage_import_is_listed_and_invalid_source_is_rejected()
    {
        await using var factory = IsolatedWebApp.Create();
        var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/strategies/import", new
        {
            name = "API Hold",
            symbol = "TXF",
            timeframe = "1 min",
            language = "powerlanguage",
            fileName = "hold.pla",
            source = "buy(\"T\") 1 contracts next bar at market;",
        });
        var createdBody = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, createdBody);
        var createdJson = JsonDocument.Parse(createdBody).RootElement;
        var id = createdJson.GetProperty("id").GetString();
        Assert.Equal("api-hold", id);

        var details = await client.GetFromJsonAsync<JsonElement>($"/api/strategies/{id}");
        Assert.Equal("TXF", details.GetProperty("symbol").GetString());
        Assert.Equal("1 min", details.GetProperty("timeframe").GetString());
        Assert.Contains("API Hold", details.GetProperty("description").GetString());

        var list = await client.GetFromJsonAsync<JsonElement>("/api/strategies");
        Assert.Contains(list.EnumerateArray(), item => item.GetProperty("id").GetString() == id && item.GetProperty("engine").GetString() == "imported");

        var invalid = await client.PostAsJsonAsync("/api/strategies/import", new
        {
            name = "Broken",
            symbol = "TXF",
            timeframe = "1 min",
            language = "powerlanguage",
            source = "not_a_function();",
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var invalidBody = await invalid.Content.ReadAsStringAsync();
        Assert.Contains("error", invalidBody, StringComparison.OrdinalIgnoreCase);
        using var invalidJson = JsonDocument.Parse(invalidBody);
        Assert.False(string.IsNullOrWhiteSpace(invalidJson.RootElement.GetProperty("error").GetString()));
        Assert.NotEmpty(invalidJson.RootElement.GetProperty("diagnostics").EnumerateArray());

        var removed = await client.DeleteAsync($"/api/strategies/{id}");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        var missing = await client.GetAsync($"/api/strategies/{id}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var builtin = await client.DeleteAsync("/api/strategies/demo-hold");
        Assert.Equal(HttpStatusCode.BadRequest, builtin.StatusCode);
    }

    [Fact]
    public async Task Pine_import_accepts_a_tiny_strategy()
    {
        await using var factory = IsolatedWebApp.Create();
        var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/strategies/import", new
        {
            name = "Tiny Pine",
            symbol = "TXF",
            timeframe = "1 min",
            language = "pine",
            fileName = "tiny.pine",
            source = """
                //@version=5
                strategy("Tiny", overlay=true)
                if bar_index == 2
                    strategy.entry("L", strategy.long)
                if bar_index == 6
                    strategy.close("L")
                """,
        });
        var body = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, body);
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal("tiny-pine", json.GetProperty("id").GetString());
        var details = await client.GetFromJsonAsync<JsonElement>("/api/strategies/tiny-pine");
        Assert.Equal("imported", details.GetProperty("engine").GetString());
        Assert.Contains("TXF", details.GetProperty("description").GetString());
    }

    [Fact]
    public async Task Pine_rsi_strategy_trades_the_one_minute_sample()
    {
        var source = File.ReadAllText(FindRsiStrategy());
        await using var factory = IsolatedWebApp.Create();
        var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/strategies/import", new
        {
            name = "RSI Mean Reversion",
            symbol = "TXF",
            timeframe = "1 min",
            language = "pine",
            fileName = "rsi_strategy.pine",
            source,
        });
        var body = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, body);
        var id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString();
        var details = await client.GetFromJsonAsync<JsonElement>($"/api/strategies/{id}");
        Assert.Equal("TXF", details.GetProperty("symbol").GetString());
        Assert.Equal("1 min", details.GetProperty("timeframe").GetString());
        Assert.True(details.GetProperty("tradeCount").GetInt32() > 0);
        Assert.StartsWith("Pine", details.GetProperty("windowNote").GetString());
    }

    private static string FindRsiStrategy()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var path = Path.Combine(dir.FullName, "external", "pine2py", "examples", "rsi_strategy.pine");
            if (File.Exists(path))
            {
                return path;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("rsi_strategy.pine");
    }
}
