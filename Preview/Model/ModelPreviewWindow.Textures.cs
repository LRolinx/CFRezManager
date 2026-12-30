using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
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
            if (dir.Name.Equals("ArmModel", StringComparison.OrdinalIgnoreCase) &&
                dir.Parent.Name.Equals("PLAYERVIEW", StringComparison.OrdinalIgnoreCase) &&
                dir.Parent.Parent?.Name.Equals("Models", StringComparison.OrdinalIgnoreCase) == true) continue;
            if (!new[] { "Models", "ArmModel", "UCC", "FX", "FX2", "FX3", "FX_MAP", "FX_MAP2", "MAP2" }
                .Contains(dir.Name, StringComparer.OrdinalIgnoreCase)) continue;
            if (dir.Parent.Parent == null) return;
            _textureIndex = new PreviewTextureIndex(dir.Parent.FullName);
            LoadTextures(_models[_modelIndex]);
            return;
        }
    }

    private PreviewMaterials? _materials;
    private readonly Dictionary<int, ImageSource> _assigned = [];
    private ImageSource?[] _automatic = [];
    private int _skinIndex, _armIndex, _sourceIndex;
    private string _textureInfo = "";

    private void Skin_Click(object sender, RoutedEventArgs e)
    {
        var plan = _materials ??= new([], [], []);
        var menu = new ContextMenu { PlacementTarget = SkinButton };
        void AddChoices(string label, PreviewSkin[] choices, int active, Action<int> select)
        {
            if (choices.Length == 0) return;
            var group = new MenuItem { Header = label };
            foreach (var (choice, i) in choices.Select((value, i) => (value, i)))
            {
                var option = new MenuItem
                {
                    Header = new TextBlock { Text = choice.Label },
                    ToolTip = string.Join(Environment.NewLine, choice.Paths.Values),
                    IsChecked = active == i
                };
                option.Click += (_, _) =>
                {
                    if (_materials != plan || active == i) return;
                    select(i);
                    LoadTextures(_models[_modelIndex]);
                };
                group.Items.Add(option);
            }
            menu.Items.Add(group);
        }
        AddChoices(T("PreviewSkin"), plan.Skins, _skinIndex, i => { _skinIndex = i; _sourceIndex = 0; });
        AddChoices(T("PreviewArms"), plan.Arms, _armIndex, i => { _armIndex = i; _sourceIndex = 0; });
        AddChoices("REZ", plan.Sources, _sourceIndex, i => _sourceIndex = i);
        var manual = new MenuItem { Header = T("PreviewAssign") };
        for (int i = 0; i < _pendingTextures.Count; i++)
        {
            int mesh = i;
            var option = new MenuItem
            {
                Header = new TextBlock { Text = $"{i + 1} · {_pendingTextures[i].Mesh.Name}" },
                IsChecked = _assigned.ContainsKey(i)
            };
            option.Click += async (_, _) =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = "Texture|*.dtx;*.dds;*.tga;*.png;*.jpg;*.jpeg;*.bmp;*.bin"
                };
                if (dialog.ShowDialog(this) != true) return;
                string file = dialog.FileName;
                var image = await Task.Run(() => LithTechModelTextureLoader.TryReadLocalTexture(file));
                if (_closed || !ReferenceEquals(plan, _materials)) return;
                if (image == null) { System.Windows.MessageBox.Show(this, T("PreviewTextureError")); return; }
                _assigned[mesh] = image;
                ApplyTextures();
            };
            manual.Items.Add(option);
        }
        menu.Items.Add(manual);
        if (_assigned.Count != 0)
        {
            var restore = new MenuItem { Header = T("PreviewRestore") };
            restore.Click += (_, _) => { _assigned.Clear(); ApplyTextures(); };
            menu.Items.Add(restore);
        }
        SkinButton.ContextMenu = menu;
        menu.Closed += (_, _) => SkinButton.ContextMenu = null;
        menu.IsOpen = true;
    }

    private void ApplyTextures()
    {
        int missing = 0;
        var materials = new Dictionary<ImageSource, Material>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < _pendingTextures.Count; i++)
        {
            var image = _assigned.GetValueOrDefault(i) ?? _automatic[i];
            if (image == null) missing++;
            if (image == null || !materials.TryGetValue(image, out var material))
            {
                material = LithTechModelSceneBuilder.CreateMaterial(image, i);
                material.Freeze();
                if (image != null) materials.Add(image, material);
            }
            var geometry = _pendingTextures[i].Geometry;
            geometry.Material = geometry.BackMaterial = material;
        }
        PreviewInfoText.Text = missing == 0 ? _textureInfo : $"{T("ModelTexturesMissing")} ({missing}) · {_textureInfo}";
        RequestFrame(materialsChanged: true);
    }

    private async void LoadTextures(ExplorerItem item)
    {
        if (_textureIndex is not { } index || _pendingTextures.Count == 0) return;

        string path = item.ArchiveFile?.FullPath ?? item.SourcePath;
        _textureLoad?.Cancel();
        string info = _textureInfo;
        SkinButton.IsEnabled = false;
        PreviewInfoText.Text = T("ModelTexturesLoading") + " · " + info;
        var document = _document;
        var meshes = _pendingTextures.Select(t => t.Mesh).ToArray();
        using var request = new CancellationTokenSource();
        _textureLoad = request;
        try
        {
            var plan = _materials;
            if (plan == null && item.ArchiveFile != null) plan = index.RecentPlan(item);
            int skin = _skinIndex, arms = _armIndex, source = _sourceIndex;
            if (plan == null) await Task.Delay(80, request.Token);
            var (choices, images) = await Task.Run(() => index.Resolve(path, meshes, document, plan, skin, arms, source, request.Token), request.Token);
            if (request.IsCancellationRequested) return;
            _materials = choices;
            if (plan == null && item.ArchiveFile != null) index.RememberPlan(item, choices);
            if (choices.Skins.Length + choices.Arms.Length + choices.Sources.Length > 0)
            {
                var selectedSource = choices.Sources.ElementAtOrDefault(source)?.Label;
                SkinButton.Content = (selectedSource ?? T(choices.IsPalette ? "PreviewPalette" : "PreviewSkins")) + " ▾";
                SkinButton.ToolTip = string.Join(Environment.NewLine, new[] {
                    choices.Skins.ElementAtOrDefault(skin)?.Label, choices.Arms.ElementAtOrDefault(arms)?.Label, selectedSource
                }.Where(value => value != null));
                SkinButton.Visibility = Visibility.Visible;
                SkinButton.IsEnabled = true;
            }
            _automatic = images;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        finally
        {
            if (_textureLoad == request)
            {
                _textureLoad = null;
                SkinButton.IsEnabled = true;
            }
            if (!request.IsCancellationRequested)
            {
                _materials ??= new([], [], []);
                ApplyTextures();
            }
        }
    }

    // Use a private tree: expanding archives on a worker must not mutate the browser.
    private sealed class PreviewTextureIndex(string folder)
    {
        private readonly SemaphoreSlim _gate = new(1);
        // UI thread only. A physical archive entry identifies one model in this tree.
        // Loose files can change in place, so they always get a fresh plan.
        private readonly Dictionary<ExplorerItem, PreviewMaterials> _plans = new(ReferenceEqualityComparer.Instance);
        private readonly Queue<ExplorerItem> _planOrder = new();

        public PreviewMaterials? RecentPlan(ExplorerItem item) => _plans.GetValueOrDefault(item);

        public void RememberPlan(ExplorerItem item, PreviewMaterials plan)
        {
            if (!_plans.TryAdd(item, plan with { Sources = [] })) return;
            _planOrder.Enqueue(item);
            if (_planOrder.Count > 64) _plans.Remove(_planOrder.Dequeue());
        }
        // Accessed under _gate. Keep only frozen images from this resource tree.
        private readonly Dictionary<string, ImageSource> _recent = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<(string Key, long Bytes)> _order = new();
        private long _bytes;
        // A conflicting logical path resolves to null even when all its archive
        // copies decode. Keep those choices so changing source skips pixel comparison.
        private readonly Dictionary<string, IReadOnlyList<ExplorerItem>> _conflicts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _conflictOrder = new();

        private ImageSource? ReadCached(string key, Func<string, ImageSource?> resolve)
        {
            const long budget = 64L * 1024 * 1024;
            if (_recent.TryGetValue(key, out var hit)) return hit;
            var image = resolve(key);
            if (image is not System.Windows.Media.Imaging.BitmapSource { IsFrozen: true } bitmap) return image;
            long size = (long)bitmap.PixelWidth * bitmap.PixelHeight * Math.Max(4, (bitmap.Format.BitsPerPixel + 7) / 8);
            if (size <= 0 || size > budget) return image;
            while (_bytes + size > budget || _order.Count >= 256)
            {
                var oldest = _order.Dequeue();
                _recent.Remove(oldest.Key);
                _bytes -= oldest.Bytes;
            }
            _recent.Add(key, image);
            _order.Enqueue((key, size));
            _bytes += size;
            return image;
        }
        private ExplorerItem? _root;
        private Func<string, int[], LithTechModelDocument, PreviewMaterials>? _slot;

        public (PreviewMaterials, ImageSource?[]) Resolve(string path, LithTechMesh[] meshes,
            LithTechModelDocument document, PreviewMaterials? plan, int skin, int arms, int source, CancellationToken token)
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
                int[] slots = Path.GetExtension(path).Equals(".ltb", StringComparison.OrdinalIgnoreCase)
                    ? meshes.Where(m => m.TextureSlotIndices is { Count: > 0 })
                        .Select(m => m.TextureSlotIndices![0]).Distinct().ToArray()
                    : [];
                Func<string, ImageSource?>? lookup = null;
                if (plan == null && slots.Length > 0 && _slot == null)
                {
                    Parallel.Invoke(
                        () => lookup = LithTechModelTextureLoader.CreateGlobalResolver(_root),
                        () =>
                        {
                            _slot = LithTechModelTextureConfigIndex.CreatePreviewSlotResolver(_root);
                            if (!token.IsCancellationRequested) plan = _slot(path, slots, document);
                        });
                }
                else
                {
                    lookup = LithTechModelTextureLoader.CreateGlobalResolver(_root);
                    if (plan == null && slots.Length > 0) plan = _slot!(path, slots, document);
                }
                plan ??= new([], [], []);
                token.ThrowIfCancellationRequested();
                if (lookup == null) return (plan, images);
                ImageSource? Read(string key) => ReadCached(key, lookup);
                var bindings = new Dictionary<int, string>(plan.Base);
                foreach (var choice in new[] { plan.Skins.ElementAtOrDefault(skin), plan.Arms.ElementAtOrDefault(arms) })
                    if (choice != null)
                        foreach (var pair in choice.Paths) bindings.TryAdd(pair.Key, pair.Value);
                // If logical copies disagree, offer the physical versions as separate preview choices.
                // Prefer the selected archive for every slot it supplies.
                var sources = new Dictionary<string, Dictionary<int, string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var (slot, reference) in bindings)
                {
                    token.ThrowIfCancellationRequested();
                    if (!_conflicts.TryGetValue(reference, out var copies))
                    {
                        if (Read(reference) != null) continue;
                        copies = LithTechModelTextureLoader.PreviewCopies(_root, reference);
                        if (copies.Count > 1)
                        {
                            _conflicts.Add(reference, copies);
                            _conflictOrder.Enqueue(reference);
                            if (_conflictOrder.Count > 256) _conflicts.Remove(_conflictOrder.Dequeue());
                        }
                    }
                    foreach (var file in copies)
                    {
                        string label = Path.GetRelativePath(folder, file.SourcePath);
                        if (!sources.TryGetValue(label, out var paths)) sources[label] = paths = [];
                        paths[slot] = file.OutputRelativePath;
                    }
                }
                plan = plan with { Sources = sources.OrderByDescending(p => p.Value.Count)
                    .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(p => new PreviewSkin(p.Key, p.Value)).ToArray() };
                // A selected archive may contain only part of the skin. Fill
                // remaining conflicts from the most complete source first.
                for (int i = plan.Sources.Length - 1; i >= 0; i--)
                    foreach (var pair in plan.Sources[i].Paths) bindings[pair.Key] = pair.Value;
                if (plan.Sources.ElementAtOrDefault(source) is { } selected)
                    foreach (var pair in selected.Paths) bindings[pair.Key] = pair.Value;
                for (int i = 0; i < meshes.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var mesh = meshes[i];
                    if (!string.IsNullOrWhiteSpace(mesh.TexturePath))
                        images[i] = Read(mesh.TexturePath);
                    if (images[i] == null && mesh.TextureSlotIndices is { Count: > 0 } stages)
                    {
                        int slot = plan.MeshSlots?.GetValueOrDefault(mesh.Name, stages[0]) ?? stages[0];
                        if (!bindings.TryGetValue(slot, out var reference)) continue;
                        if (plan.NamedArmsOnly && slot is 0 or 1 &&
                            plan.Arms.ElementAtOrDefault(arms)?.Paths.ContainsKey(slot) == true &&
                            !(slot == 1 && plan.VerifiedForearmSlot) &&
                            !LithTechModelTextureConfigIndex.IsViewLimb(mesh.Name, slot)) continue;
                        images[i] = Read(reference);
                    }
                }
                return (plan, images);
            }
            finally
            {
                if (_root != null) LithTechModelTextureLoader.ClearDecodedTextureCaches(_root, []);
                _gate.Release();
            }
        }
    }
}
