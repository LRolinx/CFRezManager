using System.IO;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CFRezManager;

internal static class PreviewTools
{
    internal static (byte[] Png, IReadOnlyList<ModelExport.Binding> Bindings) Render(ResourceIndex index,
        ResourceEntry entry, byte[] data, int size, double yaw, double pitch, bool textures)
    {
        BitmapSource source;
        IReadOnlyList<ModelExport.Binding> bindings = [];
        if (Path.GetExtension(entry.Path).ToLowerInvariant() is ".ltb" or ".lta" or ".ltc")
        {
            var model = ModelTools.Decode(entry.Path, data);
            var materials = ModelExport.ResolveMaterials(index, entry, model, textures);
            bindings = materials.Bindings;
            source = RenderModel(model, materials, size, yaw, pitch);
        }
        else source = DecodeImage(entry.Path, data);
        int side = Math.Max(source.PixelWidth, source.PixelHeight);
        if (side > size)
        {
            double scale = (double)size / side;
            source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return (output.ToArray(), bindings);
    }

    internal static BitmapSource DecodeImage(string path, byte[] data)
    {
        try
        {
            var image = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".dtx" => DtxThumbnailDecoder.TryDecodeOriginal(data),
                ".dds" => DdsThumbnailDecoder.TryDecodeOriginal(data),
                ".tga" => TgaThumbnailDecoder.TryDecodeOriginal(data),
                ".bin" => CrossFireImageBinDecoder.TryDecodeOriginal(data),
                ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" => DecodeRaster(data),
                _ => throw new InvalidDataException("Unsupported image extension.")
            };
            return image as BitmapSource ?? throw new InvalidDataException("No supported image found.");
        }
        catch (Exception e) when (e is FormatException or ArgumentException or NotSupportedException
            or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            throw new InvalidDataException("Cannot decode image.", e);
        }
    }

