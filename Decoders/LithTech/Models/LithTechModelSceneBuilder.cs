using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using MediaColor = System.Windows.Media.Color;

namespace CFRezManager;

internal static class LithTechModelSceneBuilder
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, BitmapSource> DiffuseImages = new();
    private static readonly MediaColor[] MeshColors =
    [
        MediaColor.FromRgb(0x7D, 0xB7, 0xF0),
        MediaColor.FromRgb(0xF5, 0xA6, 0x5B),
        MediaColor.FromRgb(0x86, 0xD3, 0x91),
        MediaColor.FromRgb(0xD8, 0x8C, 0xD8),
        MediaColor.FromRgb(0xF1, 0xD0, 0x6A),
        MediaColor.FromRgb(0x78, 0xD3, 0xD5)
    ];

    public static Model3DGroup CreateScene(LithTechModelDocument document, Func<string, ImageSource?>? textureResolver = null,
        List<Action<LithTechNativePose?>>? poseUpdates = null,
        List<(LithTechMesh Mesh, GeometryModel3D Geometry)>? pendingTextures = null,
        Bounds? modelBounds = null, List<Action>? fallbackMeshes = null)
    {
        var scene = new Model3DGroup();
        scene.Children.Add(new AmbientLight(MediaColor.FromRgb(0x64, 0x6C, 0x78)));
        scene.Children.Add(new DirectionalLight(MediaColor.FromRgb(0xFF, 0xFF, 0xFF), new Vector3D(-0.35, -0.55, -0.75)));
        scene.Children.Add(new DirectionalLight(MediaColor.FromRgb(0x88, 0xA0, 0xC0), new Vector3D(0.55, 0.25, 0.65)));

        Bounds bounds = modelBounds ?? CalculateBounds(document);
        double scale = bounds.Scale;
        int meshIndex = 0;
        var textureCache = new Dictionary<string, ImageSource?>(StringComparer.OrdinalIgnoreCase);
        foreach (LithTechMesh sourceMesh in document.Meshes)
        {
            if (sourceMesh.Vertices.Count == 0 || sourceMesh.TriangleIndices.Count == 0)
            {
                continue;
            }

            Material material = CreateMaterial(sourceMesh, meshIndex, textureResolver, textureCache);
            material.Freeze();
            var geometry = new GeometryModel3D
            {
                Material = material,
                BackMaterial = material
            };
            if (fallbackMeshes == null) geometry.Geometry = CreateMeshGeometry(sourceMesh, bounds, scale);
            else fallbackMeshes.Add(() => geometry.Geometry = CreateMeshGeometry(sourceMesh, bounds, scale));
            bool pending = pendingTextures != null && sourceMesh.HasTextureCoordinates &&
                material is DiffuseMaterial { Brush: SolidColorBrush };
            if (pending) pendingTextures!.Add((sourceMesh, geometry));
            if (poseUpdates is not null && sourceMesh.NativeSkinning is { IsDecoded: true } skin)
            {
                poseUpdates.Add(CreatePoseUpdate(geometry, sourceMesh, skin, bounds, scale));
            }
            else if (fallbackMeshes == null && !pending && geometry.CanFreeze)
            {
                geometry.Freeze();
            }

            scene.Children.Add(geometry);
            meshIndex++;
        }

        if (fallbackMeshes == null && poseUpdates is null && pendingTextures is not { Count: > 0 } && scene.CanFreeze)
        {
            scene.Freeze();
        }

        return scene;
    }

    private static Action<LithTechNativePose?> CreatePoseUpdate(GeometryModel3D geometry, LithTechMesh source,
        LithTechSkinBinding skin, Bounds bounds, double scale)
    {
        var mesh = ((MeshGeometry3D)geometry.Geometry).Clone();
        var vertices = source.Vertices.ToList();
        var bindings = skin.Vertices.ToList();
        foreach (var (corner, binding) in skin.CornerOverrides)
        {
            int original = source.TriangleIndices[corner];
            mesh.TriangleIndices[corner] = vertices.Count;
            mesh.Positions.Add(mesh.Positions[original]);
            if (mesh.TextureCoordinates.Count > 0) mesh.TextureCoordinates.Add(mesh.TextureCoordinates[original]);
            vertices.Add(source.Vertices[original]);
            bindings.Add(binding);
        }
        geometry.Geometry = mesh;
        Point3DCollection rest = mesh.Positions;
        rest.Freeze();
        return pose =>
        {
            if (pose is null)
            {
                mesh.Positions = rest;
                return;
            }
            var positions = new Point3DCollection(vertices.Count);
            for (int i = 0; i < vertices.Count; i++)
            {
                var binding = bindings[i];
                if (binding.Weight0 == 0 && binding.Weight1 == 0 && binding.Weight2 == 0 && binding.Weight3 == 0)
                {
                    positions.Add(rest[i]);
                    continue;
                }
                var p = LithTechPoseEvaluator.SkinVertex(vertices[i], binding, pose.SkinTransforms);
                positions.Add(new Point3D((p.X - bounds.CenterX) * scale, (p.Y - bounds.CenterY) * scale,
                    (p.Z - bounds.CenterZ) * scale));
            }
            positions.Freeze();
            mesh.Positions = positions;
        };
    }

    private static Material CreateMaterial(
        LithTechMesh sourceMesh,
        int meshIndex,
        Func<string, ImageSource?>? textureResolver,
        Dictionary<string, ImageSource?> textureCache)
    {
        ImageSource? texture = null;
        if (sourceMesh.HasTextureCoordinates &&
            !string.IsNullOrWhiteSpace(sourceMesh.TexturePath) &&
            textureResolver is not null)
        {
            string texturePath = sourceMesh.TexturePath.Trim();
            if (!textureCache.TryGetValue(texturePath, out texture))
            {
                texture = textureResolver(texturePath);
                textureCache[texturePath] = texture;
            }
        }

        return CreateMaterial(texture, meshIndex);
    }

    internal static Material CreateMaterial(ImageSource? texture, int meshIndex)
    {
        System.Windows.Media.Brush brush;
        if (texture is not null)
        {
            if (texture is BitmapSource { IsFrozen: true } bitmap)
                texture = DiffuseImages.GetValue(bitmap, LithTechModelTextureLoader.RemoveUnusedZeroAlphaChannel);
            brush = new ImageBrush(texture)
            {
                Stretch = Stretch.Fill,
                TileMode = TileMode.Tile,
                Viewport = new System.Windows.Rect(0, 0, 1, 1),
                ViewportUnits = BrushMappingMode.Absolute
            };
        }
        else
        {
            brush = new SolidColorBrush(MeshColors[meshIndex % MeshColors.Length]);
        }

        brush.Freeze();
        return new DiffuseMaterial(brush);
    }

    private static MeshGeometry3D CreateMeshGeometry(LithTechMesh sourceMesh, Bounds bounds, double scale)
    {
        var mesh = new MeshGeometry3D();
        foreach (LithTechVector3 vertex in sourceMesh.Vertices)
        {
            mesh.Positions.Add(new Point3D(
                (vertex.X - bounds.CenterX) * scale,
                (vertex.Y - bounds.CenterY) * scale,
                (vertex.Z - bounds.CenterZ) * scale));
        }

        if (sourceMesh.HasTextureCoordinates && sourceMesh.TextureCoordinates is not null)
        {
            foreach (LithTechVector2 coordinate in sourceMesh.TextureCoordinates)
            {
                mesh.TextureCoordinates.Add(new System.Windows.Point(coordinate.X, coordinate.Y));
            }
        }

        foreach (int index in sourceMesh.TriangleIndices)
        {
            mesh.TriangleIndices.Add(index);
        }

        mesh.Freeze();
        return mesh;
    }

    internal static Bounds CalculateBounds(LithTechModelDocument document)
    {
        bool hasVertex = false;
        double minX = 0;
        double minY = 0;
        double minZ = 0;
        double maxX = 0;
        double maxY = 0;
        double maxZ = 0;

        foreach (LithTechVector3 vertex in document.Meshes.SelectMany(mesh => mesh.Vertices))
        {
            if (!hasVertex)
            {
                minX = maxX = vertex.X;
                minY = maxY = vertex.Y;
                minZ = maxZ = vertex.Z;
                hasVertex = true;
                continue;
            }

            minX = Math.Min(minX, vertex.X);
            minY = Math.Min(minY, vertex.Y);
            minZ = Math.Min(minZ, vertex.Z);
            maxX = Math.Max(maxX, vertex.X);
            maxY = Math.Max(maxY, vertex.Y);
            maxZ = Math.Max(maxZ, vertex.Z);
        }

        return new Bounds(minX, minY, minZ, maxX, maxY, maxZ);
    }

    internal readonly record struct Bounds(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ)
    {
        public double CenterX => (MinX + MaxX) / 2;
        public double CenterY => (MinY + MaxY) / 2;
        public double CenterZ => (MinZ + MaxZ) / 2;
        public double MaxDimension => Math.Max(MaxX - MinX, Math.Max(MaxY - MinY, MaxZ - MinZ));
        public double Scale => MaxDimension <= 0 ? 1 : 4.5 / MaxDimension;
        public Rect3D NormalizedBox => new((MinX - CenterX) * Scale, (MinY - CenterY) * Scale, (MinZ - CenterZ) * Scale,
            (MaxX - MinX) * Scale, (MaxY - MinY) * Scale, (MaxZ - MinZ) * Scale);
    }
}
