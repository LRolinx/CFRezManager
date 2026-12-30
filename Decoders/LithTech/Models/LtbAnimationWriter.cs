using System.Globalization;
using System.IO;
using System.Numerics;

namespace CFRezManager;

internal static class LtbAnimationWriter
{
    private sealed record Binding(string Name, Vector3 Dimensions, Vector3 Translation, uint Interpolation);

    internal static void Write(LtbOutput w, LtaNode model, IReadOnlyList<LtbBone> bones)
    {
        var indices = bones.Select((bone, i) => (bone.Name, i)).ToDictionary(x => x.Name, x => x.i, StringComparer.OrdinalIgnoreCase);
        var commands = model.Child("on-load-cmds") ?? model;
        var masks = commands.Find("anim-weightset").ToArray();
        w.Write(w.Alloc[10] = Count(masks.Length));
        foreach (var mask in masks)
        {
            w.Text(Required(mask, "name").Atom(1));
            float[] values = Numbers(Required(mask, "weights"), bones.Count);
            w.Write(values.Length);
            foreach (float value in values) w.Write(value);
        }

        var children = commands.Find("child-model").ToArray();
        w.Write(w.Alloc[4] = Count(children.Length + 1, 4096));
        foreach (var child in children)
            w.Text(Required(child, "filename").Atom(1));

        var bindings = Enumerable.Range(0, children.Length + 1).Select(_ => new List<Binding>()).ToArray();
        foreach (var node in commands.Find("anim-binding"))
        {
            uint child = node.Child("child-index") is { } index ? UInt(index.Atom(1)) : 0;
            if (child >= bindings.Length) throw new InvalidDataException($"Unknown child model index {child}.");
            bindings[child].Add(new Binding(Required(node, "name").Atom(1), Vector(node.Child("dims")),
                Vector(node.Child("translation")), node.Child("interp-time") is { } time ? UInt(time.Atom(1)) : 200));
        }

        // Match repeated names in declaration order. Bindings for the model itself
        // must follow the clip order in the binary, regardless of the LTA order.
        var pending = bindings[0].GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => new Queue<Binding>(g), StringComparer.OrdinalIgnoreCase);
        bindings[0].Clear();
        var clips = model.Children.Where(n => n.Head.Equals("animset", StringComparison.OrdinalIgnoreCase)).ToArray();
        if ((long)clips.Length * bones.Count > 4_000_000)
            throw new InvalidDataException("LTB animation track limit exceeded.");
        w.Write(w.Alloc[1] = Count(clips.Length));
        foreach (var clip in clips)
        {
            string name = clip.Atom(1);
            var dims = clip.Child("dims");
            var binding = pending.TryGetValue(name, out var queue) && queue.TryDequeue(out var existing)
                ? existing with { Name = name }
                : new Binding(name, Vector(dims), default, 200);
            bindings[0].Add(binding);
            WriteVector(w, dims is null ? binding.Dimensions : Vector(dims));
            WriteClip(w, clip, binding, bones, indices);
        }
        if (pending.Values.Any(q => q.Count != 0))
            throw new InvalidDataException("Animation binding has no matching animset.");

        var sockets = commands.Find("socket").ToArray();
        w.Write(w.Alloc[9] = Count(sockets.Length));
        foreach (var socket in sockets)
        {
            string parent = Required(socket, "parent").Atom(1);
            if (!indices.TryGetValue(parent, out int index)) throw new InvalidDataException($"Unknown socket parent {parent}.");
            w.Write(index);
            w.Text(socket.Atom(1));
            var q = Quaternion.Identity;
            if (socket.Child("quat") is { } quat)
            {
                float[] values = Numbers(quat, 4);
                q = new Quaternion(values[0], values[1], values[2], values[3]);
            }
            WriteRotation(w, q);
            WriteVector(w, Vector(socket.Child("pos")));
            WriteVector(w, Vector(socket.Child("scale"), Vector3.One));
        }

