using System.Net;
using System.Net.Http.Json;
using AlgoTrader.Application.Abstractions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace AlgoTrader.Tests;

public class FubonLoginTests
{
    [Fact]
    public void Validator_requires_the_secret_for_each_method()
    {
        var password = Credentials(FubonLoginMethod.Password, password: null, apiKey: null);
        var apiKey = Credentials(FubonLoginMethod.ApiKey, password: null, apiKey: null);
        Assert.Contains("Password", Assert.Throws<ArgumentException>(() => FubonLoginValidator.Validate(password, false)).Message);
        Assert.Contains("API key", Assert.Throws<ArgumentException>(() => FubonLoginValidator.Validate(apiKey, false)).Message);
        FubonLoginValidator.Validate(Credentials(FubonLoginMethod.Password, "pw", null), false);
        FubonLoginValidator.Validate(Credentials(FubonLoginMethod.ApiKey, null, "key"), false);
    }

    [Fact]
    public async Task Fake_session_accepts_both_methods_and_status_omits_secrets()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                var existing = services.Single(service => service.ServiceType == typeof(IFubonSession));
                services.Remove(existing);
                services.AddSingleton<IFubonSession, ScriptedFubonSession>();
            });
        });
        var client = factory.CreateClient();
        const string secret = "super-secret-value";
        var password = await client.PostAsJsonAsync("/api/session/login", new
        {
            method = "Password",
            environment = "Test",
            account = "TEST-PERSONAL-ID",
            password = secret,
            certificatePath = "C:/certs/test.pfx",
            certificatePassword = "cert-secret",
        });
        var passwordBody = await password.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, password.StatusCode);
        Assert.Contains("Connected", passwordBody, StringComparison.Ordinal);
        Assert.Contains("futopt", passwordBody, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, passwordBody, StringComparison.Ordinal);
        Assert.DoesNotContain("cert-secret", passwordBody, StringComparison.Ordinal);

        var apiKey = await client.PostAsJsonAsync("/api/session/login", new
        {
            method = "ApiKey",
            environment = "Production",
            account = "TEST-PERSONAL-ID",
            apiKey = secret,
            certificatePath = "C:/certs/test.pfx",
            certificatePassword = "cert-secret",
        });
        Assert.Equal(HttpStatusCode.OK, apiKey.StatusCode);
        Assert.DoesNotContain(secret, await apiKey.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var missing = await client.PostAsJsonAsync("/api/session/login", new
        {
            method = "ApiKey",
            environment = "Test",
            account = "TEST-PERSONAL-ID",
            certificatePath = "C:/certs/test.pfx",
        });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        var readOnly = new HttpRequestMessage(HttpMethod.Post, "/api/session/login");
        readOnly.Headers.Add("X-AlgoTrader-Access", "read-only");
        readOnly.Content = JsonContent.Create(new { method = "Password", account = "TEST-PERSONAL-ID" });
        var blocked = await client.SendAsync(readOnly);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
    }

    private static FubonLoginCredentials Credentials(FubonLoginMethod method, string? password, string? apiKey) =>
        new(method, FubonEnvironment.Test, "TEST-PERSONAL-ID", "cert.pfx", "cert", password, apiKey);

    private sealed class ScriptedFubonSession : IFubonSession
    {
        public FubonSessionStatus Status { get; private set; } = FubonSessionStatus.LoggedOut;

        public Task<FubonSessionStatus> LoginAsync(FubonLoginCredentials credentials, bool remember, bool useRememberedSecrets, CancellationToken cancellationToken = default)
        {
            FubonLoginValidator.Validate(credentials, useRememberedSecrets);
            Status = new FubonSessionStatus(
                FubonLinkState.Connected,
                "ok",
                credentials.Environment,
                credentials.Method,
                "A12*****9",
                "1234567",
                [new FubonTradingAccount("Tester", "1234567", "F00", "futopt")],
                remember);
            return Task.FromResult(Status);
        }

        public Task<FubonSessionStatus> LogoutAsync(bool forgetSecrets, CancellationToken cancellationToken = default)
        {
            Status = FubonSessionStatus.LoggedOut;
            return Task.FromResult(Status);
        }

        public Task<FubonSessionStatus> ReconnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Status);

        public Task<FubonSessionStatus> SelectAccountAsync(string account, CancellationToken cancellationToken = default)
        {
            Status = Status with { ActiveAccount = account };
            return Task.FromResult(Status);
        }
    }
}
