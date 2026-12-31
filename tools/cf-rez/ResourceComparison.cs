using System.IO;
using System.Security.Cryptography;

namespace CFRezManager;

internal sealed class ResourceComparison
{
    private const long MaxBytes = 512L * 1024 * 1024;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly ResourceIndex current;
    private readonly ResourceIndex baseline;
    private readonly ILookup<string, ResourceEntry> before;
    private readonly ILookup<string, ResourceEntry> after;
    private readonly string[] paths;
    private readonly Dictionary<string, string> results = new(Names);

    internal ResourceComparison(ResourceIndex current, string baselineRoot)
    {
        if (!Directory.Exists(baselineRoot))
            throw new InvalidOperationException("CFREZ_BASELINE directory does not exist.");
        this.current = current;
        baseline = new ResourceIndex(baselineRoot, Settings.CacheDirectory());
        before = baseline.Entries.ToLookup(e => e.Path, Names);
        after = current.Entries.ToLookup(e => e.Path, Names);
        paths = current.Paths.Union(baseline.Paths, Names).Order(Names).ToArray();
    }

    internal static object Pair(ResourceIndex index, ResourceEntry left, ResourceEntry right)
    {
        string first = Digest(index, left);
        string second = Digest(index, right);
        return new
        {
            status = first == second ? "unchanged" : "changed",
            left = new { left.Id, left.Path, left.Archive, left.Size, sha256 = first },
            right = new { right.Id, right.Path, right.Archive, right.Size, sha256 = second }
        };
    }

    private static string Digest(ResourceIndex index, ResourceEntry entry)
    {
        using var hash = SHA256.Create();
        using var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        index.CopyTo(entry.Id, sink, MaxBytes);
        sink.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }

    internal object Page(string query, string status, int offset, int limit)
    {
        if (status is not ("differences" or "all" or "added" or "removed" or "changed" or "moved" or "unchanged" or "unknown"))
            throw new ArgumentException("Invalid comparison status.");
        var items = new List<object>();
        var counts = new Dictionary<string, int>();
        int total = 0;
        foreach (string path in paths)
        {
            if (!path.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            if (!results.TryGetValue(path, out var state))
            {
                state = Classify(before[path].ToArray(), after[path].ToArray());
                results.Add(path, state);
            }
            counts[state] = counts.GetValueOrDefault(state) + 1;
            if (status == "differences" ? state == "unchanged" : status != "all" && state != status) continue;
            if (total++ < offset || items.Count == limit) continue;
            items.Add(new
            {
                path, status = state, beforeCount = before[path].Count(), afterCount = after[path].Count(),
                before = before[path].Take(8).Select(e => new { e.Archive, e.Size, e.Md5 }),
                after = after[path].Take(8).Select(e => new { e.Id, e.Archive, e.Size, e.Md5 })
            });
        }
        return new
        {
            baselineSkipped = baseline.SkippedArchives, currentSkipped = current.SkippedArchives,
            counts, total, offset, nextOffset = total - offset > limit ? (int?)(offset + limit) : null, items
        };
    }

    // Keep every physical copy. A repack that only relocates unchanged data is distinct from an edit.
    private string Classify(ResourceEntry[] oldFiles, ResourceEntry[] newFiles)
    {
        if (oldFiles.Length == 0) return "added";
        if (newFiles.Length == 0) return "removed";
        if (!oldFiles.Select(f => f.Size).Order().SequenceEqual(newFiles.Select(f => f.Size).Order()))
            return "changed";

        bool stored = oldFiles.Concat(newFiles).All(f => f.Md5 != null && f.Md5.Any(c => c != '0'));
        if (!stored && oldFiles.Any(e => e.Size > MaxBytes)) return "unknown";
        (string Hash, string? Archive)[] Fingerprints(ResourceIndex index, ResourceEntry[] files) =>
            files.Select(e => (Hash: stored ? e.Md5!.ToUpperInvariant() : Digest(index, e), Archive: e.Archive?.ToUpperInvariant()))
                .OrderBy(f => f.Hash, StringComparer.Ordinal).ThenBy(f => f.Archive, StringComparer.Ordinal).ToArray();

        try
        {
            var oldCopies = Fingerprints(baseline, oldFiles);
            var newCopies = Fingerprints(current, newFiles);
            if (!oldCopies.Select(f => f.Hash).SequenceEqual(newCopies.Select(f => f.Hash))) return "changed";
            return oldCopies.SequenceEqual(newCopies) ? "unchanged" : "moved";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "unknown";
        }
    }
}
