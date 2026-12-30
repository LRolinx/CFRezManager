using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text;

namespace CFRezManager;

// Child index zero denotes this file. External paths begin at child index one.
public sealed record LithTechAnimationBinding(int ChildIndex, int Index, string Name, Vector3 Translation)
{
    internal Vector3 Dimensions { get; init; }
}

internal sealed record LtbSocket(int Parent, string Name, Quaternion Rotation, Vector3 Position, Vector3 Scale);
internal sealed record LtbWeightSet(string Name, float[] Weights);

public sealed partial class LithTechAnimation
{
    internal static bool SameBindSkeleton(LithTechModelDocument a, LithTechModelDocument b) =>
        a.NativeSkeleton is { Count: > 1 } left && b.NativeSkeleton is { } right &&
        left.Count == right.Count && left.Zip(right).All(pair =>
            pair.First.Index == pair.Second.Index && pair.First.ParentIndex == pair.Second.ParentIndex &&
            pair.First.Name.Equals(pair.Second.Name, StringComparison.OrdinalIgnoreCase) &&
            pair.First.Flags == pair.Second.Flags &&
            pair.First.GlobalBindMatrix.SequenceEqual(pair.Second.GlobalBindMatrix));

    internal static bool MatchesChild(LithTechModelDocument model, LithTechModelDocument motion, int child)
    {
        var a = model.NativeSkeleton!;
        var b = motion.NativeSkeleton!;
        if (a.Count < 2 || a.Count != b.Count || !a.Zip(b).All(pair =>
            pair.First.Index == pair.Second.Index && pair.First.ParentIndex == pair.Second.ParentIndex &&
            pair.First.Name.Equals(pair.Second.Name, StringComparison.OrdinalIgnoreCase))) return false;
        var bindings = model.NativeAnimationBindings.Where(x => x.ChildIndex == child).ToArray();
        return bindings.Length == 0 || bindings.Select(x => x.Name).SequenceEqual(motion.NativeAnimations.Select(x => x.Name));
    }

    // Some resources retain the same indexed hierarchy with different node names.
    // Track channels are indexed by node, so this is valid only for identical topology and flags.
    internal static bool MatchesIndexedChild(LithTechModelDocument model, LithTechModelDocument motion, int child)
    {
        if (model.NativeSkeleton is not { Count: > 1 } target || motion.NativeSkeleton is not { } source ||
            target.Count != source.Count || !target.Zip(source).All(p =>
                p.First.Index == p.Second.Index && p.First.ParentIndex == p.Second.ParentIndex &&
                p.First.Flags == p.Second.Flags)) return false;
        var bindings = model.NativeAnimationBindings.Where(x => x.ChildIndex == child).ToArray();
        return bindings.Length == 0 || bindings.Select(x => x.Name).SequenceEqual(motion.NativeAnimations.Select(x => x.Name));
    }

    internal readonly record struct Track(Vector3[] Positions, Quaternion[] Rotations);
    private readonly Track[] tracks;

    public string Name { get; }
    public uint[] Times { get; }
    public string[] Events { get; }
    public uint InterpolationMilliseconds { get; }
    public Vector3 Translation { get; internal set; }
    internal Vector3 Dimensions { get; init; }

    internal LithTechAnimation(string name, uint[] times, string[] events, uint interpolation, Track[] tracks)
    {
        Name = name;
        Times = times;
        Events = events;
        InterpolationMilliseconds = interpolation;
        this.tracks = tracks;
    }

    // The engine stores local channels. The pose evaluator applies root translation,
    // node flags and the hierarchy after interpolation.
    public IReadOnlyList<LithTechNodeSample> Sample(int frame)
    {
        if ((uint)frame >= Times.Length) throw new ArgumentOutOfRangeException(nameof(frame));
        var samples = new LithTechNodeSample[tracks.Length];
        for (int i = 0; i < tracks.Length; i++)
        {
            var track = tracks[i];
            Vector3 p = track.Positions.Length switch { 0 => default, 1 => track.Positions[0], _ => track.Positions[frame] };
            Quaternion q = track.Rotations.Length switch { 0 => Quaternion.Identity, 1 => track.Rotations[0], _ => track.Rotations[frame] };
            samples[i] = new LithTechNodeSample(i, p, q);
        }
        return samples;
    }
}

