using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace CFRezManager;

// A flip-model surface on the window's composition tree. No CPU framebuffer,
// staging surface, D3DImage bridge or per-frame vertex uploads.
internal sealed class ModelGpuRenderer : IDisposable
{
    private readonly Stack<IDisposable> _resources = new();
    private readonly List<Part> _parts = [];
    private readonly Dictionary<BitmapSource, ID3D11ShaderResourceView> _textures = new(ReferenceEqualityComparer.Instance);
    private ID3D11Device _device = null!;
    private ID3D11DeviceContext _context = null!;
    private IDCompositionDevice _composition = null!;
    private IDCompositionTarget _target = null!;
    private IDCompositionVisual _visual = null!;
    private IDXGISwapChain1 _chain = null!;
    private ID3D11RenderTargetView? _color;
    private ID3D11DepthStencilView? _depth;
    private ID3D11Buffer _frame = null!, _bones = null!;
    private Int32Rect _rect;
    private Matrix4x4 _normalize;
    private int _nodeCount;
    private LithTechNativePose? _lastPose;
    public string AdapterName { get; private set; } = "";

    private sealed record Part(GeometryModel3D Geometry, ID3D11Buffer Vertices, ID3D11Buffer Indices, uint Count)
    {
        public ID3D11ShaderResourceView? Texture;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Vertex(Vector3 Position, Vector2 UV, LithTechVertexSkin Skin);

    private ModelGpuRenderer() { }

    public static ModelGpuRenderer Create(IntPtr window)
    {
        var renderer = new ModelGpuRenderer();
        try
        {
            renderer.Initialize(window);
            return renderer;
        }
        catch
        {
            renderer.Dispose();
            throw;
        }
    }

    private T Own<T>(T resource) where T : IDisposable
    {
        _resources.Push(resource);
        return resource;
    }

    private void Initialize(IntPtr window)
    {
        _device = Own(D3D11.D3D11CreateDevice(DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_0]));
        _context = Own(_device.ImmediateContext);
        using var dxgi = _device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgi.GetAdapter();
        AdapterName = adapter.Description.Description;
        using var factory = adapter.GetParent<IDXGIFactory2>();
        _chain = Own(factory.CreateSwapChainForComposition(_device,
            new SwapChainDescription1(1, 1, swapEffect: SwapEffect.FlipSequential)));
        _composition = Own(DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgi));
        _composition.CreateTargetForHwnd(window, true, out var target).CheckError();
        _target = Own(target);
        _visual = Own(_composition.CreateVisual());
        _visual.SetContent(_chain).CheckError();
        _target.SetRoot(_visual).CheckError();

