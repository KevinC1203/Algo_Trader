using AlgoTrader.Application.Abstractions;
using AlgoTrader.Server.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace AlgoTrader.Server;

public sealed class FubonLoginDto
{
    public string Method { get; set; } = "password";

    public string Environment { get; set; } = "test";

    public string Account { get; set; } = "";

    public string? Password { get; set; }

    public string? ApiKey { get; set; }

    public string CertificatePath { get; set; } = "";

    public string? CertificatePassword { get; set; }

    public bool Remember { get; set; }

    public bool UseRememberedSecrets { get; set; }
}

public sealed class FubonAccountDto
{
    public string Account { get; set; } = "";
}

public static class FubonSessionEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/session/status", (IFubonSession session) => Results.Ok(PublicStatus(session.Status)));

        app.MapGet("/api/session/sdk", (IFubonSdkClient sdk) =>
            Results.Ok(new { linked = sdk.IsLinked, detail = sdk.LinkDetail }));

        app.MapPost("/api/session/login", async (FubonLoginDto body, IFubonSession session, IHubContext<LiveHub> hub) =>
        {
            try
            {
                var credentials = ToCredentials(body);
                FubonLoginValidator.Validate(credentials, body.UseRememberedSecrets);
                var status = await session.LoginAsync(credentials, body.Remember, body.UseRememberedSecrets);
                await hub.Clients.All.SendAsync("fubon", PublicStatus(status));
                return Results.Ok(PublicStatus(status));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/session/logout", async (IFubonSession session, IHubContext<LiveHub> hub, bool forget) =>
        {
            var status = await session.LogoutAsync(forget);
            await hub.Clients.All.SendAsync("fubon", PublicStatus(status));
            return Results.Ok(PublicStatus(status));
        });

        app.MapPost("/api/session/reconnect", async (IFubonSession session, IHubContext<LiveHub> hub) =>
        {
            var status = await session.ReconnectAsync();
            await hub.Clients.All.SendAsync("fubon", PublicStatus(status));
            return Results.Ok(PublicStatus(status));
        });

        app.MapPost("/api/session/account", async (FubonAccountDto body, IFubonSession session, IHubContext<LiveHub> hub) =>
        {
            try
            {
                var status = await session.SelectAccountAsync(body.Account);
                await hub.Clients.All.SendAsync("fubon", PublicStatus(status));
                return Results.Ok(PublicStatus(status));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
    }

    private static FubonLoginCredentials ToCredentials(FubonLoginDto body)
    {
        if (!Enum.TryParse<FubonLoginMethod>(body.Method, ignoreCase: true, out var method))
        {
            throw new ArgumentException("Login method must be Password or ApiKey.");
        }

        if (!Enum.TryParse<FubonEnvironment>(body.Environment, ignoreCase: true, out var environment))
        {
            throw new ArgumentException("Environment must be Test or Production.");
        }

        return new FubonLoginCredentials(
            method,
            environment,
            body.Account.Trim(),
            body.CertificatePath.Trim(),
            body.CertificatePassword,
            body.Password,
            body.ApiKey);
    }

    internal static object PublicStatus(FubonSessionStatus status) => new
    {
        state = status.State.ToString(),
        message = status.Message,
        environment = status.Environment?.ToString(),
        method = status.Method?.ToString(),
        accountMasked = status.AccountMasked,
        activeAccount = status.ActiveAccount,
        accounts = status.Accounts.Select(account => new
        {
            name = account.Name,
            account = account.Account,
            branchNo = account.BranchNo,
            accountType = account.AccountType,
        }),
        remembered = status.Remembered,
    };
}