internal ref struct LithTechAnimationReader
{
    private ReadOnlySpan<byte> remaining;
    private LithTechAnimationReader(ReadOnlySpan<byte> data) => remaining = data;

    internal static LithTechModelDocument Attach(LithTechModelDocument model, ReadOnlySpan<byte> data,
        ReadOnlySpan<uint> allocations, IReadOnlyList<LithTechSkeletonNode> hierarchy)
    {
        model = model with { NativeSkeleton = hierarchy.OrderBy(n => n.Index).ToArray() };
        try
        {
            var reader = new LithTechAnimationReader(data);
            return reader.Read(model, allocations, hierarchy);
        }
        catch (InvalidDataException ex)
        {
            // Invalid trailing animation data must not discard usable geometry and skin.
            return model with { NativeAnimationError = ex.Message };
        }
    }

    private LithTechModelDocument Read(LithTechModelDocument model, ReadOnlySpan<uint> allocations,
        IReadOnlyList<LithTechSkeletonNode> hierarchy)
    {
        int masks = Count(65536, allocations[10]);
        var weightSets = new LtbWeightSet[masks];
        for (int i = 0; i < masks; i++)
        {
            string name = Text();
            int weights = Count(hierarchy.Count, (uint)hierarchy.Count);
            var values = new float[weights];
            for (int j = 0; j < weights; j++) values[j] = Float();
            weightSets[i] = new(name, values);
        }
        int children = Count(4096, allocations[4]);
        if (children == 0) throw new InvalidDataException("Missing LTB self model.");
        var paths = new string[children - 1];
        for (int i = 0; i < paths.Length; i++) paths[i] = Text();

        int total = Count(65536, allocations[1]);
        if ((long)total * hierarchy.Count > 4_000_000)
            throw new InvalidDataException("LTB animation track limit exceeded.");
        var clips = new LithTechAnimation[total];
        for (int i = 0; i < total; i++) clips[i] = ReadClip(hierarchy);

        int sockets = Count(65536, allocations[9]);
        var attachments = new LtbSocket[sockets];
        for (int i = 0; i < sockets; i++)
        {
            int parent = Count(hierarchy.Count - 1);
            string name = Text();
            var rotation = new Quaternion(Float(), Float(), Float(), Float());
            attachments[i] = new(parent, name, rotation, Vector(), Vector());
        }
        var bindings = new List<LithTechAnimationBinding>();
        for (int child = 0; child < children; child++)
        {
            int count = Count(65536, child == 0 ? (uint)total : null);
            for (int i = 0; i < count; i++)
            {
                string name = Text();
                Vector3 dimensions = Vector();
                Vector3 translation = Vector();
                if (child == 0)
                {
                    if (!string.Equals(name, clips[i].Name, StringComparison.Ordinal))
                        throw new InvalidDataException($"Self binding {i} does not match clip {clips[i].Name}.");
                    clips[i].Translation = translation;
                }
                bindings.Add(new(child, i, name, translation) { Dimensions = dimensions });
            }
        }
        if (remaining.Length > 3 || remaining.IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("Unexpected bytes after LTB animation bindings.");
        return model with
        {
            NativeChildModels = paths, NativeAnimations = clips, NativeAnimationBindings = bindings,
            NativeWeightSets = weightSets, NativeSockets = attachments
        };
    }

    private LithTechAnimation ReadClip(IReadOnlyList<LithTechSkeletonNode> hierarchy)
    {
        Vector3 dimensions = Vector();
        string name = Text();
        int compression = Count(3);
        uint interpolation = UInt();
        int frames = Count(1_000_000);
        if (frames == 0 || frames > remaining.Length / 6)
            throw new InvalidDataException($"Empty or truncated LTB key table in {name}.");
        var times = new uint[frames];
        var events = new string[frames];
        for (int i = 0; i < frames; i++)
        {
            times[i] = UInt();
            if (i > 0 && times[i] < times[i - 1])
                throw new InvalidDataException($"Unordered LTB key times in {name}.");
            events[i] = Text();
        }

        // Channel order follows serialized tree traversal, not necessarily node index order.
        var tracks = new LithTechAnimation.Track[hierarchy.Count];
        foreach (var node in hierarchy)
        {
            if (compression == 0 && Take(1)[0] != 0)
                throw new InvalidDataException($"Vertex animation in {name} is not a skeletal track.");
            int positions = ChannelCount(compression, frames, compression == 2 ? 6 : 12);
            var p = positions == 0 ? Array.Empty<Vector3>() : new Vector3[positions];
            for (int i = 0; i < positions; i++)
                p[i] = compression == 2 ? new(Short() / 16f, Short() / 16f, Short() / 16f) : Vector();
            bool packed = compression is 2 or 3;
            int rotations = ChannelCount(compression, frames, packed ? 8 : 16);
            var q = rotations == 0 ? Array.Empty<Quaternion>() : new Quaternion[rotations];
            for (int i = 0; i < rotations; i++)
            {
                q[i] = packed
                    ? new(Short() / 32767f, Short() / 32767f, Short() / 32767f, Short() / 32767f)
                    : new(Float(), Float(), Float(), Float());
                float norm = q[i].LengthSquared();
                if (!float.IsFinite(norm) || norm <= 0)
                    throw new InvalidDataException($"Invalid rotation in {name} at node {node.Index}.");
            }
            tracks[node.Index] = new(p, q);
        }
        return new(name, times, events, interpolation, tracks) { Dimensions = dimensions };
    }

    private int ChannelCount(int compression, int frames, int stride)
    {
        int count = compression == 0 ? frames : Count(frames);
        if ((count > 1 && count != frames) || count > remaining.Length / stride)
            throw new InvalidDataException("Partial or truncated LTB animation channel.");
        return count;
    }

    private ReadOnlySpan<byte> Take(int size)
    {
        if ((uint)size > remaining.Length) throw new InvalidDataException("Truncated LTB animation section.");
        var value = remaining[..size];
        remaining = remaining[size..];
        return value;
    }

    private int Count(int limit, uint? expected = null)
    {
        uint value = UInt();
        if (value > limit || expected.HasValue && expected.Value != value)
            throw new InvalidDataException($"Invalid LTB animation count {value}.");
        return (int)value;
    }

    private uint UInt() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    private short Short() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));
    private Vector3 Vector() => new(Float(), Float(), Float());
    private float Float()
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(Take(4));
        return float.IsFinite(value) ? value : throw new InvalidDataException("Nonfinite LTB animation value.");
    }
    private string Text()
    {
        int length = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        if (length > 4096) throw new InvalidDataException("LTB animation string exceeds 4096 bytes.");
        return Encoding.GetEncoding(949).GetString(Take(length)).TrimEnd('\0');
    }
}