    private static BitmapSource DecodeRaster(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > 4096 * 4096)
            throw new InvalidDataException("Raster images must not exceed 16 megapixels.");
        return new CachedBitmap(frame, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    private sealed class Texture
    {
        private readonly int[] pixels;
        private readonly int width, height;

        internal Texture(BitmapSource bitmap)
        {
            width = bitmap.PixelWidth;
            height = bitmap.PixelHeight;
            pixels = new int[width * height];
            new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, width * 4, 0);
        }

        internal int Sample(Vector2 uv, int light)
        {
            int x = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * width), 0, width - 1);
            int y = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * height), 0, height - 1);
            int pixel = pixels[y * width + x];
            int Scale(int channel) => Math.Min(255, ((channel & 255) * light) >> 8);
            return Scale(pixel >> 16) << 16 | Scale(pixel >> 8) << 8 | Scale(pixel);
        }
    }

    // Orthographic projection permits linear interpolation of the first UV set.
    private static BitmapSource RenderModel(LithTechModelDocument model, ModelExport.Materials materials,
        int size, double yaw, double pitch)
    {
        if (model.TriangleCount == 0)
            throw new InvalidDataException("This model has no triangles to preview.");
        if (model.TriangleCount > 1_000_000 || model.VertexCount > 1_000_000)
            throw new InvalidDataException("Preview limit is one million vertices and one million triangles.");

        var rotation = Matrix4x4.CreateRotationY((float)(yaw % 360 * Math.PI / 180)) *
                       Matrix4x4.CreateRotationX((float)(pitch % 360 * Math.PI / 180));
        var points = new Vector3[model.VertexCount];
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        int cursor = 0;
        foreach (var mesh in model.Meshes)
        foreach (var v in mesh.Vertices)
        {
            var p = Vector3.Transform(new Vector3((float)v.X, (float)v.Y, (float)v.Z), rotation);
            if (!float.IsFinite(p.LengthSquared())) throw new InvalidDataException("Invalid model coordinates.");
            points[cursor++] = p;
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }

        // Render at twice the requested resolution, then downsample in the shared PNG encoder.
        int side = size * 2;
        var center = (min + max) / 2;
        var extent = max - min;
        float span = Math.Max(extent.X, extent.Y);
        if (span < 1e-10f) throw new InvalidDataException("Try a different camera angle.");
        float scale = side * .88f / span;
        for (int i = 0; i < points.Length; i++)
        {
            var p = (points[i] - center) * scale;
            points[i] = new Vector3(size + p.X, size - p.Y, p.Z);
        }

        var pixels = new int[side * side];
        var depth = new float[pixels.Length];
        Array.Fill(depth, float.NegativeInfinity);
        for (int y = 0; y < side; y++)
            Array.Fill(pixels, 0x202a38 - 0x010101 * (y * 14 / side), y * side, side);

        // Cap total bounding-box work even if every triangle covers the entire viewport.
        long budget = 128_000_000;
        var textures = new Dictionary<string, Texture>();
        cursor = 0;
        bool visible = false;
        foreach (var mesh in model.Meshes)
        {
            var indices = mesh.TriangleIndices;
            uint count = (uint)mesh.Vertices.Count;
            Texture? texture = null;
            var coords = mesh.GetTextureCoordinateSet(0);
            string key = materials.Selected[mesh];
            if (coords?.Count == mesh.Vertices.Count && materials.Images.TryGetValue(key, out var image)
                && !textures.TryGetValue(key, out texture))
                textures.Add(key, texture = new Texture(image));
            Vector2 UV(int i) => texture == null ? default : new((float)coords![indices[i]].X, (float)coords[indices[i]].Y);
            for (int i = 0; i + 2 < indices.Count; i += 3)
            {
                if ((uint)indices[i] >= count || (uint)indices[i + 1] >= count || (uint)indices[i + 2] >= count)
                    throw new InvalidDataException("Triangle references an invalid mesh vertex.");
                var a = points[cursor + indices[i]];
                var b = points[cursor + indices[i + 1]];
                var c = points[cursor + indices[i + 2]];
                visible |= DrawTriangle(a, b, c, side, pixels, depth, ref budget, texture, UV(i), UV(i + 1), UV(i + 2));
            }
            cursor += mesh.Vertices.Count;
        }
        if (!visible) throw new InvalidDataException("No visible geometry. Try a different camera angle.");
        return BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgr32, null, pixels, side * 4);
    }

    private static bool DrawTriangle(Vector3 a, Vector3 b, Vector3 c, int side, int[] pixels, float[] depth,
        ref long budget, Texture? texture, Vector2 ta, Vector2 tb, Vector2 tc)
    {
        var ab = b - a;
        var ac = c - a;
        var normal = Vector3.Cross(ab, ac);
        if (Math.Abs(normal.Z) < .0001f) return false;
        var min = Vector3.Min(a, Vector3.Min(b, c));
        var max = Vector3.Max(a, Vector3.Max(b, c));
        int left = Math.Max(0, (int)min.X), right = Math.Min(side - 1, (int)max.X);
        int top = Math.Max(0, (int)min.Y), bottom = Math.Min(side - 1, (int)max.Y);
        budget -= (right - left + 1) * (bottom - top + 1);
        if (budget < 0) throw new InvalidDataException("Preview too complex. Reduce size.");

        int color = Shade(Vector3.Normalize(normal.Z < 0 ? -normal : normal));
        int light = 123 + ((color >> 8) & 255) * 3 / 4;
        float inverse = 1 / normal.Z;
        bool visible = false;
        for (int y = top; y <= bottom; y++)
        for (int x = left; x <= right; x++)
        {
            float dx = x + .5f - a.X, dy = y + .5f - a.Y;
            float u = (dx * ac.Y - dy * ac.X) * inverse;
            float v = (dy * ab.X - dx * ab.Y) * inverse;
            if (u < 0 || v < 0 || u + v > 1) continue;
            float z = a.Z + u * ab.Z + v * ac.Z;
            int offset = y * side + x;
            if (z <= depth[offset]) continue;
            depth[offset] = z;
            pixels[offset] = texture == null ? color : texture.Sample(ta + u * (tb - ta) + v * (tc - ta), light);
            visible = true;
        }
        return visible;
    }

    private static int Shade(Vector3 normal)
    {
        float diffuse = Math.Max(0, Vector3.Dot(normal, new Vector3(-.52f, -.69f, .5f)));
        float highlight = MathF.Pow(Math.Max(0, Vector3.Dot(normal, new Vector3(-.3f, -.4f, .866f))), 24);
        float rim = MathF.Pow(1 - normal.Z, 3);
        var light = new Vector3(66, 84, 103) + diffuse * new Vector3(159, 149, 137) +
                    rim * new Vector3(30, 55, 72) + new Vector3(65 * highlight);
        var rgb = Vector3.Clamp(light, Vector3.Zero, new Vector3(255));
        return ((int)rgb.X << 16) | ((int)rgb.Y << 8) | (int)rgb.Z;
    }
}
