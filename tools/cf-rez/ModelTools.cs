using System.IO;
using System.Runtime.CompilerServices;

namespace CFRezManager;

internal static class ModelTools
{
    // The catalogue owns the immutable path list. A refresh replaces the list and its derived index.
    private static readonly ConditionalWeakTable<IReadOnlyList<string>, TextureIndex> TextureIndexes = new();

    internal static LithTechModelDocument Decode(string path, byte[] data)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        LithTechModelDocument? model;
        string? error;
        // Avoid the desktop application's optional external converters.
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".ltb":
                if (LithTechModelDecoder.TryDecodeWithSkinning(data, name, out model, out error) && model != null)
                    return model;
                break;
            case ".lta":
                if (LithTechModelDecoder.TryDecode(data, name, "lta", out model, out error) && model != null)
                    return model;
                break;
            case ".ltc":
                if (CrossFireLtcDecoder.TryDecodeNativeText(data, out var text, out error) && text != null &&
                    LithTechModelDecoder.TryParseLtaText(text.Text, name, text.StorageDescription, data.Length,
                        text.DecodedByteCount, out model, out error) && model != null)
                    return model;
                break;
            default:
                throw new InvalidDataException("Expected an LTB, LTA or LTC model.");
        }
        throw new InvalidDataException(Short(error) ?? "Unsupported or malformed model.");
    }

    private static string? Short(string? value) => value is { Length: > 512 } ? value[..512] + "…" : value;

    private static int? Next(int offset, int limit, int total) => total - offset > limit ? offset + limit : null;

    internal static object Inspect(string logicalPath, byte[] data, int offset, int limit)
    {
        var model = Decode(logicalPath, data);
        var bones = model.NativeSkeleton ?? [];
        int longest = Math.Max(Math.Max(model.Meshes.Count, bones.Count),
            Math.Max(model.NativeAnimations.Count, model.NativeChildModels.Count));
        return new
        {
            path = logicalPath, storage = model.StorageDescription, decodedBytes = model.DecodedByteCount,
            meshCount = model.Meshes.Count, vertexCount = model.VertexCount, triangleCount = model.TriangleCount,
            boneCount = bones.Count, animationCount = model.NativeAnimations.Count,
            childCount = model.NativeChildModels.Count, animationError = Short(model.NativeAnimationError),
            offset, nextOffset = Next(offset, limit, longest),
            meshes = model.Meshes.Skip(offset).Take(limit).Select((mesh, i) => new
            {
                index = offset + i, name = Short(mesh.Name), vertices = mesh.Vertices.Count,
                triangles = mesh.TriangleIndices.Count / 3, uvSets = mesh.TextureCoordinateSetCount,
                skinMethod = mesh.NativeSkinning?.Method, skinError = Short(mesh.NativeSkinning?.Error),
                slots = mesh.TextureSlotIndices ?? [],
                renderStyle = mesh.RenderStyleIndex, texture = Short(mesh.TexturePath)
            }),
            bones = bones.Skip(offset).Take(limit).Select(b => new
            {
                index = b.Index, parent = b.ParentIndex, name = Short(b.Name)
            }),
            animations = model.NativeAnimations.Skip(offset).Take(limit).Select(a => new
            {
                name = Short(a.Name), keyframes = a.Times.Length, durationMs = a.Times.LastOrDefault()
            }),
            children = model.NativeChildModels.Skip(offset).Take(limit).Select(Short)
        };
    }

    internal static Func<int, IReadOnlyDictionary<int, string>> CreateMatcher(
        LithTechModelDocument model, string logicalPath, IReadOnlyList<string> paths)
    {
        var textures = TextureIndexes.GetValue(paths, static p => new TextureIndex(p));
        string key = Path.ChangeExtension(LithTechResourceHeuristics.NormalizeResourcePath(logicalPath), null);
        int[] slots = model.Meshes.Where(m => m.TextureSlotIndices is { Count: > 0 })
            .Select(m => m.TextureSlotIndices![0]).Distinct().ToArray();
        var family = textures.SceneFamily(key, slots);
        return index =>
        {
            var mesh = model.Meshes[index];
            int? slot = mesh.TextureSlotIndices is [var primary, ..] ? primary : null;
            return textures.Find(key, mesh, slot, slots, family);
        };
    }

    internal static object Resolve(string logicalPath, byte[] data, IReadOnlyList<string> paths, int offset, int limit)
    {
        var model = Decode(logicalPath, data);
        var match = CreateMatcher(model, logicalPath, paths);
        var items = model.Meshes.Skip(offset).Take(limit).Select((mesh, i) =>
        {
            int? slot = mesh.TextureSlotIndices is [var primary, ..] ? primary : null;
            var matches = match(offset + i);
            return new
            {
                index = offset + i, name = Short(mesh.Name), slot, reference = Short(mesh.TexturePath),
                status = matches.Count switch
                {
                    0 => "unresolved", 1 => matches.First().Value == "reference" ? "exact" : "candidate",
                    _ => "ambiguous"
                },
                candidateCount = matches.Count,
                candidates = matches.Take(8).Select(m => new { id = m.Key, path = paths[m.Key], match = m.Value })
            };
        }).ToArray();
        return new
        {
            path = logicalPath, meshCount = model.Meshes.Count, offset, nextOffset = Next(offset, limit, model.Meshes.Count),
            scope = "Primary slot per mesh. Path matches only; no external configuration tables or pixel checks.",
            items
        };
    }

    private sealed class TextureIndex
    {
        private readonly ILookup<string, int> byPath;
        private readonly ILookup<string, int> byName;
        private readonly Func<string, string, int, IReadOnlyList<string>> knownMesh;
        internal readonly Func<string, int[], Dictionary<int, string>> SceneFamily;

        internal TextureIndex(IReadOnlyList<string> paths)
        {
            var textures = Enumerable.Range(0, paths.Count)
                .Where(i => Path.GetExtension(paths[i]).ToLowerInvariant() is
                    ".dtx" or ".dds" or ".tga" or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".bin");
            byPath = textures.ToLookup(i => LithTechResourceHeuristics.NormalizeResourcePath(paths[i]),
                StringComparer.OrdinalIgnoreCase);
            byName = byPath.SelectMany(group => group)
                .ToLookup(i => Path.GetFileNameWithoutExtension(paths[i]), StringComparer.OrdinalIgnoreCase);
            var keys = byPath.Select(group => group.Key);
            knownMesh = LithTechModelMeshTextureResolver.CreateKnownPreviewResolver(keys);
            SceneFamily = LithTechModelMeshTextureResolver.CreateSceneFamilyResolver(keys);
        }

        internal Dictionary<int, string> Find(string key, LithTechMesh mesh, int? slot, int[] slots,
            Dictionary<int, string> family)
        {
            // Keep every physical copy at the best available evidence level.
            var found = new Dictionary<int, string>();
            void Add(IEnumerable<int> ids, string reason)
            {
                foreach (int id in ids) found.TryAdd(id, reason);
            }

            string reference = LithTechResourceHeuristics.NormalizeResourcePath(mesh.TexturePath);
            if (reference.Length > 0)
            {
                Add(byPath[reference], "reference");
                if (found.Count > 0) return found;
                foreach (var path in LithTechModelTextureLoader.EnumerateTexturePathVariants(reference))
                    Add(byPath[path], "pathVariant");
                if (found.Count > 0) return found;
            }
            if (slot is int primary)
            {
                foreach (var path in knownMesh(key, mesh.Name, primary)) Add(byPath[path], "previewRule");
                if (family.TryGetValue(primary, out var numbered)) Add(byPath[numbered], "sceneFamily");
                // PV-MI weapons use slot 2. Hand and forearm slots must not inherit the weapon texture.
                if (found.Count == 0 && primary == 2 && MeleeSearch.PlayerViewBaseName(key) is { } weapon)
                    Add(byPath[$"ModelTextures/PlayerView/{weapon}.dtx"], "miBaseTexture");
                if (slots is [0])
                {
                    if (LithTechModelTextureConfigIndex.SingleSlotCandidate(key, byPath.Contains) is { } single)
                        Add(byPath[single], "singleSlot");
                    foreach (var path in LithTechModelTextureConfigIndex.SocketTextureCandidates(key, byPath.Contains))
                        Add(byPath[path], "socket");
                }
                if (found.Count > 0) return found;
            }
            if (reference.Length > 0) Add(byName[Path.GetFileNameWithoutExtension(reference)], "referenceName");
            if (found.Count == 0) Add(byName[mesh.Name.Trim()], "meshName");
            if (found.Count == 0 && slots.Length <= 1) Add(byName[Path.GetFileName(key)], "modelName");
            return found;
        }
    }
}