        foreach (var group in bindings)
        {
            w.Write(Count(group.Count));
            foreach (var binding in group)
            {
                w.Text(binding.Name);
                WriteVector(w, binding.Dimensions);
                WriteVector(w, binding.Translation);
            }
        }
    }

    private static void WriteClip(LtbOutput w, LtaNode clip, Binding binding, IReadOnlyList<LtbBone> bones,
        Dictionary<string, int> indices)
    {
        var key = Required(clip, "keyframe");
        key = key.Child("keyframe") ?? key;
        var times = Required(key, "times").Values().Skip(1).Select(UInt).Take(1_000_001).ToArray();
        var events = key.Child("values")?.Values().Skip(1).Take(times.Length + 1).ToArray() ?? [];
        if (times.Length is 0 or > 1_000_000 || events.Length > times.Length)
            throw new InvalidDataException($"Invalid key table in {binding.Name}.");

        w.Text(binding.Name);
        w.Write(1u); // RELEVANT stores float channels, with one sample for constant values.
        w.Write(binding.Interpolation);
        w.Write(times.Length);
        w.Alloc[0] = checked(w.Alloc[0] + (uint)times.Length);
        for (int i = 0; i < times.Length; i++)
        {
            if (i > 0 && times[i] < times[i - 1])
                throw new InvalidDataException($"Unordered key times in {binding.Name}.");
            w.Write(times[i]);
            w.Text(i < events.Length ? events[i] : "");
        }

        var tracks = new LtaNode?[bones.Count];
        foreach (var anim in Required(clip, "anims").Find("anim"))
        {
            string name = Required(anim, "parent").Atom(1);
            if (!indices.TryGetValue(name, out int index) || tracks[index] is not null)
                throw new InvalidDataException($"Unknown or duplicate track {name} in {binding.Name}.");
            tracks[index] = Required(Required(anim, "frames"), "posquat");
        }
        for (int i = 0; i < bones.Count; i++)
        {
            if (tracks[i] is { } track)
                WriteTrack(w, track, times.Length, bones[i].Name);
            else
            {
                var bone = bones[i];
                var local = LithTechPoseEvaluator.ReadBind(bone.Matrix);
                if (bone.Parent >= 0)
                    local *= LithTechPoseEvaluator.RigidInverse(LithTechPoseEvaluator.ReadBind(bones[bone.Parent].Matrix));
                WriteChannels(w, [local.Translation], [Quaternion.CreateFromRotationMatrix(local)]);
            }
        }
    }

    private static void WriteTrack(LtbOutput w, LtaNode track, int frameCount, string bone)
    {
        using var values = track.Values().Skip(1).GetEnumerator();
        float Next() => values.MoveNext() ? Float(values.Current) : throw new InvalidDataException($"Truncated posquat on {bone}.");
        var positions = new List<Vector3>();
        var rotations = new List<Quaternion>();
        while (values.MoveNext())
        {
            if (positions.Count == frameCount) throw new InvalidDataException($"Too many frames on {bone}.");
            positions.Add(new Vector3(Float(values.Current), Next(), Next()));
            rotations.Add(new Quaternion(Next(), Next(), Next(), Next()));
        }
        if (positions.Count != 1 && positions.Count != frameCount)
            throw new InvalidDataException($"Incomplete posquat track on {bone}.");
        WriteChannels(w, positions, rotations);
    }

    private static void WriteChannels(LtbOutput w, List<Vector3> positions, List<Quaternion> rotations)
    {
        int p = positions.TrueForAll(v => v == positions[0]) ? 1 : positions.Count;
        int q = rotations.TrueForAll(v => v == rotations[0]) ? 1 : rotations.Count;
        w.Write(p);
        for (int i = 0; i < p; i++) WriteVector(w, positions[i]);
        w.Write(q);
        for (int i = 0; i < q; i++) WriteRotation(w, rotations[i]);
        // The runtime allocates exactly the channel payload, excluding the counts.
        w.Alloc[14] = checked(w.Alloc[14] + (uint)(p * 12 + q * 16));
    }

    private static void WriteVector(LtbOutput w, Vector3 v)
    {
        w.Write(v.X); w.Write(v.Y); w.Write(v.Z);
    }

    private static void WriteRotation(LtbOutput w, Quaternion q)
    {
        float norm = q.LengthSquared();
        if (!float.IsFinite(norm) || norm <= 0) throw new InvalidDataException("Invalid quaternion.");
        w.Write(q.X); w.Write(q.Y); w.Write(q.Z); w.Write(q.W);
    }

    private static LtaNode Required(LtaNode node, string field) =>
        node.Child(field) ?? throw new InvalidDataException($"Missing {field} in {node.Head}.");

    private static Vector3 Vector(LtaNode? node, Vector3 fallback = default)
    {
        if (node is null) return fallback;
        var v = Numbers(node, 3);
        return new Vector3(v[0], v[1], v[2]);
    }

    private static float[] Numbers(LtaNode node, int length)
    {
        var values = node.Values().Skip(1).Take(length + 1).Select(Float).ToArray();
        if (values.Length != length) throw new InvalidDataException($"Expected {length} numbers in {node.Head}.");
        return values;
    }

    private static uint Count(int n, int limit = 65536) =>
        n <= limit ? (uint)n : throw new InvalidDataException("LTB animation count limit exceeded.");

    private static uint UInt(string text) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint n)
            ? n : throw new InvalidDataException($"Invalid unsigned integer {text}.");

    private static float Float(string text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n)
            ? n : throw new InvalidDataException($"Invalid animation number {text}.");
}
