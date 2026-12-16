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

    internal BlenderRigWriter(IReadOnlyList<LithTechObjExportSource> sources)
    {
        var native = sources.Where(s => s.Document.NativeSkeleton is { Count: > 0 }).ToArray();
        var attached = new HashSet<LithTechModelDocument>(ReferenceEqualityComparer.Instance);
        foreach (var parent in native.Where(s => s.Document.Meshes.Count > 0))
        {
            var model = parent.Document;
            var matches = links[model] = [];
            for (int i = 0; i < model.NativeChildModels.Count; i++)
            {
                string reference = model.NativeChildModels[i].Replace('\\', '/').TrimStart('/');
                // A motion library may contain its own reference meshes. Only
                // consume an explicitly selected, unambiguous leaf declaration.
                var candidates = native.Where(s => s.Document.NativeChildModels.Count == 0 &&
                    ("/" + s.ResourcePath.Replace('\\', '/')).EndsWith("/" + reference, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (candidates.Length != 1) continue;
                var motion = candidates[0].Document;
                if (motion.NativeAnimations.Count == 0 || !Compatible(model, motion, i + 1)) continue;
                matches.Add((i + 1, motion));
                attached.Add(motion);
            }
        }
        Sources = sources.Where(s => !attached.Contains(s.Document)).ToArray();
    }

    internal void Write(string obj, Dictionary<LithTechMesh, string> ids,
        double x, double y, double z, double scale, int meshCount)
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
            JsonSerializer.Serialize(json, new
            {
                type = "rig", name = model.Name, bones, children = model.NativeChildModels,
                error = model.NativeAnimationError, linked = children.Select(c => c.Child)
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
            foreach (var (clip, translation) in Clips())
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
                EndRecord();
            }
        }
    }

    private static bool Compatible(LithTechModelDocument model, LithTechModelDocument motion, int child)
    {
        var a = model.NativeSkeleton!;
        var b = motion.NativeSkeleton!;
        if (a.Count < 2 || a.Count != b.Count || !a.Zip(b).All(pair =>
            pair.First.Index == pair.Second.Index && pair.First.ParentIndex == pair.Second.ParentIndex &&
            pair.First.Name.Equals(pair.Second.Name, StringComparison.OrdinalIgnoreCase))) return false;
        var bindings = model.NativeAnimationBindings.Where(x => x.ChildIndex == child).ToArray();
        return bindings.Length == 0 || bindings.Select(x => x.Name).SequenceEqual(motion.NativeAnimations.Select(x => x.Name));
    }

    private static IEnumerable<double[]> Weights(LithTechVertexSkin skin)
    {
        for (int i = 0; i < 4; i++)
            if (skin.GetWeight(i) != 0)
                yield return [skin.GetNode(i), skin.GetWeight(i)];
    }
}
