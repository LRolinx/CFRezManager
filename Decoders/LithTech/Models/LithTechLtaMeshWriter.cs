using System.Globalization;
using System.IO;
using System.Numerics;

namespace CFRezManager;

internal static class LithTechLtaMeshWriter
{
    // LTA deformers address vertices. A shared corner with a different bone
    // assignment needs a separate vertex in every exported channel.
    internal static LithTechMesh SplitWeightSeams(LithTechMesh mesh)
    {
        if (mesh.NativeSkinning is not { IsDecoded: true, RequiresVertexSplit: true } skin)
            return mesh;
        var positions = mesh.Vertices.ToList();
        var sets = Enumerable.Range(0, 4).Select(i => mesh.GetTextureCoordinateSet(i)?.ToList()).ToArray();
        var normals = mesh.NativeNormals?.ToList();
        var colors = mesh.NativeColors?.ToList();
        var basis = mesh.NativeBasis?.ToList();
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
                foreach (var set in sets) set?.Add(set[vertex]);
                normals?.Add(normals[vertex]);
                colors?.Add(colors[vertex]);
                basis?.Add(basis[vertex]);
                weights.Add(binding);
            }
            indices[corner] = target;
        }
        return mesh with
        {
            Vertices = positions, TextureCoordinates = sets[0], TextureCoordinateSets = sets,
            NativeNormals = normals, NativeColors = colors, NativeBasis = basis,
            TriangleIndices = indices, NativeSkinning = new LithTechSkinBinding(skin.Method, weights)
        };
    }

    internal static void WriteLodGroups(TextWriter output, LithTechModelDocument model, string[] names)
    {
        if (model.NativeLodGroups.Count == 0) return;
        output.WriteLine("  (lod-groups (");
        foreach (var group in model.NativeLodGroups)
        {
            output.WriteLine($"   (create-lod-group {LithTechLtaWriter.Quote(group.Name)}");
            output.WriteLine($"    (min-max-offset {group.Minimum} {group.Maximum})");
            var distances = group.Distances.Select(d => d.ToString("R", CultureInfo.InvariantCulture));
            var shapes = group.MeshIndices.Select(i => i.HasValue ? names[i.Value] : "\"NULL\"");
            output.WriteLine($"    (lod-dists ({string.Join(' ', distances)}))");
            output.WriteLine($"    (shapes ({string.Join(' ', shapes)})))");
        }
        output.WriteLine("  ))");
    }

    internal static void WriteShape(TextWriter output, string name, LithTechMesh mesh)
    {
        output.WriteLine($" (shape {name} (geometry (mesh {name}");
        output.WriteLine("  (vertex (");
        foreach (var v in mesh.Vertices)
            output.WriteLine(FormattableString.Invariant($"   ({(float)v.X:R} {(float)v.Y:R} {(float)v.Z:R})"));
        output.WriteLine("  ))");
        if (mesh.NativeNormals is { } normals)
        {
            output.WriteLine("  (normals (");
            foreach (var n in normals) output.WriteLine($"   ({Vector(n)})");
            output.WriteLine("  ))");
        }
        if (mesh.NativeColors is { } colors)
        {
            output.WriteLine("  (colors (");
            foreach (uint color in colors) output.WriteLine($"   {color}");
            output.WriteLine("  ))");
        }
        if (mesh.NativeBasis is { } basis)
        {
            output.WriteLine("  (basis-vectors (");
            foreach (var pair in basis)
                output.WriteLine($"   ({Vector(pair.Tangent)} {Vector(pair.Binormal)})");
            output.WriteLine("  ))");
        }
        for (int set = 0; set < 4; set++)
        {
            if (mesh.GetTextureCoordinateSet(set) is not { } uvs) continue;
            output.WriteLine(set == 0 ? "  (uvs (" : $"  (uvs{set + 1} (");
            foreach (var uv in uvs)
                output.WriteLine(FormattableString.Invariant($"   ({(float)uv.X:R} {(float)uv.Y:R})"));
            output.WriteLine("  ))");
            if (set == 0) WriteFaces(output, "tex-fs", mesh.TriangleIndices);
        }
        WriteFaces(output, "tri-fs", mesh.TriangleIndices);
        output.WriteLine(" ))");
        if (mesh.TextureSlotIndices is { } slots)
            output.WriteLine($"  (texture-indices ({string.Join(' ', slots)}))");
        if (mesh.RenderStyleIndex is int style)
            output.WriteLine($"  (renderstyle-index {style.ToString(CultureInfo.InvariantCulture)})");
        output.WriteLine($"  (render-priority {mesh.RenderPriority})");
        output.WriteLine(" )");
    }

    private static string Vector(Vector3 v) => FormattableString.Invariant($"{v.X:R} {v.Y:R} {v.Z:R}");

    private static void WriteFaces(TextWriter output, string field, IReadOnlyList<int> indices)
    {
        output.WriteLine($"  ({field} (");
        for (int i = 0; i < indices.Count; i += 3)
            output.WriteLine($"   {indices[i]} {indices[i + 1]} {indices[i + 2]}");
        output.WriteLine("  ))");
    }
}
