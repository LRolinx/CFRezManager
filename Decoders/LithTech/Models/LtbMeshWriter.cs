using System.Globalization;
using System.IO;
using System.Numerics;

namespace CFRezManager;

internal static class LtbMeshWriter
{
    private readonly record struct Weight(int Bone, float Amount);
    private readonly record struct Corner(int Position, Vector3 Normal, Vector2 UV, Vector2 UV2, Vector2 UV3, Vector2 UV4);
    private sealed record Piece(string Name, string[] Shapes, float[] Distances, uint Min, uint Max);

    internal static void Write(LtbOutput w, LtaNode model, IReadOnlyList<LtbBone> bones)
    {
        var names = StringComparer.OrdinalIgnoreCase;
        var skeleton = bones.Select((b, i) => (b.Name, i)).ToDictionary(b => b.Name, b => b.i, names);
        var shapes = model.Children.Where(n => names.Equals(n.Head, "shape") || names.Equals(n.Head, "mesh"))
            .ToDictionary(n => n.Atom(1), names);
        if (model.Find("mesh").Count() != shapes.Count)
            throw new InvalidDataException("Each LTB shape must contain exactly one mesh.");
        var commands = model.Child("on-load-cmds") ?? model;
        var deformers = commands.Find("skel-deformer")
            .ToDictionary(d => Require(d, "target").Atom(1), names);
        var pieces = new List<Piece>();
        var grouped = new HashSet<string>(names);
        foreach (var group in commands.Find("create-lod-group"))
        {
            string[] lods = Require(group, "shapes").Values().Skip(1).ToArray();
            float[] distances = Floats(Require(group, "lod-dists"));
            uint[] offsets = group.Child("min-max-offset")?.Values().Skip(1)
                .Select(s => uint.Parse(s, CultureInfo.InvariantCulture)).ToArray() ?? [0u, (uint)Math.Max(0, lods.Length - 1)];
            if (lods.Length is < 1 or > 64 || lods.Length != distances.Length || offsets.Length != 2 ||
                offsets[1] < offsets[0])
                throw new InvalidDataException("Invalid LOD group: " + group.Atom(1));
            foreach (string lod in lods)
            {
                if (names.Equals(lod, "NULL") && !shapes.ContainsKey(lod)) continue;
                if (!shapes.ContainsKey(lod) || !grouped.Add(lod))
                    throw new InvalidDataException("Unknown or repeated LOD shape: " + lod);
            }
            pieces.Add(new(group.Atom(1), lods, distances, offsets[0], offsets[1]));
        }
        foreach (string name in shapes.Keys)
            if (!grouped.Contains(name)) pieces.Add(new(name, [name], [0], 0, 0));
        foreach (string name in deformers.Keys)
            if (!shapes.ContainsKey(name)) throw new InvalidDataException("Unknown deformer target: " + name);
        if (pieces.Count > 4096) throw new InvalidDataException("Too many LTB pieces.");
        w.Write(w.Alloc[3] = (uint)pieces.Count);
        foreach (var piece in pieces)
        {
            w.Text(piece.Name);
            w.Write(piece.Shapes.Length);
            w.Alloc[8] += (uint)piece.Shapes.Length;
            foreach (float distance in piece.Distances) w.Write(distance);
            w.Write(piece.Min);
            w.Write(piece.Max);
            foreach (string name in piece.Shapes)
            {
                if (names.Equals(name, "NULL") && !shapes.ContainsKey(name))
                {
                    w.Write(new byte[25]); // no materials, style or priority
                    w.Write(7); w.Write(0); w.Write((byte)0); // null object, no data or used nodes
                    continue;
                }
                var shape = shapes[name];
                var mesh = names.Equals(shape.Head, "mesh") ? shape :
                    shape.Child("geometry")?.Child("mesh") ?? Require(shape, "mesh");
                WriteMaterial(w, shape);
                var deformer = deformers.GetValueOrDefault(name);
                int parent = 0;
                if (deformer is null && shape.Child("parent") is { } rigidParent &&
                    !skeleton.TryGetValue(rigidParent.Atom(1), out parent))
                    throw new InvalidDataException($"Unknown rigid parent for {name}.");
                WriteMesh(w, mesh, deformer, skeleton, parent);
            }
        }
    }

