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
}
