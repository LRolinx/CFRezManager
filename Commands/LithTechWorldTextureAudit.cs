using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CFRezManager;

// Compare exported PNG pixels with the DTX files named by the world manifests.
internal static class LithTechWorldTextureAudit
{
    private sealed record Entry(string source, string? resolvedSource, string sha256, string archive, string texture,
        string[]? frames = null, int frameRate = 0);
    private sealed record Failure(string texture, string source, string reason);
    private sealed record Pixels(int width, int height, string sha256);

    static IEnumerable<RezFileNode> Files(RezDirectoryNode dir) => dir.Children.SelectMany(n => n switch
    {
        RezFileNode f => new[] { f },
        RezDirectoryNode d => Files(d),
        _ => Enumerable.Empty<RezFileNode>()
    });

    static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    static Pixels ReadPixels(BitmapSource image)
    {
        BitmapSource converted = image.Format == PixelFormats.Bgra32 ? image :
            new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int stride = checked(converted.PixelWidth * 4);
        byte[] data = new byte[checked(stride * converted.PixelHeight)];
        converted.CopyPixels(data, stride, 0);
        return new Pixels(converted.PixelWidth, converted.PixelHeight, Hash(data));
    }

    static Pixels ReadPng(string root, string texture)
    {
        string path = Path.GetFullPath(Path.Combine(root, texture));
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Texture outside project");
        using var stream = File.OpenRead(path);
        var png = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return ReadPixels(png.Frames[0]);
    }

