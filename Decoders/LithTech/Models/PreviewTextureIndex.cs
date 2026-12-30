using System.IO;
using System.Windows.Media;

namespace CFRezManager;

internal sealed class PreviewTextureIndex(string folder)
{
    internal PreviewTextureIndex(ExplorerItem root) : this(root.SourcePath) => _root = root;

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
        LithTechModelDocument document, PreviewMaterials? plan, int skin, int arms, int source, CancellationToken token,
        Dictionary<LithTechMesh, string>? resolvedPaths = null)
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
                string? pathUsed = mesh.TexturePath;
                if (!string.IsNullOrWhiteSpace(pathUsed))
                    images[i] = Read(pathUsed);
                if (images[i] == null && mesh.TextureSlotIndices is { Count: > 0 } stages)
                {
                    int slot = plan.MeshSlots?.GetValueOrDefault(mesh.Name, stages[0]) ?? stages[0];
                    if (!bindings.TryGetValue(slot, out var reference)) continue;
                    if (plan.NamedArmsOnly && slot is 0 or 1 &&
                        plan.Arms.ElementAtOrDefault(arms)?.Paths.ContainsKey(slot) == true &&
                        !(slot == 1 && plan.VerifiedForearmSlot) &&
                        !LithTechModelTextureConfigIndex.IsViewLimb(mesh.Name, slot)) continue;
                    pathUsed = reference;
                    images[i] = Read(reference);
                }
                if (resolvedPaths != null && images[i] != null && pathUsed != null)
                    resolvedPaths[mesh] = pathUsed;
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
