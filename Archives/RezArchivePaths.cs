using System.Buffers;
using System.IO;

namespace CFRezManager;

// The first directory remains the primary source. Additional directories are
// explicit so unrelated game versions are never searched accidentally.
internal static class RezArchivePaths
{
    private static readonly SearchValues<char> Invalid = SearchValues.Create(Path.GetInvalidFileNameChars());

    public static string SanitizeSegment(string value)
    {
        value = value.Trim();
        if (value is "" or "." or "..") return "_";
        if (!value.AsSpan().ContainsAny(Invalid)) return value;
        return string.Create(value.Length, value, static (chars, source) =>
        {
            for (int i = 0; i < chars.Length; i++)
                chars[i] = Invalid.Contains(source[i]) ? '_' : source[i];
        });
    }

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
