using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;

namespace AlgoTrader.Server;

/// <summary>
/// Before Kestrel binds, stops a previous local AlgoTrader listener on the same loopback port.
/// </summary>
internal static class LocalServerListenGuard
{
    private static readonly HttpClient ProbeClient = new() { Timeout = TimeSpan.FromSeconds(2) };

    public static void TryReplaceExistingListener(IConfiguration configuration)
    {
        if (!ReadStopFlag(configuration) || IsAutomatedTestHost())
        {
            return;
        }

        foreach (var endpoint in ParseListenUrls(configuration))
        {
            if (!endpoint.IsLoopback)
            {
                continue;
            }

            if (!IsPortInUse(endpoint.Port))
            {
                continue;
            }

            if (!ProbeIsAlgoTrader(endpoint.ToProbeUri()))
            {
                throw new IOException(
                    $"Port {endpoint.Port} on {endpoint.Host} is already in use by another application. "
                    + "Stop that process or change Urls in appsettings.json.");
            }

            if (!TryStopListenersOnPort(endpoint.Port))
            {
                throw new IOException(
                    $"Could not stop the existing AlgoTrader listener on {endpoint.Host}:{endpoint.Port}. "
                    + "Close the other Server or Desktop window and try again.");
            }

            WaitForPortRelease(endpoint.Port, TimeSpan.FromSeconds(8));
        }
    }

    internal static bool ReadStopFlag(IConfiguration configuration)
    {
        if (!configuration.GetValue("Server:StopExistingListenOnStart", true))
        {
            return false;
        }

        var env = Environment.GetEnvironmentVariable("ALGOTRADER_STOP_EXISTING_LISTEN");
        return string.IsNullOrEmpty(env)
            || (!string.Equals(env, "0", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(env, "false", StringComparison.OrdinalIgnoreCase));
    }

    internal static IReadOnlyList<ListenEndpoint> ParseListenUrls(IConfiguration configuration)
    {
        var raw = configuration["urls"]
            ?? configuration["ASPNETCORE_URLS"]
            ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS")
            ?? "http://127.0.0.1:5188";

        var endpoints = new List<ListenEndpoint>();
        foreach (var segment in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Uri.TryCreate(segment, UriKind.Absolute, out var uri) || uri.Port <= 0)
            {
                continue;
            }

            endpoints.Add(new ListenEndpoint(uri.Host, uri.Port, uri.Scheme));
        }

        return endpoints;
    }

    private static bool IsAutomatedTestHost() =>
        string.Equals(Assembly.GetEntryAssembly()?.GetName().Name, "testhost", StringComparison.OrdinalIgnoreCase);

    private static bool IsPortInUse(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
    }

    private static async Task<bool> ProbeIsAlgoTraderAsync(Uri baseUri)
    {
        try
        {
            using var response = await ProbeClient.GetAsync(new Uri(baseUri, "/api/health")).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            return body.Contains("AlgoTrader", StringComparison.OrdinalIgnoreCase)
                && body.Contains("readOnly", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool ProbeIsAlgoTrader(Uri baseUri) =>
        ProbeIsAlgoTraderAsync(baseUri).GetAwaiter().GetResult();

    private static bool TryStopListenersOnPort(int port)
    {
        var currentPid = Environment.ProcessId;
        var killed = false;
        foreach (var pid in FindListenerProcessIds(port).Distinct())
        {
            if (pid == currentPid)
            {
                continue;
            }

            try
            {
                using var process = Process.GetProcessById(pid);
                Console.WriteLine(
                    $"Stopping existing AlgoTrader host (PID {pid}, {process.ProcessName}) listening on port {port}…");
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5_000);
                killed = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Could not stop PID {pid}: {ex.Message}");
            }
        }

        return killed;
    }

    private static IEnumerable<int> FindListenerProcessIds(int port)
    {
        if (OperatingSystem.IsWindows())
        {
            return FindListenerPidsWindows(port);
        }

        return FindListenerPidsUnix(port);
    }

    private static IEnumerable<int> FindListenerPidsWindows(int port)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "netstat",
            Arguments = "-ano",
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi);
        if (process is null)
        {
            yield break;
        }

        var pattern = new Regex($@":{port}\s+.*LISTENING\s+(\d+)\s*$", RegexOptions.IgnoreCase);
        while (!process.StandardOutput.EndOfStream)
        {
            var line = process.StandardOutput.ReadLine();
            if (line is null)
            {
                continue;
            }

            var match = pattern.Match(line);
            if (match.Success && int.TryParse(match.Groups[1].Value, out var pid))
            {
                yield return pid;
            }
        }

        process.WaitForExit(3_000);
    }

    private static IEnumerable<int> FindListenerPidsUnix(int port)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "ss",
                Arguments = $"-ltnp sport = :{port}",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = Process.Start(psi);
            if (process is null)
            {
                return [];
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(2_000);
            var pattern = new Regex(@"pid=(\d+)", RegexOptions.IgnoreCase);
            var pids = new List<int>();
            foreach (Match match in pattern.Matches(output))
            {
                if (int.TryParse(match.Groups[1].Value, out var pid))
                {
                    pids.Add(pid);
                }
            }

            return pids;
        }
        catch
        {
            return [];
        }
    }

    private static void WaitForPortRelease(int port, TimeSpan timeout)
    {
        var stopAt = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < stopAt)
        {
            if (!IsPortInUse(port))
            {
                return;
            }

            Thread.Sleep(200);
        }
    }

    internal readonly record struct ListenEndpoint(string Host, int Port, string Scheme)
    {
        public bool IsLoopback =>
            string.Equals(Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || Host is "127.0.0.1" or "::1";

        public Uri ToProbeUri() =>
            new($"{Scheme}://{Host}:{Port}/", UriKind.Absolute);
    }
}