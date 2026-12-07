using System.Reflection;

namespace AlgoTrader.Infrastructure.SampleData;

public static class BuiltInStrategies
{
    public const string DefaultId = "ema-trail-cross";

    public const string DefaultFileName = "ema-trail-cross.el";

    public static string LoadSource()
    {
        var assembly = typeof(BuiltInStrategies).Assembly;
        var resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith(DefaultFileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Embedded resource '{DefaultFileName}' was not found.");
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Could not open embedded resource '{resource}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}