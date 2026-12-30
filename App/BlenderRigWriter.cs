using System.IO;
using System.Numerics;
using System.Text.Json;

namespace CFRezManager;

// Keep the OBJ as the material carrier. Blender can reorder OBJ vertices, so
// geometry, corner bindings and animation use the original LTB indices here.
internal sealed class BlenderRigWriter
{
    private readonly Dictionary<LithTechModelDocument, List<(int Child, LithTechModelDocument Motion)>> links =
        new(ReferenceEqualityComparer.Instance);
    internal IReadOnlyList<LithTechObjExportSource> Sources { get; }
    private readonly Dictionary<LithTechModelDocument, string> paths = new(ReferenceEqualityComparer.Instance);

    internal BlenderRigWriter(IReadOnlyList<LithTechObjExportSource> sources, ExplorerItem? resourceRoot = null)
    {
        foreach (var source in sources) paths[source.Document] = source.ResourcePath;
        var native = sources.Where(s => s.Document.NativeSkeleton is { Count: > 0 }).ToArray();
        var declarations = native.SelectMany(s => s.Document.NativeChildModels)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var files = resourceRoot is null || declarations.Length == 0 ? [] :
            MainWindow.FindMotionFiles(resourceRoot, declarations);
        var decoded = new Dictionary<ExplorerItem, LithTechModelDocument?>();
        var attached = new HashSet<LithTechModelDocument>(ReferenceEqualityComparer.Instance);
        foreach (var parent in native.Where(s => s.Document.Meshes.Count > 0))
        {
            var model = parent.Document;
            var matches = links[model] = [];
            for (int i = 0; i < model.NativeChildModels.Count; i++)
            {
                string reference = model.NativeChildModels[i].Replace('\\', '/').TrimStart('/');
                if (reference.Length == 0) continue;
                model.NativeResolvedChildPaths.TryGetValue(i + 1, out string? resolved);
                // Explicit selections take precedence. Do not replace conflicting
                // selections or a batch-specific binding with another archive copy.
                var candidates = native.Where(s => s.Document.NativeChildModels.Count == 0 &&
                    (resolved is not null
                        ? s.ResourcePath.Replace('\\', '/').Equals(resolved.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)
                        : ("/" + s.ResourcePath.Replace('\\', '/')).EndsWith("/" + reference, StringComparison.OrdinalIgnoreCase))).ToArray();
                if (candidates.Length == 0 && resolved is null)
                {
                    foreach (var file in files)
                    {
                        string path = file.OutputRelativePath.Replace('\\', '/');
                        if (!("/" + path).EndsWith("/" + reference, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!decoded.TryGetValue(file, out var library))
                            decoded[file] = library = file.LoadModelPreview();
                        if (library is not { NativeSkeleton.Count: > 1, NativeAnimations.Count: > 0, NativeChildModels.Count: 0 } ||
                            !LithTechAnimation.MatchesChild(model, library, i + 1)) continue;

                        // Import the declared clips, never the library's reference geometry.
                        matches.Add((i + 1, library));
                        paths[library] = path;
                        break;
                    }
                    continue;
                }
                if (candidates.Length != 1) continue;
                var motion = candidates[0].Document;
                if (motion.NativeAnimations.Count == 0 || !LithTechAnimation.MatchesChild(model, motion, i + 1)) continue;
                matches.Add((i + 1, motion));
                attached.Add(motion);
            }
        }
        Sources = sources.Where(s => !attached.Contains(s.Document)).ToArray();
    }

    internal void Write(string obj, Dictionary<LithTechMesh, string> ids,
        double x, double y, double z, double scale, int meshCount, string? motionDirectory = null)
    {
        var native = Sources.Where(s => s.Document.NativeSkeleton is { Count: > 0 }).ToArray();
        if (native.Length == 0) return;
        using var stream = File.Create(Path.ChangeExtension(obj, ".rig.jsonl"));
        using var json = new Utf8JsonWriter(stream);
        void EndRecord()
        {
            json.Flush();
            stream.WriteByte(10);
            json.Reset(stream);
        }
        JsonSerializer.Serialize(json, new { version = 1, center = new[] { x, y, z }, scale, meshCount });
        EndRecord();
        foreach (var source in native)
        {
            var model = source.Document;
            var bones = model.NativeSkeleton!;
            var children = links.GetValueOrDefault(model) ?? [];
            string? motionKey = null;
            if (motionDirectory is not null && (model.NativeAnimations.Count > 0 || children.Count > 0))
            {
                // A shared motion is valid only for the same bind skeleton and source bindings.
                string identity = JsonSerializer.Serialize(bones) + "|" +
                    (model.NativeAnimations.Count > 0 ? source.ResourcePath : "") + "|" +
                    string.Join("|", children.Select(c => c.Child + ":" + paths[c.Motion] +
                        (c.Motion.NativeMotionTransformKey is { } key ? ":" + key : ""))) + "|" +
                    JsonSerializer.Serialize(model.NativeAnimationBindings);
                motionKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
            }
            JsonSerializer.Serialize(json, new
            {
                type = "rig", name = model.Name, bones, children = model.NativeChildModels,
                error = model.NativeAnimationError, linked = children.Select(c => c.Child), motionKey
            });
            EndRecord();
            foreach (var mesh in model.Meshes)
            {
                if (!ids.TryGetValue(mesh, out string? id)) continue;
                var skin = mesh.NativeSkinning;
                if (skin is not { IsDecoded: true })
                {
                    JsonSerializer.Serialize(json, new { type = "static", id, error = skin?.Error ?? "No skin data" });
                }
                else
                {
                    JsonSerializer.Serialize(json, new
                    {
                        type = "mesh", id, name = mesh.Name,
                        vertices = mesh.Vertices.Select(v => new[] { v.X, v.Y, v.Z }),
                        indices = mesh.TriangleIndices,
                        uv = mesh.HasTextureCoordinates ? mesh.TextureCoordinates!.Select(t => new[] { t.X, 1 - t.Y }) : null,
                        weights = skin.Vertices.Select(Weights),
                        overrides = skin.CornerOverrides.ToDictionary(p => p.Key, p => Weights(p.Value))
                    });
                }
                EndRecord();
            }
            IEnumerable<(LithTechAnimation Clip, Vector3 Translation)> Clips()
            {
                foreach (var clip in model.NativeAnimations) yield return (clip, clip.Translation);
                foreach (var (child, motion) in children)
                {
                    var bindings = model.NativeAnimationBindings.Where(b => b.ChildIndex == child).ToArray();
                    for (int i = 0; i < motion.NativeAnimations.Count; i++)
                    {
                        var clip = motion.NativeAnimations[i];
                        yield return (clip, bindings.Length == 0 ? clip.Translation : bindings[i].Translation);
                    }
                }
            }
            if (motionKey is not null && motionDirectory is not null)
            {
                Directory.CreateDirectory(motionDirectory);
                string path = Path.Combine(motionDirectory, motionKey + ".cfmotion.gz");
                if (!File.Exists(path))
                {
                    string temporary = path + ".tmp";
                    try
                    {
                        WriteMotion(temporary, bones, Clips());
                        File.Move(temporary, path);
                    }
                    finally { File.Delete(temporary); }
                }
            }
            else WriteClips(json, stream, bones, Clips());
        }
    }

    // Compact local transforms preserve native key times. The Unity importer converts
    // them into the imported model's bone coordinate systems.
    private static void WriteMotion(string path, IReadOnlyList<LithTechSkeletonNode> bones,
        IEnumerable<(LithTechAnimation Clip, Vector3 Translation)> input)
    {
        var clips = input.Where(x => x.Clip.Times.Length > 0).ToArray();
        using var file = File.Create(path);
        using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionLevel.Fastest);
        using var writer = new BinaryWriter(gzip, System.Text.Encoding.UTF8);
        writer.Write(0x314D4643); // CFM1
        writer.Write(bones.Count);
        foreach (var bone in bones)
        {
            writer.Write(bone.Name);
            writer.Write(bone.ParentIndex);
            writer.Write(bone.Flags);
            foreach (float value in bone.GlobalBindMatrix) writer.Write(value);
        }
        writer.Write(clips.Length);
        foreach (var (clip, translation) in clips)
        {
            writer.Write(clip.Name);
            writer.Write(clip.Times.Length);
            for (int i = 0; i < clip.Times.Length; i++)
            {
                writer.Write(clip.Times[i]);
                writer.Write(i < clip.Events.Length ? clip.Events[i] ?? "" : "");
            }
            var first = clip.Sample(0);
            var initial = LithTechPoseEvaluator.Evaluate(bones, first, first, 0, translation).LocalTransforms;
            for (int frame = 0; frame < clip.Times.Length; frame++)
            {
                var samples = frame == 0 ? first : clip.Sample(frame);
                for (int i = 0; i < bones.Count; i++)
                {
                    var sample = samples[i];
                    Vector3 position = (bones[i].Flags & 2) != 0 ? initial[i].Translation :
                        sample.Position + (bones[i].ParentIndex < 0 ? translation : Vector3.Zero);
                    Quaternion rotation = Quaternion.Normalize(sample.Rotation);
                    writer.Write(position.X); writer.Write(position.Y); writer.Write(position.Z);
                    writer.Write(rotation.X); writer.Write(rotation.Y); writer.Write(rotation.Z); writer.Write(rotation.W);
                }
            }
        }
    }

