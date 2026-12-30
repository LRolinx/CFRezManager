using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace CFRezManager;

internal sealed record LtbBone(string Name, int Parent, byte Flags, float[] Matrix);

internal sealed class LtbOutput : BinaryWriter
{
    private readonly HashSet<string> strings = new(StringComparer.Ordinal);
    private readonly Encoding encoding;
    public uint[] Alloc { get; } = new uint[15];

    public LtbOutput(Stream stream) : base(stream, Encoding.UTF8, leaveOpen: true)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        encoding = Encoding.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public void Text(string value)
    {
        if (value.Length > 4096 || value.Contains('\0')) throw new InvalidDataException("Invalid LTB string.");
        byte[] data = encoding.GetBytes(value);
        if (data.Length > 4096) throw new InvalidDataException("LTB string exceeds 4096 bytes.");
        if (strings.Add(value))
        {
            Alloc[11]++;
            Alloc[12] += (uint)data.Length;
        }
        Write((ushort)data.Length);
        Write(data);
    }
}

internal static class LithTechLtbWriter
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private const int HeaderBytes = 24;

    public static byte[] Convert(byte[] data, string fileName)
    {
        if (data.Length > ConversionSource.MaxBytes) throw new InvalidDataException("LTA input too large.");
        byte[] raw = LzmaAloneDecoder.TryPrepareData(data) ?? throw new InvalidDataException("Invalid LTA compression.");
        var model = LtaNode.Parse(ReadText(raw));
        if (!Names.Equals(model.Head, "lt-model-0") && model.Child("shape") is null && model.Child("mesh") is null)
            throw new InvalidDataException(LocalizedText.Pick("需要 lt-model-0 模型，配置文本请转为 LTC。",
                "Expected an lt-model-0 model. Use LTC for configuration text."));
        var commands = model.Child("on-load-cmds") ?? model;
        var bones = ReadBones(model, commands);
        var radius = commands.Find("set-global-radius").FirstOrDefault();
        using var memory = new BoundedStream();
        using var w = new LtbOutput(memory);
        w.Write((ushort)1);
        w.Write((ushort)9);
        w.Write(new byte[16]);
        w.Write(25u);
        w.Write(new byte[60]);
        w.Text(commands.Find("set-command-string").FirstOrDefault()?.Atom(1) ?? "");
        long radiusOffset = memory.Position;
        w.Write(radius is null ? 0f : Number(radius.Atom(1)));
        WriteBoxes(w, commands, bones);
        LtbMeshWriter.Write(w, model, bones);
        WriteSkeleton(w, bones);
        LtbAnimationWriter.Write(w, model, bones);
        memory.Position = HeaderBytes;
        foreach (uint count in w.Alloc) w.Write(count);
        byte[] result = memory.ToArray();

        // Re-open the full binary before it can be committed to the destination.
        if (!LithTechNativeLtbDecoder.TryDecodeForConversion(result, fileName, out var decoded, out var error)
            || decoded is null || decoded.NativeAnimationError != null ||
            decoded.NativeSkeleton?.Count != bones.Count || decoded.NativeAnimations.Count != w.Alloc[1])
            throw new InvalidDataException(error ?? decoded?.NativeAnimationError ?? "LTB validation failed.");
        foreach (var mesh in decoded.Meshes)
            if (mesh.NativeSkinning is { IsDecoded: false } skin) throw new InvalidDataException(skin.Error);
        if (radius is null)
        {
            double max = decoded.Meshes.SelectMany(mesh => mesh.Vertices)
                .Select(v => v.X * v.X + v.Y * v.Y + v.Z * v.Z).DefaultIfEmpty(1).Max();
            float value = (float)Math.Sqrt(max);
            if (!float.IsFinite(value)) throw new InvalidDataException("Invalid model radius.");
            BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan((int)radiusOffset), value);
        }
        return result;
    }

    private static string ReadText(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data), new UTF8Encoding(false, true), true);
        try { return reader.ReadToEnd().TrimEnd('\0'); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                .GetString(data).TrimEnd('\0');
        }
    }

    private static List<LtbBone> ReadBones(LtaNode model, LtaNode commands)
    {
        var flags = new Dictionary<string, byte>(Names);
        foreach (var group in commands.Find("set-node-flags"))
        foreach (var entry in group.Children.SelectMany(Unwrap))
            flags.Add(entry.Atom(0), byte.Parse(entry.Atom(1), CultureInfo.InvariantCulture));

        var bones = new List<LtbBone>();
        var used = new HashSet<string>(Names);
        var hierarchy = model.Child("hierarchy");
        if (hierarchy is null)
        {
            if ((model.Child("shape") is null && model.Child("mesh") is null) ||
                model.Child("animset") is not null || commands.Find("skel-deformer").Any())
                throw new InvalidDataException("Missing model hierarchy.");
            string name = model.Child("shape")?.Child("parent")?.Atom(1) ?? "Root";
            bones.Add(new(name, -1, 0, Identity()));
        }
        else
        {
            Visit(hierarchy, -1);
            if (bones.Count == 0) throw new InvalidDataException("Empty model hierarchy.");
        }
        return bones;

        void Visit(LtaNode node, int parent)
        {
            foreach (var list in (node.Child("children") ?? node).Children.SelectMany(Unwrap))
            {
                if (!Names.Equals(list.Head, "transform")) continue;
                string name = list.Atom(1);
                if (name.Length == 0 || !used.Add(name)) throw new InvalidDataException($"Invalid or repeated bone name: {name}");
                if (parent < 0 && bones.Count != 0) throw new InvalidDataException("LTB requires one root bone.");
                if (bones.Count >= 65536) throw new InvalidDataException("Too many bones.");
                int index = bones.Count;
                float[] matrix = list.Child("matrix") is { } m ? Numbers(m, 16) : Identity();
                bones.Add(new(name, parent, flags.GetValueOrDefault(name), matrix));
                Visit(list, index);
            }
        }

        static IEnumerable<LtaNode> Unwrap(LtaNode n) => n.Head.Length == 0 ? n.Children : [n];
        static float[] Identity() => [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
    }

    private static void WriteSkeleton(LtbOutput w, List<LtbBone> bones)
    {
        w.Alloc[2] = (uint)bones.Count;
        int[] counts = new int[bones.Count];
        foreach (var bone in bones)
            if (bone.Parent >= 0) counts[bone.Parent]++;
        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            w.Text(bone.Name);
            w.Write((ushort)i);
            w.Write(bone.Flags);
            foreach (float value in bone.Matrix) w.Write(value);
            w.Write(counts[i]);
        }
    }

    private static void WriteBoxes(LtbOutput w, LtaNode commands, List<LtbBone> bones)
    {
        var boxes = commands.Find("add-node-obb").Where(n => n.Child("enabled")?.Atom(1) != "0").Take(4097).ToArray();
        if (boxes.Length > 4096) throw new InvalidDataException("Too many model bounding boxes.");
        w.Write(boxes.Length);
        foreach (var box in boxes)
        {
            string boneName = box.Atom(1);
            int parent = bones.FindIndex(b => Names.Equals(b.Name, boneName));
            if (parent < 0) throw new InvalidDataException("Invalid OBB bone.");
            float[] size = Numbers(box.Child("dimensions"), 3);
            float[] q = Numbers(box.Child("orientation"), 4);
            var rotation = Quaternion.Normalize(new(q[0], q[1], q[2], q[3]));
            if (!float.IsFinite(rotation.W)) throw new InvalidDataException("Invalid OBB orientation.");
            var m = Matrix4x4.CreateFromQuaternion(rotation);
            foreach (float value in Numbers(box.Child("position"), 3)) w.Write(value);
            foreach (float value in size) w.Write(value);
            w.Write(m.M11); w.Write(m.M12); w.Write(m.M13);
            w.Write(m.M21); w.Write(m.M22); w.Write(m.M23);
            w.Write(m.M31); w.Write(m.M32); w.Write(m.M33);
            w.Write(parent);
            w.Write(new Vector3(size[0], size[1], size[2]).Length() / 2);
        }
    }

    private static float Number(string token) =>
        float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) && float.IsFinite(f)
            ? f : throw new InvalidDataException("Invalid LTA number.");

    private static float[] Numbers(LtaNode? node, int count)
    {
        var values = node?.Values().Skip(1).Take(count + 1).Select(Number).ToArray();
        if (values?.Length != count) throw new InvalidDataException($"Expected {count} LTA values.");
        return values;
    }

    private sealed class BoundedStream : MemoryStream
    {
        private void Check(int count)
        {
            if (Position + count > ConversionSource.MaxBytes) throw new InvalidDataException("LTB exceeds 128 MiB.");
        }
        public override void WriteByte(byte b) { Check(1); base.WriteByte(b); }
        public override void Write(byte[] buffer, int offset, int count) { Check(count); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Check(buffer.Length); base.Write(buffer); }
    }
}