        var vs = VertexCode.Value.Span;
        _context.VSSetShader(Own(_device.CreateVertexShader(vs)));
        _context.PSSetShader(Own(_device.CreatePixelShader(PixelCode.Value.Span)));
        _context.IASetInputLayout(Own(_device.CreateInputLayout([
            new("POSITION", 0, Format.R32G32B32_Float, 0, 0),
            new("TEXCOORD", 0, Format.R32G32_Float, 12, 0),
            new("BLENDINDICES", 0, Format.R32G32B32A32_SInt, 20, 0),
            new("BLENDWEIGHT", 0, Format.R32G32B32A32_Float, 36, 0)
        ], vs)));
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.RSSetState(Own(_device.CreateRasterizerState(RasterizerDescription.CullNone)));
        _context.PSSetSampler(0, Own(_device.CreateSamplerState(SamplerDescription.LinearWrap)));
        _frame = Own(_device.CreateBuffer(144, BindFlags.ConstantBuffer));
        _bones = Own(_device.CreateBuffer(65536, BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
        _context.VSSetConstantBuffer(0, _frame);
        _context.VSSetConstantBuffer(1, _bones);
    }

    private void Resize(Int32Rect rect)
    {
        if (rect == _rect) return;
        if (rect.Width != _rect.Width || rect.Height != _rect.Height)
        {
            _context.UnsetRenderTargets();
            _color?.Dispose();
            _depth?.Dispose();
            uint w = (uint)rect.Width, h = (uint)rect.Height;
            _chain.ResizeBuffers(2, w, h, Format.Unknown).CheckError();
            using var buffer = _chain.GetBuffer<ID3D11Texture2D>(0);
            _color = _device.CreateRenderTargetView(buffer);
            using var depth = _device.CreateTexture2D(new Texture2DDescription(Format.D32_Float, w, h,
                mipLevels: 1, bindFlags: BindFlags.DepthStencil));
            _depth = _device.CreateDepthStencilView(depth);
            _context.RSSetViewport(0, 0, w, h);
        }
        _visual.SetOffsetX(rect.X).CheckError();
        _visual.SetOffsetY(rect.Y).CheckError();
        _composition.Commit().CheckError();
        _rect = rect;
    }

    public void SetModel(LithTechModelDocument document, Model3DGroup scene, LithTechModelSceneBuilder.Bounds bounds)
    {
        ClearModel();
        _nodeCount = document.NativeSkeleton?.Count ?? 0;
        if (_nodeCount > 1024) throw new NotSupportedException("Skeleton exceeds the shader palette.");
        _normalize = Matrix4x4.CreateTranslation(-(float)bounds.CenterX, -(float)bounds.CenterY, -(float)bounds.CenterZ)
            * Matrix4x4.CreateScale((float)bounds.Scale);
        using var geometries = scene.Children.OfType<GeometryModel3D>().GetEnumerator();
        foreach (var mesh in document.Meshes)
        {
            if (mesh.Vertices.Count == 0 || mesh.TriangleIndices.Count == 0) continue;
            if (!geometries.MoveNext()) throw new InvalidDataException("Missing preview geometry.");
            var skin = mesh.NativeSkinning is { IsDecoded: true } binding ? binding : null;
            int count = checked(mesh.Vertices.Count + (skin?.CornerOverrides.Count ?? 0));
            var vertices = new Vertex[count];
            var indices = mesh.TriangleIndices.ToArray();
            Vertex Read(int index, LithTechVertexSkin weights)
            {
                var p = mesh.Vertices[index];
                var uv = mesh.HasTextureCoordinates ? mesh.TextureCoordinates![index] : default;
                for (int i = 0; i < 4; i++)
                    if (weights.GetWeight(i) != 0 && (uint)weights.GetNode(i) >= _nodeCount)
                        throw new InvalidDataException("Invalid weighted bone.");
                return new(new((float)p.X, (float)p.Y, (float)p.Z), new((float)uv.X, (float)uv.Y), weights);
            }
            for (int i = 0; i < mesh.Vertices.Count; i++) vertices[i] = Read(i, skin?.Vertices[i] ?? default);
            if (skin != null)
            {
                int next = mesh.Vertices.Count;
                foreach (var (corner, weights) in skin.CornerOverrides)
                {
                    vertices[next] = Read(indices[corner], weights);
                    indices[corner] = next++;
                }
            }
            var vb = _device.CreateBuffer(vertices, BindFlags.VertexBuffer, ResourceUsage.Immutable);
            try
            {
                var ib = _device.CreateBuffer(indices, BindFlags.IndexBuffer, ResourceUsage.Immutable);
                _parts.Add(new Part(geometries.Current, vb, ib, (uint)indices.Length));
            }
            catch { vb.Dispose(); throw; }
        }
    }

    public void SetMaterials()
    {
        var used = new HashSet<BitmapSource>(ReferenceEqualityComparer.Instance);
        foreach (var part in _parts)
        {
            part.Texture = null;
            if (part.Geometry.Material is not DiffuseMaterial { Brush: ImageBrush { ImageSource: BitmapSource image } })
                continue;
            used.Add(image);
            if (!_textures.TryGetValue(image, out var view))
                _textures.Add(image, view = Upload(image));
            part.Texture = view;
        }
        foreach (var image in _textures.Keys.Where(image => !used.Contains(image)).ToArray())
        {
            _textures[image].Dispose();
            _textures.Remove(image);
        }
    }

    private ID3D11ShaderResourceView Upload(BitmapSource image)
    {
        if (image.Format != PixelFormats.Bgra32)
            image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        using var texture = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm,
            (uint)image.PixelWidth, (uint)image.PixelHeight, mipLevels: 1,
            usage: ResourceUsage.Dynamic, cpuAccessFlags: CpuAccessFlags.Write));
        var mapped = _context.Map(texture, 0, MapMode.WriteDiscard, MapFlags.None);
        try
        {
            int pitch = checked((int)mapped.RowPitch);
            image.CopyPixels(Int32Rect.Empty, mapped.DataPointer, checked(pitch * image.PixelHeight), pitch);
        }
        finally { _context.Unmap(texture, 0); }
        return _device.CreateShaderResourceView(texture);
    }

    private readonly record struct Frame(Matrix4x4 World, Matrix4x4 ViewProjection, Vector4 Options);

    public void Draw(Int32Rect rect, PerspectiveCamera camera, Matrix3D fit, LithTechNativePose? pose)
    {
        Resize(rect);
        if (pose != null && !ReferenceEquals(pose, _lastPose))
        {
            if (pose.SkinTransforms.Count != _nodeCount) throw new InvalidDataException("Mismatched pose.");
            var mapped = _context.Map(_bones, MapMode.WriteDiscard, MapFlags.None);
            try
            {
                var palette = mapped.AsSpan<Matrix4x4>(_nodeCount);
                for (int i = 0; i < palette.Length; i++) palette[i] = pose.SkinTransforms[i];
            }
            finally { _context.Unmap(_bones); }
        }
        _lastPose = pose;
        var p = camera.Position;
        var d = camera.LookDirection;
        var eye = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
        var view = Matrix4x4.CreateLookAt(eye, eye + new Vector3((float)d.X, (float)d.Y, (float)d.Z), Vector3.UnitY);
        float aspect = (float)rect.Width / rect.Height;
        float fov = 2 * MathF.Atan(MathF.Tan((float)camera.FieldOfView * MathF.PI / 360) / aspect);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(fov, aspect, (float)camera.NearPlaneDistance, (float)camera.FarPlaneDistance);
        var world = _normalize * Matrix4x4.CreateScale((float)fit.M11)
            * Matrix4x4.CreateTranslation((float)fit.OffsetX, (float)fit.OffsetY, (float)fit.OffsetZ);
        var frame = new Frame(world, view * projection, new Vector4(pose == null ? 0 : 1, 0, 0, 0));
        _context.UpdateSubresource(in frame, _frame);
        _context.OMSetRenderTargets(_color!, _depth);
        _context.ClearRenderTargetView(_color!, new Color4(17f/255, 24f/255, 39f/255, 1));
        _context.ClearDepthStencilView(_depth!, DepthStencilClearFlags.Depth, 1, 0);
        uint stride = (uint)Marshal.SizeOf<Vertex>();
        foreach (var part in _parts)
        {
            _context.IASetVertexBuffer(0, part.Vertices, stride, 0);
            _context.IASetIndexBuffer(part.Indices, Format.R32_UInt, 0);
            if (part.Texture == null) _context.PSUnsetShaderResource(0);
            else _context.PSSetShaderResource(0, part.Texture);
            _context.DrawIndexed(part.Count, 0, 0);
        }
        _chain.Present(1, PresentFlags.None).CheckError();
    }

    private void ClearModel()
    {
        _lastPose = null;
        foreach (var part in _parts) { part.Vertices.Dispose(); part.Indices.Dispose(); }
        _parts.Clear();
        foreach (var texture in _textures.Values) texture.Dispose();
        _textures.Clear();
    }

    public void Dispose()
    {
        _target?.SetRoot(null);
        _composition?.Commit();
        _context?.ClearState();
        ClearModel();
        _color?.Dispose();
        _depth?.Dispose();
        while (_resources.TryPop(out var resource)) resource.Dispose();
    }

    private static readonly Lazy<ReadOnlyMemory<byte>> VertexCode = new(() => Compiler.Compile(Shader, "VS", "Preview", "vs_5_0"));
    private static readonly Lazy<ReadOnlyMemory<byte>> PixelCode = new(() => Compiler.Compile(Shader, "PS", "Preview", "ps_5_0"));
    private const string Shader = """
        cbuffer Frame : register(b0) { row_major float4x4 world, viewProjection; float4 options; };
        cbuffer Bones : register(b1) { row_major float4x4 bones[1024]; };
        Texture2D diffuse : register(t0);
        SamplerState tile : register(s0);
        struct Output { float4 position : SV_Position; float2 uv : TEXCOORD0; float3 pointWS : TEXCOORD1; };
        Output VS(float3 position : POSITION, float2 uv : TEXCOORD, int4 nodes : BLENDINDICES, float4 weights : BLENDWEIGHT)
        {
            float4 p = float4(position, 1);
            if (options.x != 0 && any(weights != 0))
            {
                float3 sum = 0;
                [unroll] for (int i = 0; i < 4; i++)
                    if (weights[i] != 0) sum += weights[i] * mul(p, bones[nodes[i]]).xyz;
                p.xyz = sum;
            }
            Output o;
            p = mul(p, world);
            o.pointWS = p.xyz;
            o.position = mul(p, viewProjection);
            o.uv = uv;
            return o;
        }
        float4 PS(Output input) : SV_Target
        {
            float3 normal = normalize(cross(ddx(input.pointWS), ddy(input.pointWS)));
            float lighting = 0.68 + 0.38 * abs(dot(normal, normalize(float3(.35, .55, .75))));
            uint width, height;
            diffuse.GetDimensions(width, height);
            float4 color = width ? diffuse.Sample(tile, input.uv) : float4(.49, .72, .94, 1);
            clip(color.a - 0.04);
            return float4(color.rgb * lighting, 1);
        }
        """;
}