    private static void WriteMaterial(LtbOutput w, LtaNode shape)
    {
        int[] slots = Integers(shape.Child("texture-indices")) ?? Integers(shape.Child("texture-index")) ?? [0];
        if (slots.Length > 4) throw new InvalidDataException("LTB supports up to four texture slots per shape.");
        w.Write(slots.Length);
        for (int i = 0; i < 4; i++) w.Write(i < slots.Length ? slots[i] : 0);
        w.Write(Integer(shape.Child("renderstyle-index")?.Atom(1) ?? "0"));
        w.Write(checked((byte)Integer(shape.Child("render-priority")?.Atom(1) ?? "0")));
    }

    private static void WriteMesh(LtbOutput w, LtaNode mesh, LtaNode? deformer, Dictionary<string, int> skeleton, int parent)
    {
        var positions = Vectors(Require(mesh, "vertex"));
        int[] triangles = Integers(Require(mesh, "tri-fs"))!;
        if (positions.Length is 0 or > 65536 || triangles.Length is 0 or > 6000000 ||
            triangles.Length % 3 != 0 || triangles.Any(i => (uint)i >= positions.Length))
            throw new InvalidDataException("Invalid mesh vertex count or triangle indices.");

        var skin = ReadWeights(deformer, positions.Length, skeleton, parent);
        int[] used = skin.SelectMany(v => v).Select(x => x.Bone).Distinct().Order().ToArray();
        if (used.Length > 255 || used[^1] > 255)
            throw new InvalidDataException("LTB used-node list exceeds its 8-bit range.");
        bool rigid = used.Length == 1;
        var normalNode = mesh.Child("normals");
        bool writeNormals = normalNode != null || !rigid;
        var normals = normalNode != null ? Vectors(normalNode) :
            rigid ? new Vector3[positions.Length] : GenerateNormals(positions, triangles);
        int[] normalFaces = FaceIndices(mesh.Child("nrm-fs") ?? mesh.Child("normal-fs"), normals.Length);
        int[] FaceIndices(LtaNode? node, int count)
        {
            int[] faces = Integers(node) ?? triangles;
            if (faces.Length != triangles.Length || faces.Any(i => (uint)i >= count))
                throw new InvalidDataException("Mesh attribute indices are missing or out of range.");
            return faces;
        }

        var uv = new Vector2[4][];
        var uvFaces = new int[4][];
        uint flags = writeNormals ? 3u : 1u;
        for (int i = 0; i < 4; i++)
        {
            string suffix = i == 0 ? "" : (i + 1).ToString(CultureInfo.InvariantCulture);
            if (mesh.Child("uvs" + suffix) is not { } node) continue;
            float[] values = Floats(node);
            if ((values.Length & 1) != 0) throw new InvalidDataException("Incomplete UV pair.");
            uv[i] = new Vector2[values.Length / 2];
            for (int j = 0; j < uv[i].Length; j++) uv[i][j] = new(values[2 * j], values[2 * j + 1]);
            uvFaces[i] = FaceIndices(mesh.Child("tex-fs" + suffix) ?? mesh.Child("tex-fs"), uv[i].Length);
            flags |= 0x10u << i;
        }
        uint[]? colors = mesh.Child("colors")?.Values().Skip(1).Select(s => uint.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        float[]? basis = mesh.Child("basis-vectors") is { } b ? Floats(b) : null;
        if (colors != null && colors.Length != positions.Length || basis != null && basis.Length != positions.Length * 6)
            throw new InvalidDataException("Invalid vertex color or tangent count.");
        if (colors != null) flags |= 4;
        if (basis != null) flags |= 0x100;

        // The D3D index addresses all channels. Reuse each original position's
        // index for its first corner, duplicating only discontinuous attributes.
        Vector2 UV(int set, int corner) => uv[set] == null ? default : uv[set][uvFaces[set][corner]];
        var vertices = Enumerable.Range(0, positions.Length)
            .Select(i => new Corner(i, normals.ElementAtOrDefault(i), uv[0]?.ElementAtOrDefault(i) ?? default,
                uv[1]?.ElementAtOrDefault(i) ?? default, uv[2]?.ElementAtOrDefault(i) ?? default,
                uv[3]?.ElementAtOrDefault(i) ?? default)).ToList();
        var assigned = new bool[positions.Length];
        var splits = new Dictionary<Corner, int>();
        var indices = new ushort[triangles.Length];
        var triangleBones = new HashSet<int>();
        int maxTriangle = 0;
        for (int i = 0; i < triangles.Length; i++)
        {
            int p = triangles[i];
            var corner = new Corner(p, normals[normalFaces[i]], UV(0, i), UV(1, i), UV(2, i), UV(3, i));
            int index = p;
            if (!assigned[p])
            {
                assigned[p] = true;
                vertices[p] = corner;
            }
            else if (vertices[p] != corner && !splits.TryGetValue(corner, out index))
            {
                if (vertices.Count == 65536) throw new InvalidDataException("Mesh exceeds the LTB 16-bit index range at a seam.");
                splits.Add(corner, index = vertices.Count);
                vertices.Add(corner);
            }
            indices[i] = (ushort)index;
            foreach (var weight in skin[p]) triangleBones.Add(weight.Bone);
            if (i % 3 == 2)
            {
                maxTriangle = Math.Max(maxTriangle, triangleBones.Count);
                triangleBones.Clear();
            }
        }

        int width = rigid ? 1 : Math.Max(2, skin.Max(PaletteWidth));
        w.Alloc[5] += (uint)(indices.Length / 3);
        w.Alloc[6] += (uint)vertices.Count;
        w.Alloc[7] += (uint)vertices.Sum(v => skin[v.Position].Length);
        w.Write(rigid ? 4 : 5);
        long sizeOffset = w.BaseStream.Position;
        w.Write(0);
        w.Write(vertices.Count);
        w.Write(indices.Length / 3);
        w.Write(maxTriangle);
        w.Write(width);
        if (!rigid) w.Write(false); // global bone indices
        w.Write(flags);
        w.Write(0); w.Write(0); w.Write(0);
        if (rigid) w.Write(used[0]);
        else
        {
            w.Write(true); // indexed matrix palette
            w.Write(used[0]); w.Write(used[^1]);
        }
        foreach (var vertex in vertices)
        {
            int p = vertex.Position;
            WriteVector(w, positions[p]);
            if (!rigid) WritePalette(w, skin[p], width);
            if (writeNormals) WriteVector(w, vertex.Normal);
            if (colors != null) w.Write(colors[p]);
            if (uv[0] != null) WriteUV(w, vertex.UV);
            if (uv[1] != null) WriteUV(w, vertex.UV2);
            if (uv[2] != null) WriteUV(w, vertex.UV3);
            if (uv[3] != null) WriteUV(w, vertex.UV4);
            if (basis != null)
                for (int i = 0; i < 6; i++) w.Write(basis[p * 6 + i]);
        }
        foreach (ushort index in indices) w.Write(index);
        long end = w.BaseStream.Position;
        w.BaseStream.Position = sizeOffset;
        w.Write(checked((uint)(end - sizeOffset - 4)));
        w.BaseStream.Position = end;
        w.Write((byte)used.Length);
        foreach (int bone in used) w.Write((byte)bone);
    }

    private static Weight[][] ReadWeights(LtaNode? deformer, int count, Dictionary<string, int> skeleton, int parent)
    {
        Weight[] root = [new(parent, 1f)];
        if (deformer == null) return Enumerable.Repeat(root, count).ToArray();
        int[] influences = Require(deformer, "influences").Values().Skip(1).Select(name =>
            skeleton.TryGetValue(name, out int bone) ? bone :
            throw new InvalidDataException("Unknown skin bone: " + name)).ToArray();
        var result = new Weight[count][];
        int vertex = 0;
        var sets = Require(deformer, "weightsets").Children.Single();
        foreach (var row in sets.Children)
        {
            if (vertex >= count) throw new InvalidDataException("Extra skin weight rows.");
            var weights = new List<Weight>(4);
            using var fields = row.Values().GetEnumerator();
            while (fields.MoveNext())
            {
                int slot = Integer(fields.Current);
                if ((uint)slot >= influences.Length || !fields.MoveNext())
                    throw new InvalidDataException("Invalid skin weight pair.");
                float weight = Float(fields.Current);
                if (weight != 0) weights.Add(new(influences[slot], weight));
            }
            if (weights.Count > 4) throw new InvalidDataException("LTB supports four influences per vertex.");
            // D3D infers the last weight. Retain signed weights and exact stored
            // values if the row already sums to one within float precision.
            float sum = weights.Sum(x => x.Amount);
            if (weights.Count != 0 && (!float.IsFinite(sum) || sum <= 0))
                throw new InvalidDataException("Invalid skin weight sum.");
            if (MathF.Abs(sum - 1) > 0.00001f)
                for (int i = 0; i < weights.Count; i++)
                    weights[i] = weights[i] with { Amount = weights[i].Amount / sum };
            result[vertex++] = weights.Count == 0 ? root : weights.ToArray();
        }
        if (vertex != count) throw new InvalidDataException("Skin weights do not match vertex count.");
        return result;
    }

    private static int PaletteWidth(Weight[] row)
    {
        // Omitting the last nonzero weight can change it by one ULP even
        // when the row sums to exactly 1. Reserve the implicit slot for 0
        // in that case, as in the original four-slot D3D stream.
        if (row.Length == 4) return 4;
        float sum = 0;
        for (int i = 0; i < row.Length - 1; i++) sum += row[i].Amount;
        float last = row[^1].Amount;
        return sum + last == 1f && 1f - sum != last ? row.Length + 1 : row.Length;
    }

    private static void WritePalette(BinaryWriter w, Weight[] weights, int width)
    {
        // Pad short rows with zero weights. Any floating-point remainder on
        // the implicit slot must stay with the final real bone.
        for (int i = 0; i < width - 1; i++)
            w.Write(i < weights.Length ? weights[i].Amount : 0f);
        for (int i = 0; i < 4; i++)
            w.Write((byte)weights[Math.Min(i, weights.Length - 1)].Bone);
    }

    private static Vector3[] GenerateNormals(Vector3[] positions, int[] indices)
    {
        var result = new Vector3[positions.Length];
        for (int i = 0; i < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            result[a] += face; result[b] += face; result[c] += face;
        }
        for (int i = 0; i < result.Length; i++)
        {
            float length = result[i].Length();
            result[i] = float.IsFinite(length) && length > 0 ? result[i] / length : Vector3.UnitY;
        }
        return result;
    }

    private static Vector3[] Vectors(LtaNode node)
    {
        var data = Floats(node);
        if (data.Length % 3 != 0) throw new InvalidDataException("Invalid vector array: " + node.Head);
        var vectors = new Vector3[data.Length / 3];
        for (int i = 0; i < vectors.Length; i++) vectors[i] = new(data[i * 3], data[i * 3 + 1], data[i * 3 + 2]);
        return vectors;
    }

    private static void WriteVector(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    private static void WriteUV(BinaryWriter w, Vector2 v) { w.Write(v.X); w.Write(v.Y); }
    private static LtaNode Require(LtaNode parent, string name) =>
        parent.Child(name) ?? throw new InvalidDataException("Missing LTA field: " + name);
    private static int Integer(string s) => int.Parse(s, CultureInfo.InvariantCulture);
    private static float Float(string s) =>
        float.TryParse(s.EndsWith(',') ? s.AsSpan(0, s.Length - 1) : s.AsSpan(),
            NumberStyles.Float, CultureInfo.InvariantCulture, out float f) && float.IsFinite(f)
            ? f : throw new InvalidDataException("Invalid model number: " + s);
    private static int[]? Integers(LtaNode? n) => n?.Values().Skip(1).Select(Integer).ToArray();
    private static float[] Floats(LtaNode n) => n.Values().Skip(1).Select(Float).ToArray();
}
