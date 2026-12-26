using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace CFRezManager;

internal static class LithTechClientFxExporter
{
    private sealed record Property(string name, int type, string data);
    private sealed record Key(float time, float[] value);
    private sealed record Mesh(float[] vertices, float[] uv, int[] triangles, string[] frames, float fps);
    private sealed record Element(string type, string name, float duration, string facing, string blend,
        float[] rotationRate, float[] offset, float[] normal, int[] spriteSize, Key[] scale, Key[] color, string[] frames, float fps,
        Mesh[] meshes, Property[] properties);
    private sealed record Effect(string name, Element[] elements, bool complete, string[] limitations);
    private sealed record SourceElement(string type, string name, float duration, Property[] properties);
    private sealed record CatalogGroup(string name, float duration, int elementCount);
    private sealed record ResourceAlias(string requested, string source, string sha256, string evidence);
    private sealed record AliasManifest(ResourceAlias[] aliases);
    private sealed record BatchEntry(string query, string output, string assetRoot, string textureOutput);
    private static readonly int[] Sizes = [128, 4, 4, 128, 12, 16, 8, 128];

    public static int List(string directory, string output)
    {
        byte[] fxf = new Resolver(directory).Read(["ClientFX/CLIENTFX.FXF"])["ClientFX/CLIENTFX.FXF"];
        var groups = new List<CatalogGroup>();
        ReadEffects(fxf, [], groups);
        var path = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Write(path, JsonSerializer.SerializeToUtf8Bytes(new {
            source = "ClientFX/CLIENTFX.FXF",
            sourceSha256 = Convert.ToHexString(SHA256.HashData(fxf)).ToLowerInvariant(),
            groups
        }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    public static int Inspect(string directory, string query, string output)
    {
        string[] names = query.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        byte[] fxf = new Resolver(directory).Read(["ClientFX/CLIENTFX.FXF"])["ClientFX/CLIENTFX.FXF"];
        var effects = ReadEffects(fxf, names);
        string path = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new { effects, missing = names.Where(n => !effects.ContainsKey(n)) },
            new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    public static int Export(string directory, string query, string output, string assetRoot, string textureOutput,
        bool allowMissing = false, string? aliasFile = null) =>
        ExportCore(directory, query, output, assetRoot, textureOutput, allowMissing, aliasFile, null, null);

    public static int ExportBatch(string directory, string manifest)
    {
        var entries = JsonSerializer.Deserialize<BatchEntry[]>(File.ReadAllText(manifest))
            ?? throw new InvalidDataException("Invalid FX batch manifest.");
        static string[] Names(string query) => query.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var names = entries.SelectMany(e => Names(e.query)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        byte[] fxf = new Resolver(directory).Read(["ClientFX/CLIENTFX.FXF"])["ClientFX/CLIENTFX.FXF"];
        var definitions = ReadEffects(fxf, names);
        int failures = 0;
        foreach (var entry in entries)
        {
            try
            {
                ExportCore(directory, entry.query, entry.output, entry.assetRoot, entry.textureOutput,
                    true, null, fxf, definitions);
                Console.WriteLine("Exported " + entry.output);
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine(entry.output + ": " + ex.Message);
            }
        }
        return failures == 0 ? 0 : 2;
    }

    private static int ExportCore(string directory, string query, string output, string assetRoot, string textureOutput,
        bool allowMissing, string? aliasFile, byte[]? sourceFxf, Dictionary<string, SourceElement[]>? definitions)
    {
        if (!assetRoot.StartsWith("Assets/", StringComparison.Ordinal) || assetRoot.Replace('\\', '/').Split('/').Contains(".."))
            throw new ArgumentException("Invalid Unity asset root.");
        string[] names = query.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0 || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length ||
            names.Any(n => n.Any(c => !char.IsLetterOrDigit(c) && c != '_' && c != '-')))
            throw new ArgumentException("Invalid effect names.");
        string outputPath = Path.GetFullPath(output);
        string textureDir = Path.GetFullPath(textureOutput);
        var resolver = new Resolver(directory);
        var aliases = new Dictionary<string, ResourceAlias>(StringComparer.OrdinalIgnoreCase);
        if (aliasFile != null)
        {
            var manifest = JsonSerializer.Deserialize<AliasManifest>(File.ReadAllText(aliasFile))
                ?? throw new InvalidDataException("Invalid resource alias manifest.");
            static bool ValidPath(string p) => !string.IsNullOrWhiteSpace(p) && !p.Contains('\\') &&
                !p.StartsWith('/') && !p.Contains(':') && p.Split('/').All(s => s.Length > 0 && s != "." && s != "..");
            foreach (var alias in manifest.aliases ?? throw new InvalidDataException("Missing aliases."))
            {
                if (!ValidPath(alias.requested) || !ValidPath(alias.source) ||
                    !new[] { ".DTX", ".SPR", ".LTB" }.Contains(Path.GetExtension(alias.requested), StringComparer.OrdinalIgnoreCase) ||
                    !Path.GetExtension(alias.requested).Equals(Path.GetExtension(alias.source), StringComparison.OrdinalIgnoreCase) ||
                    alias.sha256?.Length != 64 || !alias.sha256.All(Uri.IsHexDigit) ||
                    string.IsNullOrWhiteSpace(alias.evidence) || !aliases.TryAdd(alias.requested, alias))
                    throw new InvalidDataException("Invalid or duplicate resource alias: " + alias.requested);
            }
        }
        var usedAliases = new Dictionary<string, ResourceAlias>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, byte[]> ReadResources(IEnumerable<string> paths)
        {
            string[] requested = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var found = resolver.Read(requested, allowMissing: true);
            var substitutions = requested.Where(p => !found.ContainsKey(p) && aliases.ContainsKey(p))
                .Select(p => aliases[p]).ToArray();
            var sources = resolver.Read(substitutions.Select(a => a.source), allowMissing: true);
            foreach (var alias in substitutions)
            {
                if (!sources.TryGetValue(alias.source, out var bytes) ||
                    !Convert.ToHexString(SHA256.HashData(bytes)).Equals(alias.sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Resource alias source missing or changed: " + alias.source);
                found.Add(alias.requested, bytes);
                usedAliases[alias.requested] = alias;
            }
            return found;
        }
        byte[] fxf = sourceFxf ?? resolver.Read(["ClientFX/CLIENTFX.FXF"])["ClientFX/CLIENTFX.FXF"];
        var sources = definitions == null ? ReadEffects(fxf, names) :
            names.Where(definitions.ContainsKey).ToDictionary(n => n, n => definitions[n], StringComparer.OrdinalIgnoreCase);
        static bool Supported(SourceElement e)
        {
            string type = e.type.Split(';')[0];
            string facing = e.properties.FirstOrDefault(p => p.name == "Facing") is { } f ? Value(f).Split(',')[0] : "";
            return type is "ParticleSystem" or "ModelParticleSystem" or "FlareSpriteFX" or "DynaLight" or "Null" or "CamJitter" ||
                (type == "Sprite" && facing is "0" or "1" or "2") ||
                (type == "LTBModel" && facing is "0" or "1" or "2");
        }
        var missing = names.Where(n => !sources.ContainsKey(n) || !sources[n].All(Supported)).ToList();
        if (missing.Count > 0 && !allowMissing)
            throw new InvalidDataException("Missing or unsupported client effects: " + string.Join(", ", missing));
        var unsupported = missing.Select(name => new
        {
            name,
            found = sources.ContainsKey(name),
            elements = sources.TryGetValue(name, out var elements)
                ? elements.Select(e => new
                {
                    e.type, e.name, e.duration,
                    facing = e.properties.FirstOrDefault(p => p.name == "Facing") is { } facing ? Value(facing) : "",
                    properties = e.properties
                }).ToArray()
                : []
        }).ToArray();
        names = names.Where(n => sources.TryGetValue(n, out var es) && es.Any(Supported)).ToArray();
        var references = names.SelectMany(n => sources[n]).Where(Supported).SelectMany(e => e.properties)
            .Where(p => p.type == 7 && (p.name == "Model" || p.name == "Sprite" || p.name == "Texture" || p.name == "RenderStyle0" ||
                Enumerable.Range(0, 5).Any(i => p.name == "SpriteSkin" + i || p.name == "Skin" + i)))
            .Select(p => Reference(Value(p))).Where(p => p != null).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var assets = ReadResources(references);
        var sprites = new Dictionary<string, (float fps, string[] frames)>(StringComparer.OrdinalIgnoreCase);
        foreach (string reference in references.Where(p => p.EndsWith(".SPR", StringComparison.OrdinalIgnoreCase) && assets.ContainsKey(p)))
        {
            byte[] data = Prepare(assets[reference]);
            using var r = new BinaryReader(new MemoryStream(data), Encoding.ASCII);
            int count = checked((int)r.ReadUInt32());
            float fps = r.ReadUInt32();
            if (count <= 0 || count > 4096 || fps <= 0) throw new InvalidDataException("Invalid sprite: " + reference);
            r.ReadUInt32(); r.ReadUInt32(); r.ReadUInt32();
            var frames = new string[count];
            for (int i = 0; i < count; i++)
            {
                int size = r.ReadUInt16();
                frames[i] = Encoding.ASCII.GetString(r.ReadBytes(size)).Replace('\\', '/').Trim('/');
            }
            if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("Unsupported sprite trailer: " + reference);
            sprites.Add(reference, (fps, frames));
        }
        var framePaths = sprites.Values.SelectMany(s => s.frames)
            .Concat(references.Where(p => p.EndsWith(".DTX", StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var textures = ReadResources(framePaths);
        var frameAssets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var frameSizes = new Dictionary<string, (int width, int height)>(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(textureDir);
        foreach (string path in framePaths)
        {
            if (!textures.ContainsKey(path)) continue;
            var image = DtxThumbnailDecoder.TryDecodeOriginal(textures[path]) as BitmapSource
                ?? throw new InvalidDataException("Cannot decode " + path);
            frameSizes[path] = (image.PixelWidth, image.PixelHeight);
            string filename = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..12] + ".png";
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            Write(Path.Combine(textureDir, filename), buffer.ToArray());
            frameAssets[path] = assetRoot.TrimEnd('/') + "/Textures/" + filename;
        }
        var effects = new List<Effect>();
        foreach (string name in names)
        {
            var elements = new List<Element>();
            var limitations = new List<string>();
            bool complete = sources[name].All(Supported);
            limitations.AddRange(sources[name].Where(e => !Supported(e)).Select(e => e.type + ": unsupported element"));
            // Invisible anchors are appended so existing visual element indices remain stable.
            foreach (var source in sources[name].Where(Supported).OrderBy(e => e.type.Split(';')[0] == "Null" ? 1 : 0))
            {
                string type = source.type.Split(';')[0];
                var props = source.properties;
                Property? P(string key) => props.FirstOrDefault(p => p.name == key);
                float[] Vector(string key, float[] fallback) => P(key) is { } p && p.type == 4
                    ? Floats(Convert.FromBase64String(p.data)) : fallback;
                string Text(string key) => P(key) is { } p ? Value(p) : "";
                int Choice(string key) => int.TryParse(Text(key).Split(',')[0], out int n) ? n : 0;
                bool Nonzero(string key) => P(key) is { } p && p.type is 2 or 4 &&
                    Floats(Convert.FromBase64String(p.data)).Any(v => float.IsFinite(v) && v != 0);
                void Limit(string reason) { complete = false; limitations.Add(type + ": " + reason); }
                if (props.Where(p => p.type == 7).Select(p => Reference(Value(p))).Where(p => p != null).Any(p =>
                    usedAliases.ContainsKey(p!) || (sprites.TryGetValue(p!, out var s) && s.frames.Any(usedAliases.ContainsKey))))
                    Limit("inferred resource alias");
                if (Choice("Refraction_OnOff") != 0) Limit("refraction");
                if (Choice("CastVisibleRay") != 0) Limit("visibility ray");
                if (Choice("BlendMode") > 1) Limit("multiply blending");
                if (type != "CamJitter" && Nonzero("MaxStartOffset")) Limit("start offset");
                if (type == "Null")
                {
                    if (!string.IsNullOrEmpty(Text("AttachName")) || Nonzero("RotateAdd"))
                        Limit("null attachment or rotation");
                    elements.Add(new Element(type, source.type, source.duration, "", "", Vector("RotateAdd", [0, 0, 0]),
                        Vector("Offset", [0, 0, 0]), [0, 0, 1], [], [], [], [], 1, [], props));
                    continue;
                }
                if (type is "ParticleSystem" or "ModelParticleSystem")
                {
                    if (Choice("CollideModels") != 0) Limit("model collisions");
                    if (Choice("LightParticles") != 0) Limit("particle lighting");
                    // The client selects splat particles only when an effect name is present.
                    if (Nonzero("SplatPercent") && !string.IsNullOrEmpty(Text("SplatEffect")))
                        Limit("particle splats");
                }
                if (type is "LTBModel" or "ModelParticleSystem")
                {
                    if (!string.IsNullOrEmpty(Text("AniName"))) Limit("model animation");
                    if (type == "ModelParticleSystem" && new[] { "MinAngularVelocity", "MaxAngularVelocity" }.Any(key =>
                        P(key) is { type: 4 } p && (Convert.FromBase64String(p.data).Length != 12 ||
                        Floats(Convert.FromBase64String(p.data)).Any(v => !float.IsFinite(v))))) Limit("3D particle rotation");
                    if (type == "LTBModel" && (Nonzero("MinAngularVelocity") && P("MinAngularVelocity")?.type == 4 ||
                        Nonzero("MaxAngularVelocity") && P("MaxAngularVelocity")?.type == 4)) Limit("3D particle rotation");
                }
                string facing = Text("Facing").Split(',')[0], blend = Text("BlendMode").Split(',')[0];
                if (type == "LTBModel" && Text("RenderStyle0").Contains("ADDITIVE", StringComparison.OrdinalIgnoreCase)) blend = "additive";
                bool modelType = type is "LTBModel" or "ModelParticleSystem";
                bool simpleStyle = modelType &&
                    Enumerable.Range(1, 4).All(i => Reference(Text("RenderStyle" + i)) == null) &&
                    Reference(Text("RenderStyle0")) is { } stylePath &&
                    assets.TryGetValue(stylePath, out var styleBytes) && TrySimpleStyle(Prepare(styleBytes), out _);
                if (simpleStyle)
                {
                    TrySimpleStyle(Prepare(assets[Reference(Text("RenderStyle0"))!]), out string styleBlend);
                    blend = styleBlend;
                }
                string? sprite = Reference(Text(modelType ? "SpriteSkin0" : "Sprite"));
                string? model = Reference(Text("Model"));
                (float fps, string[] frames)? ModelAnimation(int slot)
                {
                    string? spr = Reference(Text("SpriteSkin" + slot));
                    if (spr != null && sprites.TryGetValue(spr, out var a) && a.frames.All(frameAssets.ContainsKey)) return a;
                    string? skin = Reference(Text("Skin" + slot));
                    return skin != null && frameAssets.ContainsKey(skin) ? (1, [skin]) : null;
                }
                (float fps, string[] frames) animation;
                if (type is "DynaLight" or "CamJitter") animation = (1, []);
                else if (modelType && Enumerable.Range(0, 5).Select(ModelAnimation).FirstOrDefault(a => a.HasValue) is { } modelAnimation)
                    animation = modelAnimation;
                else if (sprite != null && sprites.TryGetValue(sprite, out var animated) && animated.frames.All(frameAssets.ContainsKey))
                    animation = animated;
                else if (Reference(Text(modelType ? "Skin0" : "Texture")) is { } skin && frameAssets.ContainsKey(skin))
                    animation = (1, [skin]);
                else { complete = false; continue; }
                Mesh[] meshes = [];
                if (modelType)
                {
                    if (model == null || !assets.ContainsKey(model)) { complete = false; continue; }
                    byte[] data = Prepare(assets[model]);
                    if (!LithTechNativeLtbDecoder.TryDecode(data, model, "REZ", data.Length, data.Length, out var doc, out var error) || doc == null)
                        throw new InvalidDataException("Model decode failed: " + model + " " + error);
                    meshes = doc.Meshes.Select(m =>
                    {
                        var meshAnimation = animation;
                        if (modelType)
                        {
                            var slots = m.TextureSlotIndices?.Where(s => s >= 0 && s < 5).Distinct().ToArray() ?? [];
                            if (slots.Length > 1 && !simpleStyle) Limit("multiple texture stages");
                            if (slots.Length > 0 && ModelAnimation(slots[0]) is { } bound) meshAnimation = bound;
                            else if (slots.Length > 0 || Enumerable.Range(1, 4).Any(i => ModelAnimation(i).HasValue))
                                Limit("unknown model skin binding");
                        }
                        return new Mesh(m.Vertices.SelectMany(v => new[] { (float)v.X, (float)v.Y, (float)v.Z }).ToArray(),
                            m.TextureCoordinates?.SelectMany(v => new[] { (float)v.X, (float)v.Y }).ToArray() ?? [],
                            m.TriangleIndices.ToArray(), meshAnimation.frames.Select(f => frameAssets[f]).ToArray(), meshAnimation.fps);
                    }).ToArray();
                }
                Key[] Keys(string key) => props.Where(p => p.name == key).Select(p =>
                {
                    byte[] raw = Convert.FromBase64String(p.data);
                    float time = BinaryPrimitives.ReadSingleLittleEndian(raw);
                    if (key == "Ck")
                    {
                        uint c = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4));
                        return new Key(time, [(c & 255) / 255f, ((c >> 8) & 255) / 255f, ((c >> 16) & 255) / 255f,
                            1f - ((c >> 24) & 255) / 255f]);
                    }
                    return new Key(time, Floats(raw.AsSpan(4).ToArray()));
                }).ToArray();
                var size = animation.frames.Length > 0 ? frameSizes[animation.frames[0]] : (width: 0, height: 0);
                if (type == "Sprite" && animation.frames.Any(f => frameSizes[f] != size))
                    throw new InvalidDataException("Sprite frames have different sizes: " + name);
                elements.Add(new Element(type, source.type, source.duration, facing, blend, Vector("RotateAdd", [0, 0, 0]),
                    Vector("Offset", [0, 0, 0]), Vector("Normal", [0, 0, 1]),
                    type is "Sprite" or "FlareSpriteFX" ? [size.width, size.height] : [], Keys("Sk"), Keys("Ck"), animation.frames.Select(f => frameAssets[f]).ToArray(),
                    animation.fps, meshes, props));
            }
            if (!complete && !missing.Contains(name, StringComparer.OrdinalIgnoreCase)) missing.Add(name);
            if (elements.Count > 0) effects.Add(new Effect(name, elements.ToArray(), complete, limitations.Distinct().ToArray()));
        }
        if (missing.Count > 0 && !allowMissing)
            throw new InvalidDataException("Missing or unsupported client effects: " + string.Join(", ", missing));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var resources = assets.Concat(textures).GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First()).OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => new { path = p.Key, sha256 = Hash(p.Value) }).ToArray();
        Write(Path.GetFullPath(output), JsonSerializer.SerializeToUtf8Bytes(new {
            source = "ClientFX/CLIENTFX.FXF", sourceSha256 = Hash(fxf), resources,
            resourceAliases = usedAliases.Values.OrderBy(a => a.requested, StringComparer.OrdinalIgnoreCase).ToArray(),
            effects, missingEffects = missing, unsupported,
            missingResources = references.Concat(framePaths).Where(p => !assets.ContainsKey(p) && !textures.ContainsKey(p))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p).ToArray()
        }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static string Value(Property p) => Encoding.ASCII.GetString(Convert.FromBase64String(p.data)).Split('\0')[0];
    // Recognize the fixed-function, single-pass styles used by these effects.
    private static bool TrySimpleStyle(byte[] data, out string blend)
    {
        blend = "";
        if (data.Length < 637 || data[0] != 5 ||
            BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(1)) is not (0x382 or 0x394) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)) != 10) return false;
        uint U(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
        if (U(24) != 1 || U(100) != 1 || U(104) != 1 || U(108) != 3 ||
            U(112) != 2 || U(116) != 1 || U(120) != 3 || U(124) != 2 || U(128) != 1 ||
            U(132) != 0 || data[148] != 0 || U(224) != 0 || U(228) != 0 ||
            U(584) is not (1 or 9) || U(588) != 1 || U(592) != 0 || U(612) != 0 ||
            data[620] != 0 || data[636] != 0 || (data.Length > 637 && data[637] != 0)) return false;
        blend = U(584) == 1 ? "additiveOne" : "additive";
        return true;
    }
    private static string? Reference(string value)
    {
        int pipe = value.IndexOf('|');
        if (pipe < 0 || value.EndsWith("...", StringComparison.Ordinal)) return null;
        string path = value[(pipe + 1)..].Replace('\\', '/').Trim('/');
        return string.IsNullOrWhiteSpace(path) || path == "..." ? null : path;
    }
    private static float[] Floats(byte[] bytes) => Enumerable.Range(0, bytes.Length / 4)
        .Select(i => BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * 4))).ToArray();
    private static byte[] Prepare(byte[] bytes) => LzmaAloneDecoder.TryPrepareData(bytes, 512L * 1024 * 1024)
        ?? throw new InvalidDataException("Resource decompression failed.");
    private static void Write(string path, byte[] bytes)
    {
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) File.WriteAllBytes(path, bytes);
    }

    private static Dictionary<string, SourceElement[]> ReadEffects(byte[] data, string[] names, List<CatalogGroup>? catalog = null)
    {
        data = LzmaAloneDecoder.TryPrepareData(data, 512L * 1024 * 1024)
            ?? throw new InvalidDataException("Client FX data decompression failed.");
        var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, SourceElement[]>(StringComparer.OrdinalIgnoreCase);
        using var r = new BinaryReader(new MemoryStream(data), Encoding.ASCII);
        string Fixed(int n) => Encoding.ASCII.GetString(r.ReadBytes(n)).Split('\0')[0];
        int groups = checked((int)r.ReadUInt32());
        if (groups > 1000000) throw new InvalidDataException("Invalid FX group count.");
        for (int g = 0; g < groups; g++)
        {
            int count = checked((int)r.ReadUInt32());
            string name = Fixed(128);
            bool keep = wanted.Contains(name);
            float duration = r.ReadUInt32() / 1000f;
            if (count > 10000) throw new InvalidDataException("Invalid FX element count.");
            catalog?.Add(new CatalogGroup(name, duration, count));
            var elements = new List<SourceElement>();
            for (int e = 0; e < count; e++)
            {
                string type = keep ? Fixed(128) : "";
                if (!keep) r.BaseStream.Position += 128;
                r.ReadUInt32(); r.BaseStream.Position += 64;
                int properties = checked((int)r.ReadUInt32());
                if (properties > 10000) throw new InvalidDataException("Invalid FX property count.");
                var list = new List<Property>();
                for (int p = 0; p < properties; p++)
                {
                    int length = r.ReadByte();
                    string key = keep ? Fixed(length) : "";
                    if (!keep) r.BaseStream.Position += length;
                    int t = checked((int)r.ReadUInt32());
                    if (t >= Sizes.Length) throw new InvalidDataException("Unknown FX property type: " + t);
                    if (keep) list.Add(new Property(key, t, Convert.ToBase64String(r.ReadBytes(Sizes[t]))));
                    else r.BaseStream.Position += Sizes[t];
                }
                if (keep) elements.Add(new SourceElement(type, name, duration, list.ToArray()));
            }
            if (keep) result.Add(name, elements.ToArray());
        }
        if (r.BaseStream.Position != r.BaseStream.Length)
            throw new InvalidDataException("Invalid FXF extent.");
        return result;
    }

    private sealed class Resolver(string directory)
    {
        public Dictionary<string, byte[]> Read(IEnumerable<string> paths, bool allowMissing = false)
        {
            var wanted = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            var found = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0) return found;
            static IEnumerable<RezFileNode> Files(RezDirectoryNode dir) => dir.Children.SelectMany(n => n switch
            {
                RezFileNode f => new[] { f }, RezDirectoryNode d => Files(d), _ => Enumerable.Empty<RezFileNode>()
            });
            var reader = new RezArchiveReader();
            foreach (string path in RezArchivePaths.Enumerate(directory))
            {
                var archive = reader.Read(path);
                foreach (var file in Files(archive.Root))
                {
                    string key = file.FullPath.Replace('\\', '/').Trim('/');
                    if (!wanted.Contains(key)) continue;
                    using var stream = RezArchiveReader.OpenFileRead(archive, file);
                    using var buffer = new MemoryStream();
                    stream.CopyTo(buffer);
                    byte[] bytes = buffer.ToArray();
                    if (found.TryGetValue(key, out var old) && !old.AsSpan().SequenceEqual(bytes))
                        throw new InvalidDataException("Conflicting FX resource: " + key);
                    found[key] = bytes;
                }
            }
            if (!allowMissing)
                foreach (string path in wanted) if (!found.ContainsKey(path)) throw new FileNotFoundException("Missing FX resource: " + path);
            return found;
        }
    }
}
