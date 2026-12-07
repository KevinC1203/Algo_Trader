namespace AlgoTrader.Application.PowerLanguage;

/// <summary>Picks Pine or PowerLanguage from an explicit choice, the file extension, or the source text.</summary>
public static class StrategyImportNames
{
    public static string ResolveFileName(string? fileName, string? language, string content)
    {
        var kind = Detect(fileName, language, content);
        var stem = string.IsNullOrWhiteSpace(fileName) ? "study" : Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = "study";
        }

        return stem + (kind == "pine" ? ".pine" : ".el");
    }

    public static string Detect(string? fileName, string? language, string content)
    {
        if (language is "pine" or "powerlanguage")
        {
            return language;
        }

        var extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        if (extension is ".pine")
        {
            return "pine";
        }

        if (extension is ".pla" or ".els" or ".el")
        {
            return "powerlanguage";
        }

        var text = content.TrimStart();
        if (text.Contains("//@version", StringComparison.Ordinal) ||
            text.Contains("strategy(", StringComparison.Ordinal) ||
            text.Contains("indicator(", StringComparison.Ordinal))
        {
            return "pine";
        }

        return "powerlanguage";
    }

    public static string Slug(string name)
    {
        var chars = name.Trim().ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray();
        var slug = new string(chars).Trim('-');
        return string.IsNullOrEmpty(slug) ? "study" : slug;
    }
}
