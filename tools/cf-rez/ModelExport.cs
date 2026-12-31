using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace CFRezManager;

internal static class ModelExport
{
    private const int MaxTextureBytes = 64 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record Binding(int Mesh, string Status, int? Id, string? Path, string? Match);

    internal sealed record Materials(Dictionary<LithTechMesh, string> Selected,
        Dictionary<string, BitmapSource> Images, List<Binding> Bindings);

    internal static Materials ResolveMaterials(ResourceIndex index, ResourceEntry entry, LithTechModelDocument model, bool textures)
    {
        // Give the exporter only synthetic names. A path in a model must never trigger a disk lookup.
        var selected = new Dictionary<LithTechMesh, string>(ReferenceEqualityComparer.Instance);
        var images = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        var bindings = new List<Binding>();
        if (textures)
        {
            var match = ModelTools.CreateMatcher(model, entry.Path, index.Paths);
            var decoded = new Dictionary<int, string?>();
            long remainingBytes = 256L * 1024 * 1024;
            long remainingPixels = 64L * 1024 * 1024;
            string? Load(ResourceEntry texture, string key)
            {
                if (texture.Size > Math.Min(remainingBytes, MaxTextureBytes) || remainingPixels <= 0)
                    return "budget";
                remainingBytes -= texture.Size;
                var bytes = index.Read(texture.Id, MaxTextureBytes);
                try
                {
                    var image = PreviewTools.DecodeImage(texture.Path, bytes);
                    remainingPixels -= (long)image.PixelWidth * image.PixelHeight;
                    if (remainingPixels < 0) return "budget";
                    images.Add(key, image);
                    return null;
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    return "decodeFailed";
                }
            }

            for (int i = 0; i < model.Meshes.Count; i++)
            {
                var mesh = model.Meshes[i];
                var matches = match(i);
                if (matches.Count != 1)
                {
                    bindings.Add(new(i, matches.Count == 0 ? "unresolved" : "ambiguous", null, null, null));
                    continue;
                }

                var (id, reason) = matches.Single();
                var texture = index.Entries[id];
                string key = $"texture_{id}.png";
                if (!decoded.TryGetValue(id, out string? failure))
                    decoded[id] = failure = Load(texture, key);
                if (failure is null) selected[mesh] = key;
                string status = failure ?? (reason == "reference" ? "exact" : "candidate");
                bindings.Add(new(i, status, id, texture.Path, reason));
            }
        }

        // Suppress the normal fallback search for ambiguous, missing and deliberately disabled textures.
        foreach (var mesh in model.Meshes)
            selected.TryAdd(mesh, "");
        return new(selected, images, bindings);
    }

    internal static object Export(ResourceIndex index, ResourceEntry entry, byte[] data, string directory,
        bool textures, bool externalMotions)
    {
        RezArchiveDirectoryCache.RejectLinks(directory);
        if (Directory.EnumerateFileSystemEntries(directory).Any())
            throw new InvalidOperationException("Model export requires an empty destination.");

        var model = ModelTools.Decode(entry.Path, data);
        if (model.TriangleCount == 0)
            throw new InvalidDataException("The selected model has no triangles to export.");

        var (selected, images, bindings) = ResolveMaterials(index, entry, model, textures);
        var source = new LithTechObjExportSource("model", entry.Path, model, name => images.GetValueOrDefault(name))
        {
            PreviewTextures = selected
        };
        var (sources, motions) = MotionLibraries.Attach(index, entry, source, externalMotions);
        var result = LithTechObjExporter.ExportForBlender(Path.Combine(directory, "model.obj"), sources);
        if (result.TriangleCount == 0)
            throw new InvalidDataException("No valid triangles could be exported.");
        string rigPath = Path.ChangeExtension(result.ObjPath, ".rig.jsonl");
        string bindingsPath = Path.Combine(directory, "bindings.json");
        using (var output = new FileStream(bindingsPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(output, bindings, Json);
        string motionsPath = Path.Combine(directory, "motions.json");
        using (var output = new FileStream(motionsPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(output, motions, Json);
        int externalAnimationCount = motions.Sum(m => m.AnimationCount);

        return new
        {
            result.ObjPath, result.MtlPath, rigPath = File.Exists(rigPath) ? rigPath : null,
            result.MeshCount, result.VertexCount, result.TriangleCount, result.InvalidGeometryMeshCount,
            boneCount = model.NativeSkeleton?.Count ?? 0, animationCount = model.NativeAnimations.Count + externalAnimationCount,
            embeddedAnimationCount = model.NativeAnimations.Count, externalAnimationCount,
            motionsPath, motionLibraries = motions.Take(20), motionLibraryCount = motions.Count,
            linkedLibraryCount = motions.Count(m => m.Status == "linked"),
            textureDirectory = result.TextureCount > 0 ? result.TextureDirectoryPath : null,
            result.TextureCount, missingTextureCount = textures ? result.MissingTextureCount : 0,
            ambiguousCount = bindings.Count(b => b.Status == "ambiguous"),
            unresolvedCount = bindings.Count(b => b.Status == "unresolved"),
            result.TextureReportPath, bindingsPath, textureBindings = bindings.Take(20)
        };
    }
}
