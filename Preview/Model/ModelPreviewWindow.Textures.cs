using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using static CFRezManager.LocalizedText;

namespace CFRezManager;

public partial class ModelPreviewWindow
{
    private readonly List<(LithTechMesh Mesh, GeometryModel3D Geometry)> _pendingTextures = [];
    private CancellationTokenSource? _textureLoad;
    private PreviewTextureIndex? _textureIndex;
    private static readonly ConditionalWeakTable<ExplorerItem, PreviewTextureIndex> TextureIndexes = new();

    internal void ConfigureTextures(ExplorerItem root)
    {
        _textureIndex = TextureIndexes.GetValue(root, key => new PreviewTextureIndex(key.SourcePath));
        LoadTextures(_models[_modelIndex]);
    }

    internal void ConfigureLocalTextures(string file)
    {
        for (var dir = Directory.GetParent(file); dir?.Parent != null; dir = dir.Parent)
        {
            if (!dir.Name.Equals("Models", StringComparison.OrdinalIgnoreCase) &&
                !dir.Name.Equals("ArmModel", StringComparison.OrdinalIgnoreCase)) continue;
            if (dir.Parent.Parent == null) return;
            _textureIndex = new PreviewTextureIndex(dir.Parent.FullName);
            LoadTextures(_models[_modelIndex]);
            return;
        }
    }

    private async void LoadTextures(ExplorerItem item)
    {
        if (_textureIndex is not { } index || _pendingTextures.Count == 0 ||
            !item.FileExtension.Equals("ltb", StringComparison.OrdinalIgnoreCase)) return;

        string path = item.ArchiveFile?.FullPath ?? item.SourcePath;
        string info = PreviewInfoText.Text;
        PreviewInfoText.Text = T("ModelTexturesLoading") + " · " + info;
        var targets = _pendingTextures.ToArray();
        var meshes = targets.Select(t => t.Mesh).ToArray();
        using var request = new CancellationTokenSource();
        _textureLoad = request;
        int matched = 0;
        try
        {
            await Task.Delay(150, request.Token);
            var images = await Task.Run(() => index.Resolve(path, meshes, request.Token), request.Token);
            if (request.IsCancellationRequested) return;
            for (int i = 0; i < targets.Length; i++)
            {
                if (images[i] is not { } image) continue;
                var material = LithTechModelSceneBuilder.CreateMaterial(image, i);
                material.Freeze();
                targets[i].Geometry.Material = targets[i].Geometry.BackMaterial = material;
                matched++;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        finally
        {
            if (_textureLoad == request) _textureLoad = null;
            if (!request.IsCancellationRequested)
                PreviewInfoText.Text = matched == targets.Length ? info : T("ModelTexturesMissing") + " · " + info;
        }
    }

    // Use a private tree: expanding archives on a worker must not mutate the browser.
    private sealed class PreviewTextureIndex(string folder)
    {
        private readonly SemaphoreSlim _gate = new(1);
        private ExplorerItem? _root;
        private Func<string, int, string?>? _slot;

        public ImageSource?[] Resolve(string path, LithTechMesh[] meshes, CancellationToken token)
        {
            _gate.Wait(token);
            try
            {
                if (_root == null)
                {
                    var root = LithTechObjExportCommand.BuildDirectoryTree(folder);
                    LithTechObjExportCommand.LoadArchives(root, skipUnreadable: true);
                    _root = root;
                }
                token.ThrowIfCancellationRequested();
                var images = new ImageSource?[meshes.Length];
                var lookup = LithTechModelTextureLoader.CreateGlobalResolver(_root);
                if (lookup == null) return images;
                for (int i = 0; i < meshes.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var mesh = meshes[i];
                    if (!string.IsNullOrWhiteSpace(mesh.TexturePath))
                        images[i] = lookup(mesh.TexturePath);
                    if (images[i] != null || mesh.TextureSlotIndices is not { Count: > 0 } slots) continue;
                    _slot ??= LithTechModelTextureConfigIndex.CreatePreviewSlotResolver(_root);
                    // The first stage is the base map. Never display an effect map in its place.
                    string? reference = _slot(path, slots[0]);
                    token.ThrowIfCancellationRequested();
                    if (!string.IsNullOrWhiteSpace(reference)) images[i] = lookup(reference);
                }
                return images;
            }
            finally
            {
                if (_root != null) LithTechModelTextureLoader.ClearDecodedTextureCaches(_root, []);
                _gate.Release();
            }
        }
    }
}
