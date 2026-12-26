using System.IO;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CFRezManager;

// Exports a self-contained Unity input bundle from exact REZ resource paths.
internal static class LithTechWorldBundleCommand
{
    private sealed record Entry(string name, string source, string texture, string template, string sha256, string archive,
        int alphaRef, string[]? frames = null, int frameRate = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? resolvedSource = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? inferredEvidence = null);
    private sealed record TextureAlias(string requested, string source, string sha256, string evidence);
    private sealed record TextureAliases(TextureAlias[] aliases);

    private static int ReadAlphaRef(byte[] bytes)
    {
        byte[] data = LzmaAloneDecoder.TryPrepareData(bytes) ?? throw new InvalidDataException("Invalid DTX compression.");
        if (data.Length < 36) throw new InvalidDataException("Invalid DTX header.");
        int first = BinaryPrimitives.ReadInt32LittleEndian(data);
        int version = first == 0 ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)) : first;
        if (version != -3 && version != -5) return -1;
        int offset = first == 0 ? 36 : 32;
        if (data.Length < offset + 128) throw new InvalidDataException("Invalid DTX command string.");
        string command = Encoding.ASCII.GetString(data, offset, 128).Split('\0')[0];
        var match = Regex.Match(command, @"(?:^|\s)AlphaRef\s+(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success && int.TryParse(match.Groups[1].Value, out int value) ? Math.Clamp(value, 0, 255) : -1;
    }

    public static bool IsInvocation(string[] args) =>
        args.Contains("--export-world-bundle", StringComparer.OrdinalIgnoreCase) ||
        args.Contains("--export-world-catalog", StringComparer.OrdinalIgnoreCase) ||
        args.Contains("--verify-world-textures", StringComparer.OrdinalIgnoreCase) ||
        args.Contains("--extract-world-catalog", StringComparer.OrdinalIgnoreCase) ||
        args.Contains("--inspect-client-fx", StringComparer.OrdinalIgnoreCase) ||
        args.Contains("--list-client-fx", StringComparer.OrdinalIgnoreCase) ||
        args.Contains("--search-rez-resource", StringComparer.OrdinalIgnoreCase) ||
        args.Contains("--extract-rez-resource", StringComparer.OrdinalIgnoreCase) ||
        args.Contains("--export-client-fx", StringComparer.OrdinalIgnoreCase) ||
        args.Contains("--export-client-fx-batch", StringComparer.OrdinalIgnoreCase);

    public static int Run(string[] args)
    {
        try
        {
            string Option(string key)
            {
                int i = Array.FindIndex(args, a => a.Equals(key, StringComparison.OrdinalIgnoreCase));
                if (i < 0 || i + 1 >= args.Length || args[i + 1].StartsWith("--"))
                    throw new ArgumentException("Missing " + key);
                return args[i + 1];
            }
            if (args.Contains("--export-world-catalog", StringComparer.OrdinalIgnoreCase))
                return LithTechWorldCatalog.Export(Option("--texture-archives"), Option("--output"));
            if (args.Contains("--verify-world-textures", StringComparer.OrdinalIgnoreCase))
                return LithTechWorldTextureAudit.Run(Option("--texture-archives"), Option("--manifest"),
                    Option("--project"), Option("--output"),
                    args.Contains("--raw-output", StringComparer.OrdinalIgnoreCase) ? Option("--raw-output") : null);
            if (args.Contains("--extract-world-catalog", StringComparer.OrdinalIgnoreCase))
                return LithTechWorldCatalog.Extract(Option("--texture-archives"), Option("--output"));
            if (args.Contains("--inspect-client-fx", StringComparer.OrdinalIgnoreCase))
                return LithTechClientFxExporter.Inspect(Option("--texture-archives"), Option("--query"), Option("--output"));
            if (args.Contains("--list-client-fx", StringComparer.OrdinalIgnoreCase))
                return LithTechClientFxExporter.List(Option("--texture-archives"), Option("--output"));
            if (args.Contains("--export-client-fx-batch", StringComparer.OrdinalIgnoreCase))
                return LithTechClientFxExporter.ExportBatch(Option("--texture-archives"), Option("--manifest"));
            if (args.Contains("--export-client-fx", StringComparer.OrdinalIgnoreCase))
                return LithTechClientFxExporter.Export(Option("--texture-archives"), Option("--query"),
                    Option("--output"), Option("--asset-root"), Option("--texture-output"),
                    args.Contains("--allow-missing", StringComparer.OrdinalIgnoreCase),
                    args.Contains("--resource-aliases", StringComparer.OrdinalIgnoreCase) ? Option("--resource-aliases") : null);
            if (args.Contains("--extract-rez-resource", StringComparer.OrdinalIgnoreCase))
            {
                var extractArchive = new RezArchiveReader().Read(Path.GetFullPath(Option("--archive")));
                string extractResource = Option("--resource").Replace('\\', '/').Trim('/');
                static IEnumerable<RezFileNode> ExtractFiles(RezDirectoryNode dir) => dir.Children.SelectMany(n => n switch
                {
                    RezFileNode f => new[] { f },
                    RezDirectoryNode d => ExtractFiles(d),
                    _ => Enumerable.Empty<RezFileNode>()
                });
                var extractMatches = ExtractFiles(extractArchive.Root).Where(f => f.FullPath.Equals(extractResource, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (extractMatches.Length != 1) throw new InvalidDataException($"Expected one resource '{extractResource}', found {extractMatches.Length}.");
                string output = Path.GetFullPath(Option("--output"));
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                using var source = RezArchiveReader.OpenFileRead(extractArchive, extractMatches[0]);
                using var destination = File.Create(output);
                source.CopyTo(destination);
                return 0;
            }
            if (args.Contains("--search-rez-resource", StringComparer.OrdinalIgnoreCase))
            {
                string directory = Option("--texture-archives");
                string[] queries = Option("--query").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                static IEnumerable<RezFileNode> SearchFiles(RezDirectoryNode dir) => dir.Children.SelectMany(n => n switch
                {
                    RezFileNode f => new[] { f },
                    RezDirectoryNode d => SearchFiles(d),
                    _ => Enumerable.Empty<RezFileNode>()
                });
                var searchMatches = new List<object>();
                var index = new RezArchiveReader();
                foreach (string path in RezArchivePaths.Enumerate(directory))
                    foreach (var file in SearchFiles(index.Read(path).Root))
                        if (queries.Any(q => file.FullPath.Contains(q, StringComparison.OrdinalIgnoreCase)))
                            searchMatches.Add(new { archive = Path.GetFileName(path), resource = file.FullPath, size = file.Size });
                File.WriteAllText(Path.GetFullPath(Option("--output")),
                    JsonSerializer.Serialize(searchMatches, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"Found {searchMatches.Count} resources.");
                return 0;
            }
            string archivePath = Path.GetFullPath(Option("--archive"));
            string resource = Option("--resource").Replace('\\', '/').Trim('/');
            string archiveDirectory = Option("--texture-archives");
            string bundle = Path.GetFullPath(Option("--output"));
            string textureOutput = Path.GetFullPath(Option("--texture-output"));
            string assetRoot = Option("--asset-root").Replace('\\', '/').TrimEnd('/');
            string outputWorldFile = args.Contains("--world-file", StringComparer.OrdinalIgnoreCase) ? Option("--world-file") : "World.dat";
            if (Path.GetFileName(outputWorldFile) != outputWorldFile || !outputWorldFile.EndsWith(".dat", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("--world-file must be a DAT filename.");
            if (!assetRoot.StartsWith("Assets/", StringComparison.Ordinal) || assetRoot.Split('/').Contains(".."))
                throw new ArgumentException("--asset-root must be a Unity Assets path.");

            var reader = new RezArchiveReader();
            var archive = reader.Read(archivePath);
            static IEnumerable<RezFileNode> Files(RezDirectoryNode dir) => dir.Children.SelectMany(n => n switch
            {
                RezFileNode f => new[] { f },
                RezDirectoryNode d => Files(d),
                _ => Enumerable.Empty<RezFileNode>()
            });
            var worldFile = Files(archive.Root).SingleOrDefault(f => f.FullPath.Equals(resource, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException("World resource not found: " + resource);
            byte[] raw;
            using (var stream = RezArchiveReader.OpenFileRead(archive, worldFile))
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                raw = buffer.ToArray();
            }
            byte[] data = LzmaAloneDecoder.TryPrepareData(raw, 512L * 1024 * 1024)
                ?? throw new InvalidDataException("World decompression failed.");
            var paths = ReadTexturePaths(data, out var surfaceEffects);
            var wanted = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            var explicitAliases = new Dictionary<string, TextureAlias>(StringComparer.OrdinalIgnoreCase);
            if (args.Contains("--world-texture-aliases", StringComparer.OrdinalIgnoreCase))
            {
                var manifest = JsonSerializer.Deserialize<TextureAliases>(File.ReadAllText(Option("--world-texture-aliases")))
                    ?? throw new InvalidDataException("Invalid world texture alias manifest.");
                static bool ValidPath(string p) => !string.IsNullOrWhiteSpace(p) && !p.Contains('\\') &&
                    !p.StartsWith('/') && !p.Contains(':') && p.Split('/').All(s => s.Length > 0 && s != "." && s != "..");
                foreach (var alias in manifest.aliases ?? throw new InvalidDataException("Missing aliases."))
                {
                    if (!ValidPath(alias.requested) || !ValidPath(alias.source) ||
                        !Path.GetExtension(alias.requested).Equals(".dtx", StringComparison.OrdinalIgnoreCase) ||
                        !Path.GetExtension(alias.source).Equals(".dtx", StringComparison.OrdinalIgnoreCase) ||
                        alias.sha256?.Length != 64 || !alias.sha256.All(Uri.IsHexDigit) ||
                        string.IsNullOrWhiteSpace(alias.evidence) || !explicitAliases.TryAdd(alias.requested, alias))
                        throw new InvalidDataException("Invalid or duplicate world texture alias: " + alias.requested);
                }
            }
            var aliasSources = explicitAliases.Values.Select(a => a.source).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matches = new Dictionary<string, List<(RezArchive archive, RezFileNode file)>>(StringComparer.OrdinalIgnoreCase);
            // Some source names omit an underscore. Only accept a unique full-path variant.
            static string WithoutUnderscores(string path) => path.Replace("_", "");
            var variants = paths.GroupBy(WithoutUnderscores, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
            var aliases = new Dictionary<string, List<(RezArchive archive, RezFileNode file)>>(StringComparer.OrdinalIgnoreCase);
            var archives = new[] { archivePath }.Concat(RezArchivePaths.Enumerate(archiveDirectory))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (string path in archives)
            {
                var current = path.Equals(archivePath, StringComparison.OrdinalIgnoreCase) ? archive : reader.Read(path);
                foreach (var file in Files(current.Root))
                {
                    string full = file.FullPath.Replace('\\', '/').Trim('/');
                    if (wanted.Contains(full) || aliasSources.Contains(full))
                    {
                        if (!matches.TryGetValue(full, out var list)) matches.Add(full, list = new());
                        list.Add((current, file));
                    }
                    if (variants.TryGetValue(WithoutUnderscores(full), out var names))
                    {
                        foreach (string name in names)
                        {
                            if (string.Equals(name, full, StringComparison.OrdinalIgnoreCase)) continue;
                            if (!aliases.TryGetValue(name, out var list)) aliases.Add(name, list = new());
                            list.Add((current, file));
                        }
                    }
                }
            }
            foreach (var alias in aliases)
            {
                if (matches.ContainsKey(alias.Key)) continue;
                var distinct = alias.Value.Select(v => v.file.FullPath.Replace('\\', '/').Trim('/'))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (distinct.Length == 1) matches.Add(alias.Key, alias.Value);
            }
            var inferred = new Dictionary<string, TextureAlias>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                if (matches.ContainsKey(path) || !explicitAliases.TryGetValue(path, out var alias)) continue;
                if (!matches.TryGetValue(alias.source, out var candidates))
                    throw new FileNotFoundException("World texture alias source missing: " + alias.source);
                matches.Add(path, candidates);
                inferred.Add(path, alias);
            }
            var resolved = new List<(string path, string name, byte[] bytes, string hash, string archive, string? source)>();
            var missingTextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool allowMissingTextures = args.Contains("--allow-missing-textures", StringComparer.OrdinalIgnoreCase);
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                if (!matches.TryGetValue(path, out var candidates))
                {
                    if (!allowMissingTextures) throw new FileNotFoundException("Missing exact texture resource: " + path);
                    missingTextures.Add(path);
                    candidates = new();
                }
                byte[]? selected = null;
                string? hash = null, selectedArchive = null;
                foreach (var candidate in candidates)
                {
                    using var stream = RezArchiveReader.OpenFileRead(candidate.archive, candidate.file);
                    using var buffer = new MemoryStream();
                    stream.CopyTo(buffer);
                    byte[] bytes = buffer.ToArray();
                    string digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                    if (inferred.TryGetValue(path, out var alias) && !digest.Equals(alias.sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("World texture alias source changed: " + alias.source);
                    if (hash != null && hash != digest)
                        throw new InvalidDataException("Conflicting copies of " + path + ". Supply a texture directory with the intended archive set.");
                    if (selected == null) { selected = bytes; hash = digest; selectedArchive = Path.GetFileName(candidate.archive.FilePath); }
                }
                string name = new string(Path.GetFileNameWithoutExtension(path).Select(c =>
                    char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray());
                if (!usedNames.Add(name))
                {
                    name += "_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..8].ToLowerInvariant();
                    if (!usedNames.Add(name)) throw new InvalidDataException("Texture name collision: " + path);
                }
                string? actualSource = candidates.Count == 0 ? null : candidates[0].file.FullPath.Replace('\\', '/').Trim('/');
                if (string.Equals(actualSource, path, StringComparison.OrdinalIgnoreCase)) actualSource = null;
                resolved.Add((path, name, selected ?? Array.Empty<byte>(), hash ?? "", selectedArchive ?? "", actualSource));
            }
            var sprites = new Dictionary<string, LithTechSpriteDocument>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in resolved.Where(i => i.bytes.Length > 0 && i.path.EndsWith(".spr", StringComparison.OrdinalIgnoreCase)))
            {
                if (!LithTechSpriteDecoder.TryDecode(item.bytes, item.path, out var sprite, out var error) || sprite == null)
                    throw new InvalidDataException(error ?? ("Invalid sprite: " + item.path));
                sprites.Add(item.path, sprite);
            }
            var frameBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var framePaths = sprites.Values.SelectMany(s => s.FramePaths).Select(p => p.Replace('\\', '/').Trim('/'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (framePaths.Count > 0)
            {
                foreach (string archiveFile in archives)
                {
                    var current = archiveFile.Equals(archivePath, StringComparison.OrdinalIgnoreCase) ? archive : reader.Read(archiveFile);
                    foreach (var file in Files(current.Root))
                    {
                        string path = file.FullPath.Replace('\\', '/').Trim('/');
                        if (!framePaths.Contains(path)) continue;
                        using var stream = RezArchiveReader.OpenFileRead(current, file);
                        using var buffer = new MemoryStream();
                        stream.CopyTo(buffer);
                        byte[] bytes = buffer.ToArray();
                        if (frameBytes.TryGetValue(path, out var previous) && !previous.AsSpan().SequenceEqual(bytes))
                            throw new InvalidDataException("Conflicting sprite frame: " + path);
                        frameBytes[path] = bytes;
                    }
                }
                foreach (string path in framePaths)
                    if (!frameBytes.ContainsKey(path))
                    {
                        if (!allowMissingTextures) throw new FileNotFoundException("Missing sprite frame: " + path);
                        missingTextures.Add(path);
                        frameBytes[path] = Array.Empty<byte>();
                    }
            }
            // A visible diagnostic texture keeps incomplete scenes identifiable.
            byte[] checker = new byte[16 * 16 * 4];
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    int i = (y * 16 + x) * 4;
                    bool magenta = ((x / 4 + y / 4) & 1) == 0;
                    checker[i] = checker[i + 2] = magenta ? (byte)255 : (byte)32;
                    checker[i + 1] = 0; checker[i + 3] = 255;
                }
            BitmapSource placeholder = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, checker, 64);
            BitmapSource Decode(byte[] bytes, string path) => bytes.Length == 0 ? placeholder :
                DtxThumbnailDecoder.TryDecodeOriginal(bytes) as BitmapSource
                ?? throw new InvalidDataException("DTX decode failed: " + path);
            // Decode every frame before writing the bundle.
            var images = resolved.Select(item => sprites.TryGetValue(item.path, out var sprite)
                ? sprite.FramePaths.Select(p => Decode(frameBytes[p.Replace('\\', '/').Trim('/')], p)).ToArray()
                : new[] { Decode(item.bytes, item.path) }).ToArray();
            Directory.CreateDirectory(bundle);
            Directory.CreateDirectory(textureOutput);
            WriteIfChanged(Path.Combine(bundle, outputWorldFile), data);
            var entries = new List<Entry>();
            for (int i = 0; i < resolved.Count; i++)
            {
                var item = resolved[i];
                var frameNames = new List<string>();
                for (int frame = 0; frame < images[i].Length; frame++)
                {
                    string fileName = item.name + (frame == 0 ? "" : "__" + frame.ToString("D4")) + ".png";
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(images[i][frame]));
                    using var output = new MemoryStream();
                    encoder.Save(output);
                    WriteIfChanged(Path.Combine(textureOutput, fileName), output.ToArray());
                    frameNames.Add(assetRoot + "/" + fileName);
                }
                bool animated = sprites.TryGetValue(item.path, out var sprite);
                byte[] alphaSource = animated ? frameBytes[sprite!.FramePaths[0].Replace('\\', '/').Trim('/')] : item.bytes;
                entries.Add(new Entry(item.name, item.path, frameNames[0], "", item.hash, item.archive,
                    alphaSource.Length > 0 ? ReadAlphaRef(alphaSource) : -1,
                    animated ? frameNames.ToArray() : null, animated ? sprite!.FrameRate : 0, item.source,
                    inferred.TryGetValue(item.path, out var alias) ? alias.evidence : null));
            }
            var options = new JsonSerializerOptions { WriteIndented = true };
            WriteIfChanged(Path.Combine(bundle, "materials.json"), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { entries }, options)));
            WriteIfChanged(Path.Combine(bundle, "world.json"), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
                version = 85, resource, archive = Path.GetFileName(archivePath),
                worldSha256 = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), textures = entries.Count,
                effectNames = ReadEffectNames(data), missingTextures = missingTextures.OrderBy(p => p).ToArray(),
                surfaceEffects
            }, options)));
            Console.WriteLine($"Exported {resource}: {entries.Count} textures -> {bundle}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    static void WriteIfChanged(string path, byte[] bytes)
    {
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return;
        File.WriteAllBytes(path, bytes);
    }

    static string[] ReadEffectNames(byte[] data)
    {
        using var reader = new BinaryReader(new MemoryStream(data), Encoding.ASCII);
        string ReadString()
        {
            int length = reader.ReadUInt16();
            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length) throw new EndOfStreamException();
            return Encoding.ASCII.GetString(bytes).TrimEnd('\0');
        }
        reader.BaseStream.Position = 4;
        uint offset = reader.ReadUInt32();
        if (offset < 60 || offset >= data.Length) throw new InvalidDataException("Invalid object offset.");
        reader.BaseStream.Position = offset;
        uint count = reader.ReadUInt32();
        if (count > 1_000_000) throw new InvalidDataException("Invalid object count.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (uint i = 0; i < count; i++)
        {
            int length = reader.ReadUInt16();
            long end = reader.BaseStream.Position + length;
            string type = ReadString();
            uint properties = reader.ReadUInt32();
            if (properties > 1_000_000) throw new InvalidDataException("Invalid property count.");
            for (uint j = 0; j < properties; j++)
            {
                string name = ReadString();
                reader.ReadByte(); reader.ReadUInt32();
                int size = reader.ReadUInt16();
                byte[] value = reader.ReadBytes(size);
                if (value.Length != size) throw new EndOfStreamException();
                if (type == "SpecialFX" && name == "FxName" && size >= 2)
                {
                    int chars = BinaryPrimitives.ReadUInt16LittleEndian(value);
                    if (chars > size - 2) throw new InvalidDataException("Invalid effect name.");
                    string effect = Encoding.ASCII.GetString(value, 2, chars).TrimEnd('\0');
                    if (effect.Length > 0) names.Add(effect);
                }
            }
            if (reader.BaseStream.Position != end) throw new InvalidDataException("Invalid object record.");
        }
        return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static HashSet<string> ReadTexturePaths(byte[] data, out string[] surfaceEffects)
    {
        using var r = new BinaryReader(new MemoryStream(data), Encoding.ASCII);
        void Skip(long n)
        {
            if (n < 0 || n > r.BaseStream.Length - r.BaseStream.Position) throw new EndOfStreamException();
            r.BaseStream.Position += n;
        }
        int Count()
        {
            uint n = r.ReadUInt32();
            if (n > 16_000_000) throw new InvalidDataException("Invalid world count.");
            return (int)n;
        }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var utf8 = new UTF8Encoding(false, true);
        var gbk = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        string Str()
        {
            int n = r.ReadUInt16();
            byte[] bytes = r.ReadBytes(n);
            if (bytes.Length != n) throw new EndOfStreamException();
            // World section metadata can contain UTF-8 labels as well as ASCII paths.
            string value;
            try { value = utf8.GetString(bytes); }
            catch (DecoderFallbackException)
            {
                try { value = gbk.GetString(bytes); }
                catch (DecoderFallbackException) { value = Encoding.Latin1.GetString(bytes); }
            }
            return value.TrimEnd('\0');
        }
        void Group()
        {
            Str(); Skip(12); Skip(Count());
            int sections = Count();
            for (int i = 0; i < sections; i++)
            {
                int maps = Count();
                for (int j = 0; j < maps; j++) { Skip(16); Skip(Count()); }
            }
        }
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var effects = new HashSet<string>(StringComparer.Ordinal);
        void Node()
        {
            Skip(24);
            int sections = Count();
            for (int i = 0; i < sections; i++)
            {
                string a = Str(), b = Str();
                int shader = r.ReadByte();
                Count(); string effect = Str(); Skip(8); Skip(Count());
                if (effect.Length > 0 || b.Length > 0) effects.Add(shader + ":" + effect + ":" + b);
                if (shader is 1 or 4 or 8 or 9)
                {
                    if (a.Length > 0) paths.Add(a.Replace('\\', '/').Trim('/'));
                    if (shader is 8 or 9 && b.EndsWith(".dtx", StringComparison.OrdinalIgnoreCase))
                        paths.Add(b.Replace('\\', '/').Trim('/'));
                }
            }
            Skip((long)Count() * 68); Skip((long)Count() * 16);
            int portals = Count();
            for (int i = 0; i < portals; i++) { Skip(r.ReadByte() * 12L); Skip(16); }
            int occluders = Count();
            for (int i = 0; i < occluders; i++) { Skip(r.ReadByte() * 12L); Skip(20); }
            int groups = Count();
            for (int i = 0; i < groups; i++) Group();
            Skip(9);
        }
        if (r.ReadUInt32() != 85) throw new InvalidDataException("Expected world v85.");
        Skip(20);
        uint offset = r.ReadUInt32();
        if (offset < 60 || offset >= data.Length) throw new InvalidDataException("Invalid render offset.");
        r.BaseStream.Position = offset;
        int nodes = Count();
        for (int i = 0; i < nodes; i++) Node();
        int models = Count();
        for (int i = 0; i < models; i++)
        {
            Str();
            int children = Count();
            for (int j = 0; j < children; j++) Node();
            if (Count() != 0) throw new InvalidDataException("Nested world models are unsupported.");
        }
        surfaceEffects = effects.OrderBy(s => s, StringComparer.Ordinal).ToArray();
        return paths;
    }
}