    private static void WriteClips(Utf8JsonWriter json, Stream stream, IReadOnlyList<LithTechSkeletonNode> bones,
        IEnumerable<(LithTechAnimation Clip, Vector3 Translation)> clips)
    {
            foreach (var (clip, translation) in clips)
            {
                if (clip.Times.Length == 0) continue;
                json.WriteStartObject();
                json.WriteString("type", "clip");
                json.WriteString("name", clip.Name);
                json.WritePropertyName("events");
                JsonSerializer.Serialize(json, clip.Events);
                json.WritePropertyName("times");
                JsonSerializer.Serialize(json, clip.Times);
                json.WriteStartArray("frames");
                for (int i = 0; i < clip.Times.Length; i++)
                {
                    var sample = clip.Sample(i);
                    var pose = LithTechPoseEvaluator.Evaluate(bones, sample, sample, 0, translation);
                    json.WriteStartArray();
                    foreach (Matrix4x4 m in pose.LocalTransforms)
                    {
                        Quaternion q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
                        json.WriteStartArray();
                        json.WriteNumberValue(m.M41); json.WriteNumberValue(m.M42); json.WriteNumberValue(m.M43);
                        json.WriteNumberValue(q.W); json.WriteNumberValue(q.X);
                        json.WriteNumberValue(q.Y); json.WriteNumberValue(q.Z);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                }
                json.WriteEndArray();
                json.WriteEndObject();
                json.Flush();
                stream.WriteByte(10);
                json.Reset(stream);
            }
    }

    private static IEnumerable<double[]> Weights(LithTechVertexSkin skin)
    {
        for (int i = 0; i < 4; i++)
            if (skin.GetWeight(i) != 0)
                yield return [skin.GetNode(i), skin.GetWeight(i)];
    }
}
