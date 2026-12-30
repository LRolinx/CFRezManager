using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace CFRezManager;

internal static class LithTechLtaWriter
{
    public static byte[] Convert(byte[] data, string fileName)
    {
        if (!LithTechModelDecoder.TryDecodeWithSkinning(data, fileName, out var model, out var error) || model is null)
            throw new InvalidDataException(error ?? "Unsupported LTB model.");
        if (model.Meshes.Count == 0 && model.NativeAnimationError is not null)
            throw new InvalidDataException(model.NativeAnimationError);

        var nodes = model.NativeSkeleton!;
        var bones = UniqueNames(nodes.Select(node => node.Name), "Node");
        var meshes = model.Meshes.Select(SplitWeightSeams).ToArray();
        var names = UniqueNames(meshes.Select(mesh => mesh.Name), "Mesh");
        using var bytes = new LtaStream();
        using (var output = new StreamWriter(bytes, new UTF8Encoding(false), 16384, leaveOpen: true))
        {
            output.WriteLine("(lt-model-0");
            output.WriteLine(" (on-load-cmds (");
            output.WriteLine("  (set-node-flags (");
            foreach (var node in nodes)
                output.WriteLine($"   ({bones[node.Index]} {node.Flags})");
            output.WriteLine("  ))");
            if (model.NativeChildModels.Count > 0)
            {
                output.WriteLine("  (add-childmodels (");
                foreach (string path in model.NativeChildModels)
                    output.WriteLine($"   (child-model (filename {Quote(path.Replace('\\', '/'))}))");
                output.WriteLine("  ))");
            }
            if (model.NativeAnimations.Count > 0)
            {
                output.WriteLine("  (anim-bindings (");
                foreach (var clip in model.NativeAnimations)
                    output.WriteLine($"   (anim-binding (name {Quote(clip.Name)}) (translation {Vector(clip.Translation)}) (interp-time {clip.InterpolationMilliseconds}))");
                output.WriteLine("  ))");
            }
            for (int i = 0; i < meshes.Length; i++)
                if (meshes[i].NativeSkinning is { IsDecoded: true } skin)
                    WriteSkin(output, names[i], skin, bones);
            output.WriteLine(" ))");

            output.WriteLine(" (hierarchy (children (");
            var children = nodes.ToLookup(node => node.ParentIndex);
            foreach (var root in children[-1])
                WriteTransform(output, root, children, bones, 0);
            output.WriteLine(" )))");
            for (int i = 0; i < meshes.Length; i++)
                WriteShape(output, names[i], meshes[i]);
            foreach (var clip in model.NativeAnimations)
                WriteAnimation(output, clip, bones);
            output.WriteLine(")");
        }
        return bytes.ToArray();
    }

    // LTA deformers address vertices, while two LTB draws can assign different
    // bones to the same vertex. Split those corners before writing either list.
    private static LithTechMesh SplitWeightSeams(LithTechMesh mesh)
    {
        if (mesh.NativeSkinning is not { IsDecoded: true, RequiresVertexSplit: true } skin)
            return mesh;
        var positions = mesh.Vertices.ToList();
        var uvs = mesh.TextureCoordinates?.ToList();
        var weights = skin.Vertices.ToList();
        var indices = mesh.TriangleIndices.ToArray();
        var splits = new Dictionary<(int, LithTechVertexSkin), int>();
        foreach (var (corner, binding) in skin.CornerOverrides)
        {
            int vertex = indices[corner];
            if (!splits.TryGetValue((vertex, binding), out int target))
            {
                target = positions.Count;
                splits.Add((vertex, binding), target);
                positions.Add(positions[vertex]);
                uvs?.Add(uvs[vertex]);
                weights.Add(binding);
            }
            indices[corner] = target;
        }
        return mesh with
        {
            Vertices = positions, TextureCoordinates = uvs, TriangleIndices = indices,
            NativeSkinning = new LithTechSkinBinding(skin.Method, weights)
        };
    }

    private static void WriteSkin(TextWriter output, string name, LithTechSkinBinding skin, string[] bones)
    {
        output.WriteLine($"  (add-deformer (skel-deformer (target {name})");
        output.WriteLine($"   (influences ({string.Join(' ', bones)}))");
        output.WriteLine("   (weightsets (");
        foreach (var vertex in skin.Vertices)
        {
            output.Write("    (");
            for (int slot = 0; slot < 4; slot++)
                if (vertex.GetWeight(slot) != 0)
                    output.Write(FormattableString.Invariant($"{vertex.GetNode(slot)} {vertex.GetWeight(slot):R} "));
            output.WriteLine(")");
        }
        output.WriteLine("  ))))");
    }

