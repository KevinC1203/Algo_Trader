using System.Net;
using AlgoTrader.Server;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace AlgoTrader.Tests;

public class FrontendFallbackTests
{
    [Fact]
    public void Fallback_page_mentions_desktop_build_steps()
    {
        var html = FrontendFallbackPage.Html(ProductInfo.Phase, ProductInfo.Version);
        Assert.Contains("AlgoTrader.Desktop", html, StringComparison.Ordinal);
        Assert.Contains("SkipFrontendBuild", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Root_without_dist_returns_html_not_json()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Frontend:DisableDistDiscovery"] = "true",
                });
            });
        });

        var client = factory.CreateClient();
        var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FrontendFallbackPage.MediaType, response.Content.Headers.ContentType?.ToString());
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("<!DOCTYPE html>", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"ui\"", body, StringComparison.Ordinal);
    }
}