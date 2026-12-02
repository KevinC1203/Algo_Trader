using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Charts;
using AlgoTrader.Infrastructure.SampleData;

namespace AlgoTrader.Server;

public sealed class BarPathRequestDto
{
    public string Path { get; set; } = "";

    public int? IntervalMinutes { get; set; }

    public int? StreamIndex { get; set; }

    public string? SourceId { get; set; }

    public string? Label { get; set; }
}

public sealed class BarSelectionDto
{
    public string? SourceId { get; set; }
}

public static class BarSourceEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/barsources", (IBacktestBarLibrary library) => Results.Ok(library.List()));

        app.MapPost("/api/barsources", async (HttpRequest request, IBacktestBarLibrary library, BarSourceLoader loader) =>
        {
            if (!request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Send the bar file as multipart form data." });
            }

            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "Choose a MultiCharts .txt or .csv bar file." });
            }

            if (!int.TryParse(form["interval"], out var interval) || interval < 1)
            {
                return Results.BadRequest(new { error = "Form field 'interval' is the bar size in minutes and must be positive." });
            }

            var stream = 1;
            if (!string.IsNullOrWhiteSpace(form["stream"]) && (!int.TryParse(form["stream"], out stream) || stream < 1))
            {
                return Results.BadRequest(new { error = "Form field 'stream' is the data stream index, starting at 1." });
            }

            var sourceId = form["sourceId"].ToString();
            var label = form["label"].ToString();
            using var reader = new StreamReader(file.OpenReadStream());
            var content = await reader.ReadToEndAsync();
            try
            {
                var source = loader.LoadText(
                    library,
                    file.FileName,
                    content,
                    interval,
                    stream,
                    string.IsNullOrWhiteSpace(sourceId) ? null : sourceId,
                    string.IsNullOrWhiteSpace(label) ? null : label);
                return Results.Ok(source);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/barsources/path", (BarPathRequestDto body, IBacktestBarLibrary library, BarSourceLoader loader) =>
        {
            if (string.IsNullOrWhiteSpace(body.Path))
            {
                return Results.BadRequest(new { error = "Path is required." });
            }

            string full;
            try
            {
                full = Path.GetFullPath(body.Path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }

            try
            {
                if (Directory.Exists(full))
                {
                    var sources = loader.RegisterSamples(library, full);
                    return Results.Ok(new { directory = full, sources });
                }

                if (!File.Exists(full))
                {
                    return Results.NotFound(new { error = $"Bar file '{body.Path}' was not found." });
                }

                var interval = body.IntervalMinutes.GetValueOrDefault();
                if (interval < 1)
                {
                    interval = BarSourceLoader.GuessMinutes(Path.GetFileName(full));
                }

                var source = loader.LoadFile(
                    library,
                    full,
                    interval,
                    body.StreamIndex.GetValueOrDefault(1),
                    string.IsNullOrWhiteSpace(body.SourceId) ? null : body.SourceId,
                    string.IsNullOrWhiteSpace(body.Label) ? null : body.Label);
                return Results.Ok(new { sources = new[] { source } });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (FileNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (DirectoryNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (IOException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (UnauthorizedAccessException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/strategies/{id}/barsource", (string id, IStrategyCatalog catalog, IBacktestBarLibrary library) =>
        {
            try
            {
                _ = catalog.Get(id);
                return Results.Ok(new { strategyId = id, sourceId = library.SelectedSourceId(id) });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        });

        app.MapPut("/api/strategies/{id}/barsource", (string id, BarSelectionDto body, IStrategyCatalog catalog, IBacktestBarLibrary library) =>
        {
            try
            {
                _ = catalog.Get(id);
                library.Select(id, body.SourceId);
                return Results.Ok(new { strategyId = id, sourceId = library.SelectedSourceId(id) });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
    }
}
