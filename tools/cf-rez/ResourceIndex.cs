using System.IO;
using System.Text.RegularExpressions;

namespace CFRezManager;

internal sealed record ResourceEntry(int Id, string Path, string? Archive, long Size, string? Md5);

internal sealed class ResourceIndex
{
    private readonly List<ResourceEntry> _entries = [];
    // Only the directory scan supplies physical paths. Never open a path from a REZ entry or a tool argument.
    private readonly List<(Source Main, Source Data, int Offset)> _locations = [];
    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();
    private static readonly Regex DeviceName = new(
        @"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³]) *(?:\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public IReadOnlyList<ResourceEntry> Entries => _entries;
    public IReadOnlyList<string> Paths { get; }
    public int SkippedArchives { get; private set; }

    public ResourceIndex(string root, string cacheDirectory)
    {
        RezArchiveDirectoryCache.RejectLinks(root);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
        };
        var reader = new RezArchiveReader();
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options)
                     .OrderBy(f => f.FullName, StringComparer.Ordinal))
        {
            string path = Path.GetRelativePath(root, file.FullName).Replace('\\', '/');
            if (!IsSafe(path)) continue;
            var main = new Source(file);
            if (!file.Extension.Equals(".rez", StringComparison.OrdinalIgnoreCase))
            {
                _entries.Add(new(_entries.Count, path, null, main.Length, null));
                _locations.Add((main, main, 0));
                continue;
            }

            int start = _entries.Count;
            try
            {
                using var guard = main.Open();
                // Numbered data shards have no directory header of their own.
                if (!RezArchiveReader.IsRezArchive(main.Path)) continue;
                var archive = reader.Read(main.Path, cacheDirectory, rejectLinkedShards: true);
                AddArchive(archive, path, main);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                _entries.RemoveRange(start, _entries.Count - start);
                _locations.RemoveRange(start, _locations.Count - start);
                SkippedArchives++;
            }
        }
        Paths = _entries.Select(entry => entry.Path).ToArray();
    }

    private void AddArchive(RezArchive archive, string path, Source main)
    {
        var shards = new Dictionary<int, Source>();
        var pending = new Stack<RezNode>();
        pending.Push(archive.Root);
        while (pending.TryPop(out var node))
        {
            if (node is RezDirectoryNode dir)
            {
                for (int i = dir.Children.Count - 1; i >= 0; i--) pending.Push(dir.Children[i]);
                continue;
            }

            var file = (RezFileNode)node;
            string logical = file.FullPath.Replace('\\', '/');
            if (!IsSafe(logical)) continue;
            // Time doubles as the split index for numbered shards and may be a real timestamp.
            if (!shards.TryGetValue(file.Time, out var data))
            {
                string source = RezArchiveReader.ResolveDataFilePath(archive, file.Time);
                data = source == main.Path ? main : new Source(new FileInfo(source));
                if (file.Time is > 0 and <= RezArchiveReader.MaxSplitIndex) shards.Add(file.Time, data);
            }
            if (file.DataOffset < 0 || file.Size < 0 || (long)file.DataOffset + file.Size > data.Length)
                throw new InvalidDataException("Invalid resource bounds.");
            string? md5 = file.Md5.Length == 32 && file.Md5.All(char.IsAsciiHexDigit) ? file.Md5 : null;
            _entries.Add(new(_entries.Count, logical, path, file.Size, md5));
            _locations.Add((main, data, file.DataOffset));
        }
    }

    private static bool IsSafe(string path) => path.Length is > 0 and <= 32767 &&
        path.Split('/').All(part => part.Length is > 0 and <= 255 && !part.EndsWith('.') && !part.EndsWith(' ') &&
            part.IndexOfAny(InvalidChars) < 0 && !DeviceName.IsMatch(part));

    private long CheckedSize(int id, long maxBytes)
    {
        if ((uint)id >= (uint)_entries.Count) throw new ArgumentOutOfRangeException(nameof(id));
        long size = _entries[id].Size;
        if (size > maxBytes) throw new InvalidDataException($"Resource exceeds the {maxBytes} byte limit.");
        return size;
    }

    public byte[] Read(int id, int maxBytes)
    {
        byte[] bytes = new byte[CheckedSize(id, maxBytes)];
        using var output = new MemoryStream(bytes);
        CopyTo(id, output, maxBytes);
        return bytes;
    }

    public void CopyTo(int id, Stream destination, long maxBytes)
    {
        long size = CheckedSize(id, maxBytes);
        var (main, data, offset) = _locations[id];
        using var guard = ReferenceEquals(main, data) ? null : main.Open();
        using var stream = data.Open();
        stream.Position = offset;
        RezArchiveReader.CopyExactly(stream, destination, size);
    }

    private sealed record Source(string Path, long Length, DateTime Modified)
    {
        public Source(FileInfo file) : this(file.FullName, file.Length, file.LastWriteTimeUtc) { }

        public FileStream Open()
        {
            RezArchiveDirectoryCache.RejectLinks(Path);
            var stream = File.OpenRead(Path);
            try
            {
                if (stream.Length != Length || File.GetLastWriteTimeUtc(stream.SafeFileHandle) != Modified)
                    throw new IOException("Resource changed. Refresh the index and select the resource again.");
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
    }
}
