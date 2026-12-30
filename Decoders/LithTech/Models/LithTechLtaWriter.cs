using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace CFRezManager;

internal static class LithTechLtaWriter
{
    public static byte[] Convert(byte[] data, string fileName)
    {
        if (!LithTechNativeLtbDecoder.TryDecodeForConversion(data, fileName, out var model, out var error) || model is null)
            throw new InvalidDataException(error ?? "Unsupported LTB model.");
        if (model.NativeAnimationError is not null)
            throw new InvalidDataException(model.NativeAnimationError);

        foreach (var mesh in model.Meshes)
            if (mesh.NativeSkinning is { IsDecoded: false } skin)
                throw new InvalidDataException($"{mesh.Name}: {skin.Error}");

        var nodes = model.NativeSkeleton!;
        var bones = UniqueNames(nodes.Select(node => node.Name), "Node");
        var meshes = model.Meshes.Select(LithTechLtaMeshWriter.SplitWeightSeams).ToArray();
        var names = UniqueNames(meshes.Select(mesh => mesh.Name), "Mesh");
        using var bytes = new LtaStream();
        using (var output = new StreamWriter(bytes, new UTF8Encoding(false), 16384, leaveOpen: true))
        {
            output.WriteLine("(lt-model-0");
            output.WriteLine(" (on-load-cmds (");
            output.WriteLine($"  (set-command-string {Quote(model.NativeCommand)})");
            output.WriteLine(FormattableString.Invariant($"  (set-global-radius {model.NativeRadius:R})"));
            LithTechLtaMeshWriter.WriteLodGroups(output, model, names);
            WriteAttachments(output, model, bones);
            output.WriteLine("  (set-node-flags (");
            foreach (var node in nodes)
                output.WriteLine($"   ({bones[node.Index]} {node.Flags})");
            output.WriteLine("  ))");
            if (model.NativeChildModels.Count > 0)
            {
                output.WriteLine("  (add-childmodels (");
                foreach (string path in model.NativeChildModels)
                    output.WriteLine($"   (child-model (filename {Quote(path)}))");
                output.WriteLine("  ))");
            }
            if (model.NativeAnimationBindings.Count > 0)
            {
                output.WriteLine("  (anim-bindings (");
                foreach (var binding in model.NativeAnimationBindings)
                {
                    string source = binding.ChildIndex == 0
                        ? $"(interp-time {model.NativeAnimations[binding.Index].InterpolationMilliseconds})"
                        : $"(child-index {binding.ChildIndex})";
                    output.WriteLine($"   (anim-binding (name {Quote(binding.Name)}) (dims {Vector(binding.Dimensions)}) (translation {Vector(binding.Translation)}) {source})");
                }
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
                LithTechLtaMeshWriter.WriteShape(output, names[i], meshes[i]);
            foreach (var clip in model.NativeAnimations)
                WriteAnimation(output, clip, bones);
            output.WriteLine(")");
        }
        return bytes.ToArray();
    }

    private static void WriteAttachments(TextWriter output, LithTechModelDocument model, string[] bones)
    {
        if (model.NativeWeightSets.Count != 0)
        {
            // LTA masks follow traversal order. The source can use a different node index order.
            var children = model.NativeSkeleton!.ToLookup(n => n.ParentIndex);
            IEnumerable<int> Traverse(int parent)
            {
                foreach (var node in children[parent])
                {
                    yield return node.Index;
                    foreach (var index in Traverse(node.Index)) yield return index;
                }
            }
            var order = Traverse(-1).ToArray();
            output.WriteLine("  (anim-weightsets (");
            foreach (var mask in model.NativeWeightSets)
            {
                string weights = string.Join(' ', order.Select(i => mask.Weights[i].ToString("R", CultureInfo.InvariantCulture)));
                output.WriteLine($"   (anim-weightset (name {Quote(mask.Name)}) (weights ({weights})))");
            }
            output.WriteLine("  ))");
        }
        if (model.NativeSockets.Count != 0)
        {
            output.WriteLine("  (add-sockets (");
            foreach (var socket in model.NativeSockets)
                output.WriteLine($"   (socket {Quote(socket.Name)} (parent {bones[socket.Parent]}) (pos {Vector(socket.Position)}) (quat {Rotation(socket.Rotation)}) (scale {Vector(socket.Scale)}))");
            output.WriteLine("  ))");
        }
        if (model.NativeObbs.Length == 0) return;
        using var reader = new BinaryReader(new MemoryStream(model.NativeObbs));
        Vector3 ReadVector() => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        output.WriteLine("  (add-node-obb-list (");
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            var pos = ReadVector();
            var size = ReadVector();
            var basis = new Matrix4x4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), 0,
                reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), 0,
                reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), 0, 0, 0, 0, 1);
            var rotation = Quaternion.CreateFromRotationMatrix(basis);
            int parent = reader.ReadInt32();
            reader.ReadSingle(); // Derived sphere radius
            if ((uint)parent >= bones.Length) throw new InvalidDataException("Invalid OBB parent.");
            output.WriteLine($"   (add-node-obb {bones[parent]} (position {Vector(pos)}) (dimensions {Vector(size)}) (orientation {Rotation(rotation)}))");
        }
        output.WriteLine("  ))");
    }

    private static string Rotation(Quaternion q) => FormattableString.Invariant($"({q.X:R} {q.Y:R} {q.Z:R} {q.W:R})");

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

    private static void WriteAnimation(TextWriter output, LithTechAnimation clip, string[] bones)
    {
        output.WriteLine($" (animset {Quote(clip.Name)}");
        output.WriteLine($"  (dims {Vector(clip.Dimensions)})");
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

    internal static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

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
