namespace AlgoTrader.Server;

internal static class FrontendFallbackPage
{
    internal const string MediaType = "text/html; charset=utf-8";

    internal static string Html(int phase, string version) =>
        Template
            .Replace("__PHASE__", phase.ToString(), StringComparison.Ordinal)
            .Replace("__VERSION__", version, StringComparison.Ordinal);

    private const string Template =
        """
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1" />
          <title>AlgoTrader</title>
          <style>
            body { font-family: system-ui, Segoe UI, sans-serif; background: #0f1419; color: #e7ecf3; margin: 0; padding: 2rem; line-height: 1.5; }
            main { max-width: 42rem; margin: 0 auto; }
            h1 { font-size: 1.5rem; font-weight: 600; }
            code { background: #1c2430; padding: 0.1rem 0.35rem; border-radius: 4px; }
            ol { padding-left: 1.25rem; }
            .meta { color: #9aa7b8; font-size: 0.9rem; margin-top: 2rem; }
            a { color: #7eb8ff; }
          </style>
        </head>
        <body>
          <main>
            <h1>AlgoTrader UI is not bundled yet</h1>
            <p>The local API is running, but the React <code>dist</code> folder was not found next to this executable.</p>
            <p><strong>Windows Desktop:</strong> rebuild <code>AlgoTrader.Desktop</code> (Node.js 22+ on PATH). The project runs <code>npm ci</code> / <code>npm run build</code> and copies <code>src/web/dist</code> into <code>wwwroot</code> automatically.</p>
            <ol>
              <li><code>dotnet build src/AlgoTrader.Desktop -c Release</code></li>
              <li>Or development proxy: <code>cd src/web &amp;&amp; npm ci &amp;&amp; npm run dev</code> (Vite on port 5173)</li>
            </ol>
            <p>To skip the UI build (CI or headless): <code>-p:SkipFrontendBuild=true</code></p>
            <p class="meta">AlgoTrader phase __PHASE__, version __VERSION__ · API <a href="/api/health">/api/health</a></p>
          </main>
        </body>
        </html>
        """;
}