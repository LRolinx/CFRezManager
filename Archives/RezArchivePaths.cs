using System.IO;

namespace CFRezManager;

// The first directory remains the primary source. Additional directories are
// explicit so unrelated game versions are never searched accidentally.
internal static class RezArchivePaths
{
    public static IEnumerable<string> Enumerate(string directories)
    {
        var roots = directories.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (roots.Length == 0) throw new ArgumentException("No REZ directories supplied.");
        foreach (string root in roots)
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        return roots.SelectMany(root => Directory.EnumerateFiles(root)
                .Where(path => path.EndsWith(".rez", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