    private static void WriteTransform(TextWriter output, LithTechSkeletonNode node,
        ILookup<int, LithTechSkeletonNode> children, string[] bones, int depth)
    {
        // Each child adds three lists to the reader's 256-level nesting limit.
        if (depth > 82) throw new InvalidDataException("Skeleton exceeds LTA nesting limit.");
        output.WriteLine($"  (transform {bones[node.Index]} (matrix (");
        var m = node.GlobalBindMatrix;
        for (int i = 0; i < 16; i += 4)
            output.WriteLine(FormattableString.Invariant($"   ({m[i]:R} {m[i+1]:R} {m[i+2]:R} {m[i+3]:R})"));
        output.WriteLine("  ))");
        if (children.Contains(node.Index))
        {
            output.WriteLine("  (children (");
            foreach (var child in children[node.Index])
                WriteTransform(output, child, children, bones, depth + 1);
            output.WriteLine("  ))");
        }
        output.WriteLine("  )");
    }

    private static void WriteShape(TextWriter output, string name, LithTechMesh mesh)
    {
        output.WriteLine($" (shape {name} (geometry (mesh {name}");
        output.WriteLine("  (vertex (");
        foreach (var v in mesh.Vertices)
            output.WriteLine(FormattableString.Invariant($"   ({v.X:R} {v.Y:R} {v.Z:R})"));
        output.WriteLine("  ))");
        if (mesh.TextureCoordinates is { } uvs)
        {
            output.WriteLine("  (uvs (");
            foreach (var uv in uvs)
                output.WriteLine(FormattableString.Invariant($"   ({uv.X:R} {uv.Y:R})"));
            output.WriteLine("  ))");
            WriteFaces(output, "tex-fs", mesh.TriangleIndices);
        }
        WriteFaces(output, "tri-fs", mesh.TriangleIndices);
        output.WriteLine(" ))");
        if (mesh.TextureSlotIndices is { } slots)
            output.WriteLine($"  (texture-indices ({string.Join(' ', slots)}))");
        if (mesh.RenderStyleIndex is int style)
            output.WriteLine($"  (renderstyle-index {style.ToString(CultureInfo.InvariantCulture)})");
        output.WriteLine(" )");
    }

    private static void WriteFaces(TextWriter output, string field, IReadOnlyList<int> indices)
    {
        output.WriteLine($"  ({field} (");
        for (int i = 0; i < indices.Count; i += 3)
            output.WriteLine($"   {indices[i]} {indices[i + 1]} {indices[i + 2]}");
        output.WriteLine("  ))");
    }

    private static void WriteAnimation(TextWriter output, LithTechAnimation clip, string[] bones)
    {
        output.WriteLine($" (animset {Quote(clip.Name)}");
        output.WriteLine("  (keyframe (keyframe");
        output.WriteLine($"   (times ({string.Join(' ', clip.Times)}))");
        output.WriteLine($"   (values ({string.Join(' ', clip.Events.Select(Quote))}))");
        output.WriteLine("  ))");
        output.WriteLine("  (anims (");
        for (int node = 0; node < bones.Length; node++)
        {
            output.WriteLine($"   (anim (parent {bones[node]}) (frames (posquat (");
            var track = clip.GetLtaTrack(node);
            for (int frame = 0; frame < clip.Times.Length; frame++)
            {
                var p = track.Positions.Length switch { 0 => default, 1 => track.Positions[0], _ => track.Positions[frame] };
                var q = track.Rotations.Length switch { 0 => Quaternion.Identity, 1 => track.Rotations[0], _ => track.Rotations[frame] };
                output.WriteLine(FormattableString.Invariant($"    ({Vector(p)} ({q.X:R} {q.Y:R} {q.Z:R} {q.W:R}))"));
            }
            output.WriteLine("   ))))");
        }
        output.WriteLine("  )))");
    }

    private static string Vector(Vector3 v) => FormattableString.Invariant($"({v.X:R} {v.Y:R} {v.Z:R})");

    private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string[] UniqueNames(IEnumerable<string> names, string fallback)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return names.Select(value =>
        {
            string basis = string.IsNullOrWhiteSpace(value) ? fallback : value;
            string name = basis;
            for (int i = 1; !used.Add(name); i++) name = $"{basis}_{i}";
            return Quote(name);
        }).ToArray();
    }

    // Constant tracks expand to one sample per key. Bound the resulting text
    // independently of compressed input size.
    private sealed class LtaStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Length + count > 256L * 1024 * 1024)
                throw new InvalidDataException("LTA output exceeds 256 MiB.");
            base.Write(buffer, offset, count);
        }
    }
}

public sealed partial class LithTechAnimation
{
    // Emit one bone at a time without buffering a complete expanded clip.
    internal Track GetLtaTrack(int node) => tracks[node];
}
