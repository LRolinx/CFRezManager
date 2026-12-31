using System.IO;

namespace CFRezManager;

internal static class Settings
{
    internal static string Root()
    {
        string root = DirectorySetting("CFREZ_ROOT");
        if (!Directory.Exists(root)) throw new InvalidOperationException("CFREZ_ROOT directory does not exist.");
        return root;
    }

    internal static string CacheDirectory()
    {
        string path = DirectorySetting("CFREZ_CACHE", Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CFRezManager", "cf-rez", "v1"));
        Separate(path, Root());
        if (HasBaseline) Separate(path, Baseline());
        return path;
    }

    private static bool HasBaseline => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CFREZ_BASELINE"));

    internal static string Baseline()
    {
        string path = DirectorySetting("CFREZ_BASELINE");
        Separate(path, Root());
        return path;
    }

    internal static string ExportDirectory()
    {
        string output = DirectorySetting("CFREZ_EXPORT");
        Separate(output, Root());
        if (HasBaseline) Separate(output, Baseline());
        Separate(output, CacheDirectory());
        return output;
    }

    private static string DirectorySetting(string name, string? fallback = null)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value)) value = fallback;
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value) || value[1] != ':')
            throw new InvalidOperationException($"Set {name} to an absolute local directory to enable this operation.");
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if (path == Path.GetPathRoot(path)) throw new InvalidOperationException($"Do not use a drive root for {name}.");
        RezArchiveDirectoryCache.RejectLinks(path);
        return path;
    }

    private static void Separate(string first, string second)
    {
        if ((first + '\\').StartsWith(second + '\\', StringComparison.OrdinalIgnoreCase) ||
            (second + '\\').StartsWith(first + '\\', StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Use separate non-overlapping resource, cache and export directories.");
    }
}