    static byte[] ReadFile(RezArchive archive, RezFileNode file)
    {
        using var stream = RezArchiveReader.OpenFileRead(archive, file);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    // Different REZ directories can contain archives with the same filename.
    // Resolve the resource by its recorded content hash.
    static byte[] ReadSource(Entry entry, Dictionary<string, string[]> archivePaths,
        Dictionary<string, (RezArchive archive, Dictionary<string, RezFileNode> files)> cache)
    {
        if (!archivePaths.TryGetValue(entry.archive, out var paths))
            throw new FileNotFoundException("Missing archive: " + entry.archive);
        string source = entry.resolvedSource ?? entry.source;
        foreach (string path in paths)
        {
            if (!cache.TryGetValue(path, out var indexed))
            {
                var archive = new RezArchiveReader().Read(path);
                var files = Files(archive.Root).ToDictionary(f => f.FullPath.Replace('\\', '/').Trim('/'),
                    StringComparer.OrdinalIgnoreCase);
                indexed = (archive, files);
                cache.Add(path, indexed);
            }
            if (!indexed.files.TryGetValue(source, out var file)) continue;
            byte[] bytes = ReadFile(indexed.archive, file);
            if (Hash(bytes).Equals(entry.sha256, StringComparison.OrdinalIgnoreCase)) return bytes;
        }
        throw new InvalidDataException("Source missing or hash mismatch: " + source);
    }

    static int RunSprites(Entry[] entries, Dictionary<string, string[]> archivePaths, string root, string output, string? rawOutput)
    {
        var reader = new RezArchiveReader();
        if (rawOutput != null) Directory.CreateDirectory(rawOutput);
        var failures = new List<Failure>();
        var sprites = new List<(Entry entry, string[] paths)>();
        foreach (var group in entries.GroupBy(e => e.archive, StringComparer.OrdinalIgnoreCase))
        {
            var cache = new Dictionary<string, (RezArchive, Dictionary<string, RezFileNode>)>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in group)
            {
                try
                {
                    byte[] bytes = ReadSource(entry, archivePaths, cache);
                    if (!LithTechSpriteDecoder.TryDecode(bytes, entry.source, out var sprite, out var error) || sprite == null)
                        throw new InvalidDataException(error ?? "SPR decode failed");
                    if (entry.frames == null || entry.frames.Length != sprite.FrameCount ||
                        entry.frames[0] != entry.texture || entry.frameRate != sprite.FrameRate)
                        throw new InvalidDataException("Sprite frame count or rate mismatch");
                    sprites.Add((entry, sprite.FramePaths.Select(p => p.Replace('\\', '/').Trim('/')).ToArray()));
                }
                catch (Exception ex) { failures.Add(new Failure(entry.texture, entry.source, ex.Message)); }
            }
        }
        var wanted = sprites.SelectMany(s => s.paths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var frames = new Dictionary<string, (string hash, Pixels pixels)>(StringComparer.OrdinalIgnoreCase);
        var frameErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string archivePath in archivePaths.Values.SelectMany(p => p))
        {
            var archive = reader.Read(archivePath);
            foreach (var file in Files(archive.Root))
            {
                string path = file.FullPath.Replace('\\', '/').Trim('/');
                if (!wanted.Contains(path)) continue;
                try
                {
                    byte[] bytes = ReadFile(archive, file);
                    string hash = Hash(bytes);
                    if (rawOutput != null)
                    {
                        string rawPath = Path.Combine(rawOutput, hash + ".dtx");
                        if (!File.Exists(rawPath)) File.WriteAllBytes(rawPath, bytes);
                    }
                    if (frames.TryGetValue(path, out var old))
                    {
                        if (old.hash != hash) throw new InvalidDataException("Conflicting sprite frame");
                        continue;
                    }
                    var image = DtxThumbnailDecoder.TryDecodeOriginal(bytes) as BitmapSource
                        ?? throw new InvalidDataException("Sprite frame decode failed");
                    frames.Add(path, (hash, ReadPixels(image)));
                }
                catch (Exception ex) { frameErrors[path] = ex.Message; }
            }
        }
        int checkedCount = 0;
        var frameSources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (entry, paths) in sprites)
        {
            try
            {
                for (int i = 0; i < paths.Length; i++)
                {
                    if (frameErrors.TryGetValue(paths[i], out string? error)) throw new InvalidDataException(error + ": " + paths[i]);
                    if (!frames.TryGetValue(paths[i], out var frame)) throw new FileNotFoundException("Sprite frame missing: " + paths[i]);
                    if (ReadPng(root, entry.frames![i]) != frame.pixels)
                        throw new InvalidDataException("Sprite frame pixels differ: " + paths[i]);
                    frameSources[entry.frames[i]] = frame.hash;
                }
                checkedCount++;
            }
            catch (Exception ex) { failures.Add(new Failure(entry.texture, entry.source, ex.Message)); }
        }
        File.WriteAllText(output, JsonSerializer.Serialize(new { checkedCount, failures, frameSources },
            new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Sprite audit: {checkedCount} passed, {failures.Count} failed.");
        return failures.Count == 0 ? 0 : 2;
    }

    public static int Run(string archives, string manifest, string project, string output, string? rawOutput)
    {
        var entries = JsonSerializer.Deserialize<Entry[]>(File.ReadAllText(manifest))
            ?? throw new InvalidDataException("Invalid texture manifest.");
        var archivePaths = RezArchivePaths.Enumerate(archives).GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key!, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        var failures = new List<Failure>();
        int checkedCount = 0;
        string root = Path.GetFullPath(project).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (entries.Length > 0 && entries.All(e => e.source.EndsWith(".spr", StringComparison.OrdinalIgnoreCase)))
            return RunSprites(entries, archivePaths, root, output, rawOutput);
        if (entries.Any(e => e.source.EndsWith(".spr", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Audit SPR and DTX entries separately.");
        if (rawOutput != null) Directory.CreateDirectory(rawOutput);
        foreach (var group in entries.GroupBy(e => e.archive, StringComparer.OrdinalIgnoreCase))
        {
            var cache = new Dictionary<string, (RezArchive, Dictionary<string, RezFileNode>)>(StringComparer.OrdinalIgnoreCase);
            foreach (var resource in group.GroupBy(e => e.resolvedSource ?? e.source, StringComparer.OrdinalIgnoreCase))
            {
                Pixels? reference = null;
                string? error = null;
                try
                {
                    byte[] bytes = ReadSource(resource.First(), archivePaths, cache);
                    string hash = Hash(bytes);
                    if (resource.Any(e => e.sha256 != hash)) throw new InvalidDataException("Source hash mismatch");
                    if (rawOutput != null)
                    {
                        string path = Path.Combine(rawOutput, hash + ".dtx");
                        if (!File.Exists(path)) File.WriteAllBytes(path, bytes);
                    }
                    var image = DtxThumbnailDecoder.TryDecodeOriginal(bytes) as BitmapSource
                        ?? throw new InvalidDataException("DTX decode failed");
                    reference = ReadPixels(image);
                }
                catch (Exception ex) { error = ex.Message; }
                foreach (var entry in resource)
                {
                    try
                    {
                        if (error != null) throw new InvalidDataException(error);
                        if (ReadPng(root, entry.texture) != reference) throw new InvalidDataException("PNG pixels differ from DTX");
                        checkedCount++;
                    }
                    catch (Exception ex) { failures.Add(new Failure(entry.texture, entry.source, ex.Message)); }
                }
            }
        }
        File.WriteAllText(output, JsonSerializer.Serialize(new { checkedCount, failures },
            new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Texture audit: {checkedCount} passed, {failures.Count} failed.");
        return failures.Count == 0 ? 0 : 2;
    }
}
