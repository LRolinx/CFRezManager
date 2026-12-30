using System.IO;

namespace CFRezManager;

internal sealed record PreviewSkin(string Label, IReadOnlyDictionary<int, string> Paths);
internal sealed record PreviewMaterials(Dictionary<int, string> Base, PreviewSkin[] Skins, PreviewSkin[] Arms)
{
    public PreviewSkin[] Sources { get; init; } = [];
    public bool IsPalette { get; init; }
    public bool NamedArmsOnly { get; init; }
    public bool VerifiedForearmSlot { get; init; }
    public IReadOnlyDictionary<string, int>? MeshSlots { get; init; }
}

internal static partial class LithTechModelTextureConfigIndex
{
    private static ExplorerItem[] PreviewModelItems(TextureConfigIndex index, IReadOnlySet<string> scope)
    {
        var items = index.ModelResourceItems;
        var lookup = index.PreviewModelNumbers ??= items.Select((item, i) => (item, i))
            .ToLookup(p => NormalizeModelResourcePath(GetModelResourcePath(p.item)), p => p.i,
                StringComparer.OrdinalIgnoreCase);
        return scope.SelectMany(path => lookup[path]).Order().Select(i => items[i]).ToArray();
    }

    private sealed class PreviewLtcRows(IReadOnlyList<CrossFireLtcModelTextureMapping> rows)
    {
        private readonly ILookup<string, int> _paths = rows.Select((row, i) => (row, i))
            .ToLookup(p => NormalizeExtensionlessModelReference(p.row.ModelReference), p => p.i,
                StringComparer.OrdinalIgnoreCase);
        private readonly ILookup<string, int> _identities = rows
            .SelectMany((row, i) => row.IdentityAliases.Where(IsWeaponTextIdentityAlias).Select(key => (key, i)))
            .ToLookup(p => p.key, p => p.i, StringComparer.OrdinalIgnoreCase);

        public CrossFireLtcModelTextureMapping[] Select(IReadOnlySet<string> scope) =>
            scope.SelectMany(path => _paths[path]).Order().Select(i => rows[i]).ToArray();

        // Alias uniqueness is table-wide, even when only one model is being previewed.
        public CrossFireLtcModelTextureMapping[] Related(IEnumerable<CrossFireLtcModelTextureMapping> selected) =>
            selected.SelectMany(row => row.IdentityAliases).Where(IsWeaponTextIdentityAlias)
                .Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(key => _identities[key])
                .Distinct().Order().Select(i => rows[i]).ToArray();
    }

    // The scope builder and the slot resolver both visit CFT rows. Index every
    // entry point, then preserve original row order for conflict resolution.
    private static IEnumerable<CftModelTextureMapping> PreviewRows(TextureConfigIndex index,
        TextureConfigItem table, IEnumerable<string> paths)
    {
        var rows = ReadCftMappings(table.Item, index);
        if (rows.Count == 0) return [];
        if (!index.PreviewRowNumbers.TryGetValue(table.Item, out var lookup))
        {
            lookup = rows.SelectMany((row, i) => Keys(row).Select(key => (key, i)))
                .ToLookup(pair => pair.key, pair => pair.i, StringComparer.OrdinalIgnoreCase);
            index.PreviewRowNumbers.Add(table.Item, lookup);
        }
        return paths.SelectMany(path => lookup[path]).Distinct().Order().Select(i => rows[i]);

        IEnumerable<string> Keys(CftModelTextureMapping row)
        {
            if (!row.HasTypedRowContext) yield break;
            yield return NormalizeExtensionlessModelReference(row.ModelReference);
            foreach (var related in GetCftRelatedModelReferences(table.Path, row))
                yield return NormalizeExtensionlessModelReference(related);
            if (FindVerifiedCftDeclaredModelPathAlias(table.Path, row) is { } alias)
                yield return NormalizeExtensionlessModelReference(alias.PhysicalModelPath);
            if (Path.GetFileName(table.Path).Equals("CharacterPvItem.CFT", StringComparison.OrdinalIgnoreCase) &&
                row.ModelColumn.Equals("_SocketItemModelFile", StringComparison.OrdinalIgnoreCase))
            {
                string prefix = NormalizeKey(row.ModelReference);
                yield return NormalizeExtensionlessModelReference(prefix + "_M.ltb");
                yield return NormalizeExtensionlessModelReference(prefix + "_F.ltb");
            }
        }
    }

    internal static Func<string, int[], LithTechModelDocument, PreviewMaterials> CreatePreviewSlotResolver(ExplorerItem root)
    {
        // Isolate preview caches from full export, which can expand unscoped mappings.
        var index = BuildIndex(root) with { PreviewOnly = true };
        var companions = new Lazy<Dictionary<string, string?>>(() => ViewCompanions(index));
        var effects = new Lazy<Dictionary<string, List<Dictionary<int, string>>>>(() => EffectTextures(index));
        var knownMeshes = new Lazy<Func<string, string, int, IReadOnlyList<string>>>(() =>
            LithTechModelMeshTextureResolver.CreateKnownPreviewResolver(index.ResourcePaths));
        var sceneFamilies = new Lazy<Func<string, int[], Dictionary<int, string>>>(() =>
            LithTechModelMeshTextureResolver.CreateSceneFamilyResolver(index.ResourcePaths));

        Lazy<ILookup<string, CftModelTextureMapping>> Rows(string table) => new(() => index.AllItems
            .Where(file => Path.GetFileName(file.Path).Equals(table, StringComparison.OrdinalIgnoreCase))
            .SelectMany(file => ReadCftMappings(file.Item, index))
            .Where(row => row.HasTypedRowContext)
            .ToLookup(row => NormalizeModelResourcePath(row.ModelReference), StringComparer.OrdinalIgnoreCase));
        var characters = Rows("CharacterType.cft");
        var armPalettes = new Dictionary<string, PreviewSkin[]>(StringComparer.OrdinalIgnoreCase);
        var items = Rows("CharacterItem.cft");
        var uccModels = Rows("UCCAssetModel.cft");
        var uccActors = Rows("UCCAsset_CustomActor.cft");
        var palette = new Lazy<CrossFireUccAssetCatalog?>(() => TryBuildUccAssetCatalog(index.AllItems));
        return (reference, slots, document) =>
        {
            string path = NormalizeModelResourcePath(reference);
            if (!IsKnownModelPathRoot(path))
            {
                string key = NormalizeKey(reference);
                int start = new[] { "/FX/", "/FX2/", "/FX3/", "/FX_MAP/", "/FX_MAP2/", "/MAP2/" }
                    .Max(folder => key.LastIndexOf(folder, StringComparison.OrdinalIgnoreCase));
                if (start >= 0) key = key[(start + 1)..];
                bool inherited = false;
                if (key.StartsWith("MAP2/", StringComparison.OrdinalIgnoreCase) && !effects.Value.ContainsKey(key))
                {
                    string fx = "FX2/" + key["MAP2/".Length..];
                    if (effects.Value.ContainsKey(fx) && MatchesEffectCopies(index, fx, document))
                    {
                        key = fx;
                        inherited = true;
                    }
                }
                // These numbered scene copies have no FXF row. Require an exact
                // geometry, index, UV and slot match to the catalog model.
                const string breakModel = "FX2/AI/AI_Break/AI2_Break.ltb";
                if (!effects.Value.ContainsKey(key) && IsBreakSceneCopy(key) &&
                    effects.Value.ContainsKey(breakModel) && MatchesEffectCopies(index, breakModel, document))
                {
                    key = breakModel;
                    inherited = true;
                }
                if (!effects.Value.TryGetValue(key, out var sets))
                {
                    // Only infer a single diffuse slot for models absent from the FX catalog.
                    var candidate = MatchEffectTexture(key, slots, index.ResourcePaths.Contains);
                    return candidate == null ? new([], [], []) : new([], [new PreviewSkin(Path.GetFileName(candidate), new Dictionary<int, string> { [0] = candidate })], []);
                }
                var variants = DistinctSkins(sets.Select(set => set.Where(pair => slots.Contains(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value)), Path.GetFileNameWithoutExtension(key));
                return new([], variants, []) { IsPalette = inherited };
            }
            if (path.StartsWith("UCC/ModelAssets/", StringComparison.OrdinalIgnoreCase))
            {
                var ucc = UccTextures(index, path, document);
                var declared = UccSkins(uccModels.Value[path].Concat(uccActors.Value[path]), slots, index, path);
                if (declared.Length > 0)
                {
                    foreach (var slot in declared.SelectMany(s => s.Paths.Keys)) ucc.Remove(slot);
                    return new(ucc, declared, []);
                }
                if (slots.Contains(0) && !ucc.ContainsKey(0) &&
                    path.StartsWith("UCC/ModelAssets/UCC_Object/", StringComparison.OrdinalIgnoreCase) &&
                    palette.Value is { } catalog)
                {
                    // A standalone object has no placement selector. Offer only the object's own palette.
                    var options = catalog.ObjectsByName.Values
                        .Where(o => NormalizeModelResourcePath(o.ModelReference).Equals(path, StringComparison.OrdinalIgnoreCase))
                        .SelectMany(o => o.AllowedTextureIds).Distinct()
                        .Select(id => catalog.TexturesById.GetValueOrDefault(id)?.TextureReference)
                        .OfType<string>().Where(index.ResourcePaths.Contains)
                        .Select(texture => new Dictionary<int, string> { [0] = texture });
                    var paletteSkins = DistinctSkins(options, Path.GetFileName(path));
                    if (paletteSkins.Length > 0) return new(ucc, paletteSkins, []) { IsPalette = true };
                }
                if (ucc.Count > 0 && slots.All(s => s == 31 || ucc.ContainsKey(s))) return new(ucc, [], []);
            }
            if (path.StartsWith("ArmModel/", StringComparison.OrdinalIgnoreCase) &&
                CharacterArmSkins(index, characters.Value[path], path, slots, document) is { Length: > 0 } choices)
                return new([], choices, []);
            if (path.StartsWith("Models/Character/", StringComparison.OrdinalIgnoreCase) &&
                CharacterBodySkins(index, characters.Value[path], path, slots, document) is { Length: > 0 } bodies)
                return new([], bodies, []);
            if (path.StartsWith("Models/SocketItem/", StringComparison.OrdinalIgnoreCase) &&
                SocketSkins(items.Value[path], slots, index.ResourcePaths.Contains, Path.GetFileName(path)) is { Length: > 0 } accessories)
                return new([], accessories, []);
            index.PreviewLtc ??= Task.Run(() => ReadLtcMappings(index.LtcItems, parallel: true));
            var dictionary = GetModelTextureSlotDictionary(index, path);
            var common = new Dictionary<int, string>();
            foreach (int slot in slots)
            {
                if (slot is < 0 or > MaxTextureSlotIndex) continue;
                string? texture = ResolveBaseSlot(index, dictionary, path, slot);
                if (!string.IsNullOrWhiteSpace(texture)) common.Add(slot, texture);
            }
            if (path.StartsWith("UCC/ModelAssets/", StringComparison.OrdinalIgnoreCase))
                foreach (var pair in UccTextures(index, path, document)) common.TryAdd(pair.Key, pair.Value);

            int[] missing = slots.Where(s => !common.ContainsKey(s)).ToArray();
            if (missing.Length == 0) return new(common, [], []);
            var skins = SkinChoices(dictionary, path, missing)
                .OrderByDescending(skin => skin.Paths.Values.Count(index.ResourcePaths.Contains))
                .ToArray();
            if (skins.Length == 0 && path.StartsWith("Models/", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("Models/PLAYERVIEW/", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("Models/SocketItem/", StringComparison.OrdinalIgnoreCase))
            {
                Dictionary<int, string> Family(string model, int[] indices, LithTechModelDocument source)
                {
                    var numbered = sceneFamilies.Value(model, indices);
                    if (numbered.Count > 0 || !model.StartsWith("Models/Character/AIMode/", StringComparison.OrdinalIgnoreCase))
                        return numbered;
                    var names = source.Meshes.Where(m => m.TextureSlotIndices is [_, ..])
                        .ToLookup(m => m.TextureSlotIndices![0], m => m.Name.Trim().ToLowerInvariant());
                    return NpcFamily("ModelTextures/" + model["Models/".Length..], indices, names, index.ResourcePaths.Contains);
                }
                var family = Family(path, slots, document);
                if (family.Count == 0 && path.StartsWith("Models/Character/", StringComparison.OrdinalIgnoreCase))
                    family = CutsceneActorSlots(index, MotionParent(path) ?? path, document);
                if (family.Count == 0 && path.Contains("/MatineeData/", StringComparison.OrdinalIgnoreCase))
                    family = MatineeFamily(index, MotionParent(path) ?? path, document, sceneFamilies.Value);
                if (family.Count == 0 && MotionParent(path) is { } parent)
                {
                    family = Family(parent, slots, document);
                    bool merged = slots is [0] && document.Meshes.Count > 1 &&
                        path.StartsWith("Models/Character/", StringComparison.OrdinalIgnoreCase);
                    if (family.Count > 0 || merged)
                    {
                        var copies = PreviewModelItems(index, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { parent })
                            .Where(item => item.FileExtension.Equals("ltb", StringComparison.OrdinalIgnoreCase)).ToArray();
                        var decoded = new Dictionary<string, LithTechModelDocument?>(StringComparer.OrdinalIgnoreCase);
                        if (merged && copies.Length > 0 && family.Count == 0)
                        {
                            var models = copies.Select(copy => TryDecodeSlotInheritanceModel(copy,
                                GetModelResourcePath(copy), decoded)).ToArray();
                            if (models[0] is { } first && SplitMotionSlots(document, models) is { } split)
                            {
                                var restored = Family(parent, split.Values.Distinct().ToArray(), first);
                                if (restored.Count > 0) return new(restored, [], []) { MeshSlots = split };
                            }
                        }
                        foreach (int slot in family.Keys.ToArray())
                        {
                            if (copies.Length == 0 || GetPlayerViewArmTextureUvSignature(document, slot) is not { } signature ||
                                !copies.All(copy => TryDecodeSlotInheritanceModel(copy, GetModelResourcePath(copy), decoded)
                                    is { } model && GetPlayerViewArmTextureUvSignature(model, slot) == signature))
                                family.Remove(slot);
                        }
                    }
                }
                if (family.All(pair => !common.TryGetValue(pair.Key, out var existing) ||
                    existing.Equals(pair.Value, StringComparison.OrdinalIgnoreCase)))
                {
                    foreach (var pair in family) common.TryAdd(pair.Key, pair.Value);
                    missing = missing.Where(slot => !common.ContainsKey(slot)).ToArray();
                    if (missing.Length == 0) return new(common, [], []);
                }
            }
            if (path.StartsWith("Models/", StringComparison.OrdinalIgnoreCase))
            {
                var alternatives = new Dictionary<int, IReadOnlyList<string>>();
                foreach (int slot in missing.Where(s => !skins.Any(skin => skin.Paths.ContainsKey(s))))
                {
                    var meshes = document.Meshes.Where(m => m.TextureSlotIndices is [var primary, ..] && primary == slot);
                    var matches = meshes.Select(m => knownMeshes.Value(path + ".ltb", m.Name, slot)).ToArray();
                    if (matches.Length == 0 || matches[0].Count == 0 ||
                        matches.Any(set => !set.SequenceEqual(matches[0], StringComparer.OrdinalIgnoreCase))) continue;
                    if (matches[0].Count == 1) common[slot] = matches[0][0];
                    else alternatives.Add(slot, matches[0]);
                }
                // Multiple atlases are alternatives for the whole model, not an ordered list of slots.
                if (skins.Length == 0 && alternatives.Count == missing.Length &&
                    alternatives.Values.All(v => v.SequenceEqual(alternatives.Values.First(), StringComparer.OrdinalIgnoreCase)))
                {
                    return new(common, alternatives.Values.First().Select(texture =>
                        new PreviewSkin(Path.GetFileName(texture), missing.ToDictionary(s => s, _ => texture))).ToArray(), [])
                        { IsPalette = true };
                }
                missing = missing.Where(slot => !common.ContainsKey(slot)).ToArray();
                if (missing.Length == 0) return new(common, [], []);
            }
            // A missing body file should not suppress a separately named face or hair texture.
            if (path.StartsWith("Models/Character/", StringComparison.OrdinalIgnoreCase))
            {
                foreach (int slot in missing.Where(s => !skins.Any(skin => skin.Paths.ContainsKey(s))))
                {
                    var names = document.Meshes.Where(m => m.TextureSlotIndices is [var primary, ..] && primary == slot)
                        .Select(m => m.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
                    if (names.Length != 1 || !names[0].Contains('_') ||
                        !index.TexturePathsByBaseName.TryGetValue(GetTextureBaseNameKey(names[0], ".dtx"), out var paths))
                        continue;
                    var matches = paths.Where(p => p.StartsWith("ModelTextures/Character/", StringComparison.OrdinalIgnoreCase)
                        && Path.GetFileNameWithoutExtension(p).Equals(names[0], StringComparison.OrdinalIgnoreCase))
                        .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
                    if (matches.Length == 1) common[slot] = matches[0];
                }
            }
            if (slots is [0] && skins.Length == 0 && path.StartsWith("Models/SocketItem/", StringComparison.OrdinalIgnoreCase))
            {
                var matches = SocketTextureCandidates(path, index.ResourcePaths.Contains);
                if (matches.Length > 0)
                    return new([], DistinctSkins(matches.Select(p => new Dictionary<int, string> { [0] = p }),
                        Path.GetFileName(path)), []) { IsPalette = true };
            }
            AddMatchingBaseSlots(index, dictionary, path, document, missing, skins, common);
            var arms = ArmChoices(dictionary, path, missing.Except(skins.SelectMany(s => s.Paths.Keys)).Except(common.Keys).ToArray(), document);
            if (slots is [0] && skins.Length == 0 && path.EndsWith("_M-motion", StringComparison.OrdinalIgnoreCase)
                && ViewTextureCandidate(path[..^"_M-motion".Length], index.ResourcePaths.Contains) is { } motion)
                return new([], [new PreviewSkin(Path.GetFileName(motion), new Dictionary<int, string> { [0] = motion })], [])
                    { IsPalette = true };
            bool namedHand = document.Meshes.Any(m => m.TextureSlotIndices is [0, ..] && IsViewLimb(m.Name, 0));
            bool namedArm = document.Meshes.Any(m => m.TextureSlotIndices is [1, ..] && IsViewLimb(m.Name, 1));
            var limbSlots = arms.Length == 0 && path.StartsWith("Models/PLAYERVIEW/", StringComparison.OrdinalIgnoreCase) &&
                !common.ContainsKey(0) && !common.ContainsKey(1) && !skins.Any(s => s.Paths.ContainsKey(0) || s.Paths.ContainsKey(1))
                ? RemapViewLimbs(document.Meshes, missing.Except(skins.SelectMany(s => s.Paths.Keys))
                    .Except(common.Keys).ToHashSet()) : null;
            bool verifiedForearm = limbSlots == null && namedHand && !namedArm && IsArmSlot(document, 1);
            bool namedPair = limbSlots != null || namedHand && (namedArm || verifiedForearm);
            bool externalView = path.StartsWith("Models/Ampoule/PV-", StringComparison.OrdinalIgnoreCase);
            bool view = path.StartsWith("Models/PLAYERVIEW/", StringComparison.OrdinalIgnoreCase);
            bool paired = namedPair || arms.Any(a => a.Paths.ContainsKey(0) && a.Paths.ContainsKey(1));
            if (common.Count == 0 && skins.Length == 0 && arms.Length == 0 && slots is [0] &&
                document.Meshes.All(m => m.HasAuthoritativeTextureBindings && m.TextureSlotIndices is [0]))
            {
                var single = SingleSlotCandidate(path, index.ResourcePaths.Contains) ?? MagazineCandidate(index, path, document);
                if (single != null)
                    return new([], [new PreviewSkin(Path.GetFileName(single), new Dictionary<int, string> { [0] = single })], [])
                        { IsPalette = true };
            }
            bool inferred = false;
            if (arms.Length == 0 && !common.ContainsKey(0) && !common.ContainsKey(1) &&
                !skins.Any(s => s.Paths.ContainsKey(0) || s.Paths.ContainsKey(1)) &&
                MatchedLimbPair(path, document.Meshes, index.ResourcePaths.Contains) is { } pairChoice)
            {
                arms = [pairChoice];
                inferred = true;
                if (!view) return new(common, skins, arms) { IsPalette = true };
            }
            if (view || externalView && paired)
            {
                if (namedPair && arms.Length == 0 && skins.Any(IsHandArmPair) &&
                    skins.All(s => IsHandArmPair(s) || s.Paths.Keys.All(slot => slot > 1)))
                {
                    // Independent CFT arm pairs and surface materials can both be active.
                    // Keep any context that explicitly binds both groups intact.
                    arms = skins.Where(IsHandArmPair).ToArray();
                    skins = skins.Where(s => !IsHandArmPair(s)).ToArray();
                }
                if (namedPair && arms.Length == 0 && (limbSlots != null || missing.Contains(0) && missing.Contains(1)) &&
                    !skins.Any(s => s.Paths.ContainsKey(0) || s.Paths.ContainsKey(1)) &&
                    !common.ContainsKey(0) && !common.ContainsKey(1))
                {
                    string side = path.EndsWith("_GR", StringComparison.OrdinalIgnoreCase) ? "GR" :
                        path.EndsWith("_BL", StringComparison.OrdinalIgnoreCase) ? "BL" : "";
                    string preferred = path.Contains("_WOMAN", StringComparison.OrdinalIgnoreCase)
                        ? "FVIEW_HAND_WOMAN" : "FVIEW_HAND_SOV";
                    string key = side + preferred;
                    if (!armPalettes.TryGetValue(key, out var paletteArms))
                    {
                        var rows = characters.Value.SelectMany(group => group).Where(row =>
                            row.ModelColumn.TrimStart('_').StartsWith(side, StringComparison.OrdinalIgnoreCase) &&
                            row.ModelColumn.EndsWith("PVArmModel", StringComparison.OrdinalIgnoreCase));
                        var pair = new CftPlayerViewRoleSlotMap([0], [1], "Fview mesh names");
                        paletteArms = CharacterArmSkins(index, rows, preferred, [0, 1], pair);
                        armPalettes.Add(key, paletteArms);
                    }
                    arms = paletteArms;
                    inferred = arms.Length > 0;
                }
                bool Free(int slot) => missing.Contains(slot) && !common.ContainsKey(slot) &&
                    !skins.Any(s => s.Paths.ContainsKey(slot)) && !arms.Any(a => a.Paths.ContainsKey(slot));
                if (view && Free(2) && (!slots.Contains(3) || Free(3)) &&
                    WaveGoldMaterials(path, document.Meshes, index.ResourcePaths.Contains) is { } wave)
                {
                    foreach (var pair in wave) common.Add(pair.Key, pair.Value);
                }
                if (view && Free(0) && Free(1) && Free(2) && Free(3) &&
                    MechanicMaterials(path, document.Meshes, index.ResourcePaths.Contains) is { } mechanic)
                    foreach (var pair in mechanic) common.Add(pair.Key, pair.Value);
                if (Free(2) && (limbSlots == null || !document.Meshes.Any(m =>
                    m.TextureSlotIndices is [2, ..] && limbSlots.ContainsKey(m.Name))) &&
                    (paired && skins.Length == 0 && limbSlots == null
                        ? ViewBodyCandidate(index, externalView ? "Models/PLAYERVIEW/" + Path.GetFileName(path) : path, document)
                        : ExactViewBody(path, document.Meshes, index.ResourcePaths.Contains)) is { } candidate)
                {
                    if (skins.Length == 0)
                    {
                        skins = [new PreviewSkin(Path.GetFileName(candidate), new Dictionary<int, string> { [2] = candidate })];
                        inferred = true;
                    }
                    else common.Add(2, candidate);
                }
                if (missing.Contains(3) && !common.ContainsKey(3) &&
                    !arms.Any(a => a.Paths.ContainsKey(3)) &&
                    (common.ContainsKey(2) || skins.Any(s => s.Paths.ContainsKey(2))))
                {
                    string? Companion(string primary)
                    {
                        if (companions.Value.TryGetValue(primary, out var declared)) return declared;
                        if (NamedScope(document.Meshes, index.ResourcePaths.Contains) is { } scope)
                        {
                            inferred = true;
                            return scope;
                        }
                        if (slots.Any(s => s > 3) || !primary.EndsWith(".dtx", StringComparison.OrdinalIgnoreCase) ||
                            !primary.StartsWith("ModelTextures/PLAYERVIEW/PV-", StringComparison.OrdinalIgnoreCase) ||
                            document.Meshes.Any(m => m.TextureSlotIndices is [3, ..] &&
                                (!m.HasAuthoritativeTextureBindings || m.TextureSlotIndices.Count != 1))) return null;
                        string other = primary[..^4] + "_01.dtx";
                        if (!index.ResourcePaths.Contains(other) || common.Values.Contains(other, StringComparer.OrdinalIgnoreCase))
                            return null;
                        inferred = true;
                        return other;
                    }
                    if (common.TryGetValue(2, out var primary) && !skins.Any(s => s.Paths.ContainsKey(3)) &&
                        Companion(primary) is { } second)
                        common.Add(3, second);
                    else if (!common.ContainsKey(2))
                        skins = skins.Select(s => WithViewCompanion(s, Companion)).ToArray();
                }
                return new(common, skins, arms)
                {
                    IsPalette = inferred, NamedArmsOnly = namedPair, VerifiedForearmSlot = verifiedForearm,
                    MeshSlots = arms.Length > 0 ? limbSlots : null
                };
            }
            return new(common, skins, arms);
        };
    }

    // Pair only explicit fields from one script entry. The secondary filename
    // need not be derived from the primary and may differ between skins.
    private static Dictionary<string, string?> ViewCompanions(TextureConfigIndex index)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in index.AllItems.Where(f =>
            Path.GetFileName(f.Path).Equals("VVIPSkinWeaponShift.nut.enc", StringComparison.OrdinalIgnoreCase)))
        {
            var text = TryReadConfigText(file.Item);
            if (string.IsNullOrWhiteSpace(text)) text = TryReadEncScriptText(file.Item);
            if (text != null) AddViewCompanions(text, index.ResourcePaths, result);
        }
        return result;
    }

    private static void AddViewCompanions(string text, IReadOnlySet<string> paths, Dictionary<string, string?> result)
    {
        if (!CrossFireWeaponSkinShiftDecoder.TryParse(text, out var script) || script == null) return;
        foreach (var entry in script.Entries)
        {
            if (script.MalformedScriptIndices.Contains(entry.ScriptIndex) ||
                entry.GetValue("PViewSkinFileName") is not { } first ||
                entry.GetValue("PViewSkinFileName2") is not { } second) continue;
            first = NormalizeResourceReference(first);
            second = NormalizeResourceReference(second);
            if (!first.EndsWith(".dtx", StringComparison.OrdinalIgnoreCase) ||
                !second.EndsWith(".dtx", StringComparison.OrdinalIgnoreCase) || !paths.Contains(first)) continue;
            // A missing alternative is still evidence of a conflicting declaration.
            if (!paths.Contains(second) ||
                !result.TryAdd(first, second) && !string.Equals(result[first], second, StringComparison.OrdinalIgnoreCase))
                result[first] = null;
        }
    }

    private static PreviewSkin WithViewCompanion(PreviewSkin skin, Func<string, string?> companion)
    {
        if (skin.Paths.ContainsKey(3) || !skin.Paths.TryGetValue(2, out var primary) ||
            companion(primary) is not { } second) return skin;
        return skin with { Paths = new Dictionary<int, string>(skin.Paths) { [3] = second } };
    }

    internal static string? SingleSlotCandidate(string path, Func<string, bool> exists)
    {
        if (path.StartsWith("Models/PLAYERVIEW/", StringComparison.OrdinalIgnoreCase))
            return ViewTextureCandidate(path, exists) ?? SharedViewTexture(path, exists);
        if (!path.StartsWith("Models/WEAPONS/QV-", StringComparison.OrdinalIgnoreCase)) return null;
        string stem = "ModelTextures/" + path["Models/".Length..];
        if (exists(stem + ".dtx")) return stem + ".dtx";
        if (!stem.EndsWith("_M", StringComparison.OrdinalIgnoreCase) &&
            !stem.EndsWith("_F", StringComparison.OrdinalIgnoreCase)) return null;
        return exists(stem[..^2] + ".dtx") ? stem[..^2] + ".dtx" : null;
    }

    private static string? MagazineCandidate(TextureConfigIndex index, string path, LithTechModelDocument document)
    {
        if (!path.StartsWith("Models/WEAPONS/QV-", StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith("_Magazine", StringComparison.OrdinalIgnoreCase)) return null;
        int marker = path.IndexOf("_S_", StringComparison.OrdinalIgnoreCase);
        if (marker < 0) return null;
        string parent = path.Remove(marker, 2);
        if (SingleSlotCandidate(parent, index.ResourcePaths.Contains) is not { } texture ||
            GetPlayerViewArmTextureUvSignature(document, 0) is not { } signature) return null;
        var copies = PreviewModelItems(index, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { parent })
            .Where(item => item.FileExtension.Equals("ltb", StringComparison.OrdinalIgnoreCase)).ToArray();
        var decoded = new Dictionary<string, LithTechModelDocument?>(StringComparer.OrdinalIgnoreCase);
        return copies.Length > 0 && copies.All(copy =>
            TryDecodeSlotInheritanceModel(copy, GetModelResourcePath(copy), decoded) is { } model &&
            GetPlayerViewArmTextureUvSignature(model, 0) == signature) ? texture : null;
    }

    internal static string? NamedScope(IReadOnlyList<LithTechMesh> meshes, Func<string, bool> exists)
    {
        const string scope = "ModelTextures/PLAYERVIEW/Scope.dtx";
        var parts = meshes.Where(m => m.TextureSlotIndices is [3, ..]).ToArray();
        return parts.Length > 0 && parts.All(m => m.HasAuthoritativeTextureBindings && m.TextureSlotIndices is [3] &&
            (m.Name.Equals("Scope", StringComparison.OrdinalIgnoreCase) ||
             m.Name.EndsWith("_Scope", StringComparison.OrdinalIgnoreCase))) && exists(scope) ? scope : null;
    }

    internal static PreviewSkin? MatchedLimbPair(string path, IReadOnlyList<LithTechMesh> meshes, Func<string, bool> exists)
    {
        const string arm = "ArmModel/Arm_";
        const string nano = "Models/PLAYERVIEW/Nano/ExplosiveNano/PV-ExplosiveNano_";
        string prefix = "ModelTextures/PLAYERVIEW/", suffix, hand, forearm;
        if (path.StartsWith(arm, StringComparison.OrdinalIgnoreCase))
        {
            suffix = path[arm.Length..];
            if (suffix.EndsWith("_WOMAN_BL", StringComparison.OrdinalIgnoreCase) ||
                suffix.EndsWith("_WOMAN_GR", StringComparison.OrdinalIgnoreCase))
                suffix = suffix[..^9] + suffix[^3..];
            hand = "Hand_Low";
            forearm = "Arm_Low";
        }
        else if (path.StartsWith(nano, StringComparison.OrdinalIgnoreCase))
        {
            prefix += "Explosive_Nano/";
            suffix = "ExplosiveNano_" + path[nano.Length..].Split('_')[0];
            hand = "Hand001";
            forearm = "Arm001";
        }
        else return null;
        var limbs = meshes.Where(m => m.TextureSlotIndices is [0 or 1, ..]).ToArray();
        if (limbs.Length != 2 || !limbs.All(m => m.HasAuthoritativeTextureBindings && m.HasTextureCoordinates) ||
            !limbs.Any(m => m.TextureSlotIndices is [0] && m.Name.Equals(hand, StringComparison.OrdinalIgnoreCase)) ||
            !limbs.Any(m => m.TextureSlotIndices is [1] && m.Name.Equals(forearm, StringComparison.OrdinalIgnoreCase))) return null;
        string first = prefix + "FVIEW_HAND_" + suffix + ".dtx", second = prefix + "FVIEW_ARM_" + suffix + ".dtx";
        return exists(first) && exists(second)
            ? new PreviewSkin(suffix, new Dictionary<int, string> { [0] = first, [1] = second }) : null;
    }

    private static bool IsBreakSceneCopy(string path) =>
        (path.StartsWith("MAP2/AI/AI_Break/", StringComparison.OrdinalIgnoreCase) ||
         path.StartsWith("FX2/AI/AI_Break/", StringComparison.OrdinalIgnoreCase)) &&
        path.Count(c => c == '/') == 3 &&
        Path.GetFileName(path).ToUpperInvariant() is "AI_BREAK_01.LTB" or "AI_BREAK_02.LTB" or "AI_BREAK_03.LTB";

    private static bool MatchesEffectCopies(TextureConfigIndex index, string path, LithTechModelDocument document)
    {
        var copies = index.ModelResourceItems.Where(item =>
            NormalizeKey(item.ArchiveFile?.FullPath ?? item.OutputRelativePath).Equals(path, StringComparison.OrdinalIgnoreCase));
        var decoded = new Dictionary<string, LithTechModelDocument?>(StringComparer.OrdinalIgnoreCase);
        bool matched = false;
        foreach (var copy in copies)
        {
            var model = TryDecodeSlotInheritanceModel(copy, GetModelResourcePath(copy), decoded);
            if (model == null || !LithTechModelMeshTextureResolver.HaveIdenticalMeshGeometryAndTextureSlots(document, model))
                return false;
            matched = true;
        }
        return matched;
    }

    private static bool IsHandArmPair(PreviewSkin skin) =>
        skin.Paths.Count == 2 && skin.Paths.TryGetValue(0, out var hand) &&
        skin.Paths.TryGetValue(1, out var arm) && IsHandArmTexturePair(hand, arm);

    internal static bool IsHandArmTexturePair(string hand, string arm) =>
        Path.GetFileName(hand).StartsWith("FVIEW_HAND", StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(arm).StartsWith("FVIEW_ARM", StringComparison.OrdinalIgnoreCase);

    internal static Dictionary<string, int>? RemapViewLimbs(IReadOnlyList<LithTechMesh> meshes, IReadOnlySet<int> unbound)
    {
        // Other meshes can share the original slot. Never infer a role for them.
        var slots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool shifted = false;
        foreach (var mesh in meshes)
        {
            int role = IsViewLimb(mesh.Name, 0) ? 0 : IsViewLimb(mesh.Name, 1) ? 1 : -1;
            if (role < 0) continue;
            if (!mesh.HasAuthoritativeTextureBindings || mesh.TextureSlotIndices is not [var original] ||
                !unbound.Contains(original) || !string.IsNullOrWhiteSpace(mesh.TexturePath) ||
                !slots.TryAdd(mesh.Name, role)) return null;
            shifted |= original != role;
        }
        if (slots.Count == 1 && !shifted && !meshes.Any(m =>
            m.TextureSlotIndices is [var slot, ..] && slot is 0 or 1 && !slots.ContainsValue(slot))) return slots;
        return shifted && slots.ContainsValue(0) && slots.ContainsValue(1) ? slots : null;
    }

    internal static bool IsViewLimb(string name, int slot)
    {
        string key = name.Trim().ToUpperInvariant();
        return slot switch
        {
            0 => key is "FVIEW-HAND2" or "FVIEW-HAND02" or "FVIEW-HAND04" or "FVIEW-HAND05" or "FVIEW-HAND1" or "FVIEW-HAND003",
            1 => key is "FVIEW-ARM2" or "FVIEW-AM2" or "FVIEW-ARM1" or "FVIEW-ARM003" or "FVIEW-AM003",
            _ => false
        };
    }

    private static string? ExactViewBody(string path, IReadOnlyList<LithTechMesh> meshes, Func<string, bool> exists)
    {
        // Nonstandard limb names do not change the body slot. Exclude shifted
        // limbs and multi-stage meshes from this filename fallback.
        var body = meshes.Where(m => m.TextureSlotIndices is [2, ..]).ToArray();
        if (body.Length == 0 || body.Any(m => !m.HasAuthoritativeTextureBindings ||
            m.TextureSlotIndices is not [2] || !m.HasTextureCoordinates || !string.IsNullOrWhiteSpace(m.TexturePath) ||
            IsViewLimb(m.Name, 0) || IsViewLimb(m.Name, 1))) return null;
        return ViewTextureCandidate(path, exists) ?? SharedViewTexture(path, exists);
    }

    private static Dictionary<int, string>? MechanicMaterials(string path, IReadOnlyList<LithTechMesh> meshes,
        Func<string, bool> exists)
    {
        const string folder = "ModelTextures/PLAYERVIEW/Nano4Terminator/";
        if (!StripViewSuffix(path).Equals("Models/PLAYERVIEW/Nano4Terminator/PV-MechanicWomanHero_XM214",
                StringComparison.OrdinalIgnoreCase)) return null;
        if (meshes.Count != 12 || meshes.Any(m => !m.HasAuthoritativeTextureBindings || !m.HasTextureCoordinates ||
            !string.IsNullOrWhiteSpace(m.TexturePath) || m.TextureSlotIndices is not [_])) return null;
        var names = meshes.ToLookup(m => m.TextureSlotIndices![0], m => m.Name);
        if (!names[0].SequenceEqual(["V215_MechanicWomanHero_FPS_Hand"]) ||
            !names[1].SequenceEqual(["V215_MechanicWomanHero_FPS_Arm"]) ||
            !names[2].ToHashSet().SetEquals(Enumerable.Range(0, 8).Select(i => $"Piece_01_0{i}")) ||
            !names[3].ToHashSet().SetEquals(["Piece_02_00", "Piece_02_01"])) return null;
        var set = new Dictionary<int, string>
        {
            [0] = folder + "FVIEW_HAND_MechanicWomanHero.dtx",
            [1] = folder + "FVIEW_ARM_MechanicWomanHero.dtx",
            [2] = folder + "PV-MechanicWomanHero_XM214.dtx",
            [3] = folder + "PV-MechanicWomanHero_XM21401.dtx"
        };
        return set.Values.All(exists) ? set : null;
    }

    private static Dictionary<int, string>? WaveGoldMaterials(string path, IReadOnlyList<LithTechMesh> meshes,
        Func<string, bool> exists)
    {
        if (!StripViewSuffix(path).Equals("Models/PLAYERVIEW/PV-WAVE-Shock_Gold", StringComparison.OrdinalIgnoreCase))
            return null;
        const string body = "ModelTextures/Weapons/Shock/PV-Shock.dtx";
        const string trim = "ModelTextures/Weapons/Shock/PV-WAVE-Gold-Shock.dtx";
        var pieces = meshes.Where(m => m.TextureSlotIndices is [3, ..]).ToArray();
        if (!exists(body) ||
            meshes.Where(m => m.TextureSlotIndices is [2, ..]).ToArray() is not
                [{ Name: "AI_WAVE_SHOCK", TextureSlotIndices: [2], HasTextureCoordinates: true, HasAuthoritativeTextureBindings: true }] ||
            !pieces.All(m => m.TextureSlotIndices is [3] && m.HasTextureCoordinates && m.HasAuthoritativeTextureBindings && m.Name.Length > 6 &&
                (m.Name.StartsWith("gold_L", StringComparison.OrdinalIgnoreCase) ||
                 m.Name.StartsWith("gold_R", StringComparison.OrdinalIgnoreCase)) && m.Name[6..].All(char.IsAsciiDigit)))
            return null;
        if (pieces.Length == 0) return new() { [2] = body };
        return exists(trim) ? new() { [2] = body, [3] = trim } : null;
    }

    private static string? ViewBodyCandidate(TextureConfigIndex index, string path, LithTechModelDocument document)
    {
        if (ViewTextureCandidate(path, index.ResourcePaths.Contains) is { } direct) return direct;
        var parts = document.Meshes.Where(m => m.TextureSlotIndices is [2, ..])
            .Select(m => m.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (parts is [var part] && part.EndsWith("_new", StringComparison.OrdinalIgnoreCase))
        {
            string family = "PV-" + part[..^4];
            if (StripViewSuffix(Path.GetFileName(path)).Replace("_", "").Equals(
                    family.Replace("_", ""), StringComparison.OrdinalIgnoreCase))
            {
                string map = "ModelTextures/" + path["Models/".Length..(path.LastIndexOf('/') + 1)] + family + "_Map.dtx";
                if (index.ResourcePaths.Contains(map)) return map;
            }
        }
        if (SharedViewTexture(path, index.ResourcePaths.Contains) is { } shared) return shared;
        if (PreviewBasePath(path) is not { } parent ||
            ViewTextureCandidate(parent, index.ResourcePaths.Contains) is not { } candidate ||
            GetPlayerViewArmTextureUvSignature(document, 2) is not { } signature) return null;
        var copies = PreviewModelItems(index, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { parent })
            .Where(item => item.FileExtension.Equals("ltb", StringComparison.OrdinalIgnoreCase)).ToArray();
        var decoded = new Dictionary<string, LithTechModelDocument?>(StringComparer.OrdinalIgnoreCase);
        return copies.Length > 0 && copies.All(copy =>
            TryDecodeSlotInheritanceModel(copy, GetModelResourcePath(copy), decoded) is { } model &&
            GetPlayerViewArmTextureUvSignature(model, 2) == signature) ? candidate : null;
    }

    internal static string? SharedViewTexture(string path, Func<string, bool> exists)
    {
        if (!path.StartsWith("Models/PLAYERVIEW/", StringComparison.OrdinalIgnoreCase)) return null;
        string file = Path.GetFileName(path);
        if (!file.StartsWith("PV-", StringComparison.OrdinalIgnoreCase)) return null;
        string folder = path[..^file.Length].TrimEnd('/');
        const string root = "Models/PLAYERVIEW";
        // A model family can have its own directory while sharing textures one level up.
        if (folder.Length <= root.Length) return null;
        string parent = folder[..folder.LastIndexOf('/')];
        string? result = ViewTextureCandidate(parent + "/" + file, exists);
        if (result != null) return result;
        file = StripViewSuffix(file);
        if (!file.EndsWith("_Remot", StringComparison.OrdinalIgnoreCase)) return null;
        return ViewTextureCandidate(parent + "/" + file[..^6], exists);
    }

    internal static string? ViewTextureCandidate(string path, Func<string, bool> exists)
    {
        if (!path.StartsWith("Models/PLAYERVIEW/", StringComparison.OrdinalIgnoreCase)) return null;
        string file = Path.GetFileName(path);
        if (!file.StartsWith("PV-", StringComparison.OrdinalIgnoreCase) &&
            !file.StartsWith("PV_", StringComparison.OrdinalIgnoreCase)) return null;
        string stem = "ModelTextures/" + path["Models/".Length..];
        if (exists(stem + ".dtx")) return stem + ".dtx";
        var shared = StripViewSuffix(stem);
        return shared != stem && exists(shared + ".dtx") ? shared + ".dtx" : null;
    }

    private static string StripViewSuffix(string stem)
    {
        foreach (string suffix in new[] { "_WOMAN_BL", "_WOMAN_GR", "_WOMAN_SP", "_BL", "_GR", "_SP" })
        {
            if (!stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            return stem[..^suffix.Length];
        }
        return stem;
    }

    internal static string[] SocketTextureCandidates(string path, Func<string, bool> exists)
    {
        if (!path.StartsWith("Models/SocketItem/", StringComparison.OrdinalIgnoreCase)) return [];
        string stem = "ModelTextures/" + path["Models/".Length..];
        if (exists(stem + ".dtx")) return [stem + ".dtx"];
        if (!stem.EndsWith("_M", StringComparison.OrdinalIgnoreCase) &&
            !stem.EndsWith("_F", StringComparison.OrdinalIgnoreCase)) return [];
        stem = stem[..^2];
        if (exists(stem + ".dtx")) return [stem + ".dtx"];
        return new[] { stem + "_GR.dtx", stem + "_BL.dtx" }.Where(exists).ToArray();
    }

    private static PreviewSkin[] SocketSkins(IEnumerable<CftModelTextureMapping> rows, int[] slots,
        Func<string, bool> exists, string preferred)
    {
        var choices = new List<Dictionary<int, string>>();
        foreach (var row in rows)
        {
            IReadOnlyList<string> columns = row.ModelColumns.Count > 0 ? row.ModelColumns : [row.ModelColumn];
            foreach (var side in columns.Select(CftModelTextureMappingDecoder.GetCharacterItemModelSide)
                         .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var set = new Dictionary<int, string>();
                bool conflict = false;
                foreach (var texture in row.TextureReferences)
                {
                    if (!TryGetCharacterItemTextureSlotForSide(texture.Column, side, out int slot) ||
                        !slots.Contains(slot)) continue;
                    var path = NormalizeKey(texture.Path);
                    if (!path.StartsWith("ModelTextures/", StringComparison.OrdinalIgnoreCase) ||
                        !path.EndsWith(".dtx", StringComparison.OrdinalIgnoreCase) || !exists(path) ||
                        !set.TryAdd(slot, path) && !path.Equals(set[slot], StringComparison.OrdinalIgnoreCase))
                    {
                        conflict = true;
                        break;
                    }
                }
                if (!conflict && set.Count > 0 && slots.All(set.ContainsKey)) choices.Add(set);
            }
        }
        return DistinctSkins(choices, preferred);
    }

    internal static string? MatchEffectTexture(string key, int[] slots, Func<string, bool> exists)
    {
        if (slots is not [0] || !key.EndsWith(".ltb", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = key.Split('/');
        if (parts.Length < 2 || !new[] { "FX", "FX2", "FX3", "FX_MAP", "FX_MAP2" }
            .Contains(parts[0], StringComparer.OrdinalIgnoreCase)) return null;
        string sibling = Path.ChangeExtension(key, ".dtx");
        string? match = exists(sibling) ? sibling : null;
        if (parts.Length == 3 && parts[1].Equals("LTB", StringComparison.OrdinalIgnoreCase))
        {
            string parent = parts[0] + "/" + Path.GetFileName(sibling);
            if (exists(parent)) return match == null ? parent : null;
        }
        return match;
    }

    private static Dictionary<string, List<Dictionary<int, string>>> EffectTextures(TextureConfigIndex index)
    {
        var result = new Dictionary<string, List<Dictionary<int, string>>>(StringComparer.OrdinalIgnoreCase);
        var sprites = index.ResourceItems.Where(item => item.FileExtension.Equals("spr", StringComparison.OrdinalIgnoreCase))
            .ToLookup(item => NormalizeKey(item.ArchiveFile?.FullPath ?? item.OutputRelativePath), StringComparer.OrdinalIgnoreCase);
        var frames = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string? FirstFrame(string path)
        {
            if (frames.TryGetValue(path, out var cached)) return cached;
            string? match = null;
            foreach (var file in sprites[path])
            {
                var bytes = TryReadItemBytes(file, 8 * 1024 * 1024);
                if (bytes == null || !LithTechSpriteDecoder.TryDecode(bytes, file.Name, out var sprite, out _) || sprite == null)
                    return frames[path] = null;
                var frame = sprite.FramePaths.Select(NormalizeKey).FirstOrDefault(index.ResourcePaths.Contains);
                if (frame == null || match != null && !match.Equals(frame, StringComparison.OrdinalIgnoreCase))
                    return frames[path] = null;
                match = frame;
            }
            return frames[path] = match;
        }
        foreach (var item in index.ClientFxFxfItems)
        {
            var bytes = TryReadItemBytes(item, 16 * 1024 * 1024);
            if (bytes == null || !CrossFireClientFxFxfDecoder.TryDecode(bytes, out var catalog, out _) || catalog == null)
                continue;
            foreach (var mapping in catalog.Mappings)
            {
                if (!result.TryGetValue(mapping.ModelReference, out var choices))
                    result[mapping.ModelReference] = choices = [];
                foreach (var set in mapping.SkinSets)
                {
                    var existing = new Dictionary<int, string>();
                    foreach (var (slot, texture) in set)
                    {
                        string? resource = texture.EndsWith(".spr", StringComparison.OrdinalIgnoreCase)
                            ? FirstFrame(texture) : texture;
                        if (resource != null && index.ResourcePaths.Contains(resource)) existing.Add(slot, resource);
                    }
                    if (existing.Count != 0) choices.Add(existing);
                }
            }
        }
        return result;
    }

    private static PreviewSkin[] UccSkins(IEnumerable<CftModelTextureMapping> rows, int[] slots,
        TextureConfigIndex index, string path)
    {
        var options = new List<Dictionary<int, string>>();
        foreach (var row in rows)
        {
            var set = new Dictionary<int, string>();
            foreach (var texture in row.TextureReferences)
            {
                if (!CftModelTextureMappingDecoder.TryGetTextureSlotIndex(texture, out int slot) ||
                    !slots.Contains(slot)) continue;
                string key = NormalizeKey(texture.Path);
                if (!index.ResourcePaths.Contains(key) ||
                    !set.TryAdd(slot, key) && !set[slot].Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    set.Clear();
                    break;
                }
            }
            if (set.Count > 0 && slots.All(slot => slot == 31 || set.ContainsKey(slot))) options.Add(set);
        }
        return DistinctSkins(options, Path.GetFileName(path));
    }

    private static Dictionary<int, string> UccTextures(TextureConfigIndex index, string path, LithTechModelDocument document)
    {
        string? Unique(string name, string directory)
        {
            if (!index.TexturePathsByBaseName.TryGetValue(GetTextureBaseNameKey(name, ".dtx"), out var paths)) return null;
            var matches = paths.Where(p => p.StartsWith("UCC/ModelAssets/UCC_Textures/" + directory + "/",
                StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
        var result = new Dictionary<int, string>();
        foreach (var group in document.Meshes.Where(m => m.TextureSlotIndices is { Count: > 0 })
            .GroupBy(m => m.TextureSlotIndices![0]))
        {
            var references = group.Select(m => LithTechModelMeshTextureResolver.ResolveUccModelMeshTexturePath(
                path + ".ltb", m.Name, name => Unique(name, "Model"), name => Unique(name, "Object")))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (references.Length == 1 && references[0] is { } reference) result.Add(group.Key, reference);
        }
        return result;
    }

    // CharacterType declares both the model and the two texture fields on the same row.
    // Use the actual displayed mesh layout, without decoding unrelated model families.
    private static PreviewSkin[] CharacterArmSkins(TextureConfigIndex index, IEnumerable<CftModelTextureMapping> rows, string path,
        int[] slots, LithTechModelDocument document)
    {
        var roles = CftPlayerViewRoleSlotResolver.Resolve([document], true, true);
        return CharacterArmSkins(index, rows, path, slots, roles);
    }

    private static PreviewSkin[] CharacterArmSkins(TextureConfigIndex index, IEnumerable<CftModelTextureMapping> rows,
        string path, int[] slots, CftPlayerViewRoleSlotMap roles)
    {
        if (roles.HandSlots.Count == 0 || roles.ArmSlots.Count == 0) return [];
        var choices = new List<Dictionary<int, string>>();
        foreach (var row in rows)
        {
            var set = new Dictionary<int, string>();
            bool conflict = false;
            foreach (var texture in row.TextureReferences)
            {
                if (!CftPlayerViewRoleSlotResolver.TryGetTextureRole(texture.Column, out var role) ||
                    !CftPlayerViewRoleSlotResolver.TryGetTextureSide(texture.Column, out var side) ||
                    !row.ModelColumn.TrimStart('_').StartsWith(side, StringComparison.OrdinalIgnoreCase)) continue;
                string? reference = ResolveExistingTextureReference(texture.Path, index.ResourcePaths, index.TexturePathsByBaseName);
                if (reference == null) continue;
                foreach (int slot in roles.GetSlots(role))
                    if (!set.TryAdd(slot, reference) && !reference.Equals(set[slot], StringComparison.OrdinalIgnoreCase))
                        conflict = true;
            }
            if (!conflict && slots.All(set.ContainsKey)) choices.Add(set);
        }
        return DistinctSkins(choices, Path.GetFileName(path));
    }

    private static PreviewSkin[] CharacterBodySkins(TextureConfigIndex index, IEnumerable<CftModelTextureMapping> rows,
        string path, int[] slots, LithTechModelDocument document)
    {
        var choices = new List<Dictionary<int, string>>();
        foreach (var row in rows)
        {
            IReadOnlyList<string> columns = row.ModelColumns.Count > 0 ? row.ModelColumns : [row.ModelColumn];
            foreach (var side in columns.Select(CftModelTextureMappingDecoder.GetCharacterBodyModelSide).OfType<string>().Distinct())
            {
                var set = new Dictionary<int, string>();
                bool conflict = false;
                foreach (var texture in row.TextureReferences)
                {
                    if (!CftModelTextureMappingDecoder.TryGetCharacterBodyTextureSlot(texture.Column, out var fieldSide, out int slot)
                        || side != fieldSide || !slots.Contains(slot)) continue;
                    var reference = ResolveExistingTextureReference(texture.Path, index.ResourcePaths, index.TexturePathsByBaseName);
                    if (reference == null || !set.TryAdd(slot, reference) && !reference.Equals(set[slot], StringComparison.OrdinalIgnoreCase))
                        conflict = true;
                }
                if (conflict || !set.TryGetValue(0, out var body)) continue;
                foreach (int slot in slots.Where(s => s is > 0 and < 31 && !set.ContainsKey(s)))
                {
                    var meshes = document.Meshes.Where(m => m.TextureSlotIndices?.Contains(slot) == true).ToArray();
                    if (meshes.Length == 0) continue;
                    bool hair = meshes.All(m => m.Name.Contains("hair", StringComparison.OrdinalIgnoreCase));
                    if (!hair && !meshes.All(m => IsHeadMesh(document, m))) continue;
                    if (CharacterPart(index, body, hair) is { } texture) set[slot] = texture;
                }
                if (slots.All(set.ContainsKey)) choices.Add(set);
            }
        }
        return DistinctSkins(choices, Path.GetFileName(path));
    }

    private static bool IsHeadMesh(LithTechModelDocument document, LithTechMesh mesh)
    {
        if (mesh.Name.Contains("hair", StringComparison.OrdinalIgnoreCase)) return false;
        if (IsCharacterHeadOrFaceMesh(mesh) && !mesh.Name.Contains("surface", StringComparison.OrdinalIgnoreCase))
            return true;
        if (document.NativeSkeleton is not { } nodes || mesh.NativeSkinning is not { IsDecoded: true } skin)
            return false;
        double head = 0, total = 0;
        foreach (var vertex in skin.Vertices)
        for (int i = 0; i < 4; i++)
        {
            float weight = vertex.GetWeight(i);
            int node = vertex.GetNode(i);
            if (weight <= 0 || (uint)node >= nodes.Count) continue;
            if (nodes[node].Name.EndsWith(" Head", StringComparison.OrdinalIgnoreCase)) head += weight;
            total += weight;
        }
        return total > 0 && head / total > 0.5;
    }

    private static string? CharacterPart(TextureConfigIndex index, string body, bool hair)
    {
        var stem = Path.GetFileNameWithoutExtension(body);
        int token = stem.LastIndexOf("BODY", StringComparison.OrdinalIgnoreCase);
        if (token < 0 || token > 0 && char.IsLetterOrDigit(stem[token - 1]) ||
            token + 4 < stem.Length && char.IsLetterOrDigit(stem[token + 4])) return null;
        string directory = NormalizeKey(Path.GetDirectoryName(body) ?? "");
        string[] roles = hair ? ["HAIR"] : ["FACE", "HEAD"];
        foreach (var role in roles)
        {
            var name = stem[..token] + role + stem[(token + 4)..];
            var exact = directory + "/" + name + ".dtx";
            if (index.ResourcePaths.Contains(exact)) return exact;
            // The casual body uses "Fates", but its two face files use "Fate".
            if (role == "FACE" && name.StartsWith("The_Fates_Casual_", StringComparison.OrdinalIgnoreCase))
            {
                var alias = directory + "/" + name.Replace("Fates_", "Fate_", StringComparison.OrdinalIgnoreCase) + ".dtx";
                if (index.ResourcePaths.Contains(alias)) return alias;
            }
            if (index.TexturePathsByBaseName.TryGetValue(GetTextureBaseNameKey(name, ".dtx"), out var paths))
            {
                var basic = paths.Where(p => p.StartsWith("ModelTextures/SOCKETITEM/BASIC/", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (basic.Length == 1) return basic[0];
            }
            if (name.EndsWith("_GR", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_BL", StringComparison.OrdinalIgnoreCase))
            {
                string shared = directory + "/" + name[..^3] + ".dtx";
                if (index.ResourcePaths.Contains(shared)) return shared;
            }
        }
        return null;
    }

    private static string? ResolveBaseSlot(TextureConfigIndex index, ModelTextureSlotDictionary dictionary,
        string path, int slot)
    {
        if (dictionary.ByModelPath.TryGetValue(path, out var direct) && direct.TryGetValue(slot, out var texture))
            return texture;
        if (dictionary.WeaponPreviewVariantByModelPath.TryGetValue(path, out var variant) && variant.TryGetValue(slot, out texture))
            return texture;
        var inferred = ResolveInferredModelTextureSlot(index, path, slot);
        if (inferred.Count > 0) return inferred.Count == 1 ? inferred[0] : null;
        if (dictionary.MotionParentSlotByModelPath.TryGetValue(path, out var parent) && parent.TryGetValue(slot, out texture))
            return texture;
        return ResolveMeshNameDerivedModelTextureSlot(index, path, slot).SingleOrDefault();
    }

    private static PreviewSkin[] SkinChoices(ModelTextureSlotDictionary dictionary, string path, int[] slots)
    {
        // Group all fields from one context before choosing. Never mix slots from different skins.
        var contexts = new Dictionary<string, Dictionary<int, string?>>(StringComparer.OrdinalIgnoreCase);
        var prefix = path + "\0";
        foreach (var map in new[] { dictionary.ByModelContext, dictionary.InferredByModelContext,
            dictionary.LtcPreviewVariantByModelContext, dictionary.MotionParentSlotByModelContext,
            dictionary.LtcTextureByModelContext, dictionary.WeaponPreviewVariantByModelContext,
            dictionary.EquivalentArmByModelContext, dictionary.MeshNameDerivedByModelContext })
        {
            foreach (var (key, values) in map)
            {
                if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!contexts.TryGetValue(key, out var set)) contexts[key] = set = [];
                foreach (var slot in slots)
                    if (values.TryGetValue(slot, out var value)) set.TryAdd(slot, value);
            }
        }

        var choices = contexts.Values.Select(set => set.Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value!));
        return DistinctSkins(choices, Path.GetFileName(path));
    }

    private static Dictionary<int, string> CutsceneActorSlots(TextureConfigIndex index, string path,
        LithTechModelDocument document)
    {
        (string model, int offset, string[] textures) = path.ToUpperInvariant() switch
        {
            "MODELS/CHARACTER/AI2_DEFENCEMODE/MATINEEDATA/AI2HARDMODE_OPENING_CHA" =>
                ("AI2_DefenceMode/AI_Stagger", 3, new[] { "AI_Stagger" }),
            "MODELS/CHARACTER/AIMODE/AI4_FORBIDDEN/AI_FORBIDDENZONE_CUTSCENE_DIMENSIONSPEAR" =>
                ("AIMode/AI4_Forbidden/AI_Boss_DimensionSpear", 0,
                    new[] { "AI_Boss_DimensionSpear_01", "AI_Boss_DimensionSpear_02" }),
            "MODELS/CHARACTER/AIMODE/AI4_GODZONE/AI_GODZONE_INT_BOSS2" =>
                ("AIMode/AI4_GodZone/AI_Boss_GeneralMaPipa", 0,
                    new[] { "AI_Boss_GeneralMaPipa_UP", "AI_Boss_GeneralMaPipa_down", "PV-GeneralMa_Pipa_02" }),
            _ => ("", 0, Array.Empty<string>())
        };
        if (textures.Length == 0) return [];
        var result = new Dictionary<int, string>();
        string folder = "ModelTextures/Character/" + model[..(model.LastIndexOf('/') + 1)];
        for (int i = 0; i < textures.Length; i++)
        {
            string texture = folder + textures[i] + ".dtx";
            if (!index.ResourcePaths.Contains(texture)) return [];
            result.Add(i + offset, texture);
        }
        var scope = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Models/Character/" + model };
        var copies = PreviewModelItems(index, scope).Where(i => i.FileExtension.Equals("ltb", StringComparison.OrdinalIgnoreCase));
        var decoded = new Dictionary<string, LithTechModelDocument?>(StringComparer.OrdinalIgnoreCase);
        bool verified = false;
        foreach (var copy in copies)
        {
            if (TryDecodeSlotInheritanceModel(copy, GetModelResourcePath(copy), decoded) is not { } actor) return [];
            foreach (int slot in result.Keys)
                if (!MatchesActorSlot(actor, slot - offset, document, slot)) return [];
            verified = true;
        }
        return verified ? result : [];
    }

    private static bool MatchesActorSlot(LithTechModelDocument actor, int sourceSlot,
        LithTechModelDocument scene, int targetSlot)
    {
        var source = actor.Meshes.Where(m => m.TextureSlotIndices?.Contains(sourceSlot) == true).ToArray();
        var targets = scene.Meshes.Where(m => m.TextureSlotIndices?.Contains(targetSlot) == true).ToArray();
        if (source.Length == 0 || targets.Length < source.Length) return false;
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            if (!target.HasAuthoritativeTextureBindings || target.TextureSlotIndices is not [_] ||
                !string.IsNullOrWhiteSpace(target.TexturePath) || GetVerifiedTextureUvTriangleSignature(target) is not { } uv)
                return false;
            // Scene instances can append a three-digit counter or a part label.
            var matches = source.Where(m => m.HasAuthoritativeTextureBindings && m.TextureSlotIndices is [_] &&
                string.IsNullOrWhiteSpace(m.TexturePath) && m.RenderStyleIndex == target.RenderStyleIndex &&
                target.Name.StartsWith(m.Name, StringComparison.OrdinalIgnoreCase) && m.Name.Length > 0 &&
                (target.Name.Length == m.Name.Length ||
                 target.Name[m.Name.Length..].Equals("_down", StringComparison.OrdinalIgnoreCase) ||
                 target.Name.Length == m.Name.Length + 3 && target.Name[m.Name.Length..].All(char.IsAsciiDigit)) &&
                GetVerifiedTextureUvTriangleSignature(m) == uv).ToArray();
            if (matches.Length != 1) return false;
            matched.Add(matches[0].Name);
        }
        return matched.Count == source.Length;
    }

    private static Dictionary<int, string> MatineeFamily(TextureConfigIndex index, string path,
        LithTechModelDocument document, Func<string, int[], Dictionary<int, string>> family)
    {
        const string prefix = "Models/Character/";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return [];
        var parts = path[prefix.Length..].Split('/');
        if (parts.Length != 3 || !parts[1].Equals("MatineeData", StringComparison.OrdinalIgnoreCase)) return [];
        // The opening files abbreviate actor names. The alias only selects a
        // candidate. All required slots must agree across every physical copy.
        (string actor, int[] slots) = (parts[0].ToUpperInvariant(), parts[2].ToUpperInvariant()) switch
        {
            ("AI_BOSS_ARENA", "OPENING_IA") => ("AI_InvisibleAssassin", new[] { 0 }),
            ("AI_BOSS_ARENA", "OPENING_MP") => ("AI_MechanicalPhoenix", new[] { 0 }),
            ("AI_BOSS_ARENA", "OPENING_MD") => ("AI_MechanicalDevice", new[] { 0 }),
            // The standard and small variants share slot 0 but differ in slot 1.
            ("AI_BOSS_ARENA", "OPENING_PS1" or "OPENING_PS2" or "OPENING_PS3") =>
                ("AI_PoisonScorpion_Small", new[] { 0, 1 }),
            ("AI2_DEFENCEMODE", "AI2HARDMODE_CUTSCENE_CHA") => ("AI_Disaster", new[] { 0, 1 }),
            ("AI3_HELLTOWER", "AI_BOSS_GLACIABEAST_CHAR") => ("AI_Boss_GlaciaBeast", new[] { 0, 1 }),
            _ => ("", Array.Empty<int>())
        };
        if (slots.Length == 0) return [];
        string model = prefix + parts[0] + "/" + actor;
        var copies = PreviewModelItems(index, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { model })
            .Where(item => item.FileExtension.Equals("ltb", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (copies.Length == 0) return [];
        var decoded = new Dictionary<string, LithTechModelDocument?>(StringComparer.OrdinalIgnoreCase);
        foreach (int slot in slots)
            if (GetPlayerViewArmTextureUvSignature(document, slot) is not { } expected ||
                !copies.All(copy => TryDecodeSlotInheritanceModel(copy, GetModelResourcePath(copy), decoded)
                    is { } source && GetPlayerViewArmTextureUvSignature(source, slot) == expected)) return [];
        if (actor == "AI_Boss_GlaciaBeast")
        {
            string stem = $"ModelTextures/Character/{parts[0]}/MatineeData/{actor}";
            return index.ResourcePaths.Contains(stem + ".dtx") && index.ResourcePaths.Contains(stem + "01.dtx")
                ? new() { [0] = stem + ".dtx", [1] = stem + "01.dtx" } : [];
        }
        var result = family(model, actor == "AI_MechanicalDevice" ? [0, 1] : slots);
        return result.Where(pair => slots.Contains(pair.Key)).ToDictionary();
    }

    private static Dictionary<string, int>? SplitMotionSlots(LithTechModelDocument motion, LithTechModelDocument?[] copies)
    {
        // Some animations flatten all slots to zero. The original slot is the only
        // field allowed to differ in the name, render style and UV comparison.
        if (copies.FirstOrDefault() is not { } first) return null;
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var mesh in first.Meshes)
            if (mesh.TextureSlotIndices is not [var slot] || !result.TryAdd(mesh.Name, slot)) return null;
        if (result.Values.Distinct().Count() < 2 || motion.Meshes.Count != result.Count) return null;
        var targets = new Dictionary<string, LithTechMesh>(StringComparer.OrdinalIgnoreCase);
        foreach (var mesh in motion.Meshes)
            if (!mesh.HasAuthoritativeTextureBindings || mesh.TextureSlotIndices is not [0] ||
                !string.IsNullOrWhiteSpace(mesh.TexturePath) || !targets.TryAdd(mesh.Name, mesh)) return null;
        foreach (var copy in copies)
        {
            if (copy == null || copy.Meshes.Count != result.Count) return null;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mesh in copy.Meshes)
                if (!mesh.HasAuthoritativeTextureBindings || mesh.TextureSlotIndices is not [var slot] ||
                    !string.IsNullOrWhiteSpace(mesh.TexturePath) || !seen.Add(mesh.Name) ||
                    !result.TryGetValue(mesh.Name, out int expected) || slot != expected ||
                    !targets.TryGetValue(mesh.Name, out var target) || mesh.RenderStyleIndex != target.RenderStyleIndex ||
                    GetVerifiedTextureUvTriangleSignature(mesh) is not { } uv ||
                    GetVerifiedTextureUvTriangleSignature(target) != uv) return null;
        }
        return result;
    }

    private static Dictionary<int, string> NpcFamily(string prefix, int[] slots,
        ILookup<int, string> names, Func<string, bool> exists)
    {
        Dictionary<int, string> set = [];
        // Both merchant models spell the body mesh "Bdoy". Coins share the box atlas.
        if (slots.Length == 3 && names[0].SequenceEqual(["bdoy"]) &&
            names[1].Contains("face_new") && names[1].All(n => n.StartsWith("face_", StringComparison.Ordinal)) &&
            names[2].Contains("peddlebox_up") && names[2].Contains("peddlebox_down"))
            set = new() { [0] = prefix + "_Body.dtx", [1] = prefix + "_Face.dtx", [2] = prefix + "Box.dtx" };
        else if (slots.Length == 2 && names[0].SequenceEqual(["newworld_blacksmith"]) &&
            names[1].SequenceEqual(["hammer"]))
            set = new() { [0] = prefix + "_Body.dtx", [1] = prefix + "_Hammer.dtx" };
        return slots.All(set.ContainsKey) && set.Values.All(exists) ? set : [];
    }

    private static string? MotionParent(string path)
    {
        int start = path.LastIndexOf('/') + 1;
        const string marker = "_M-motion";
        int pos = path.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (pos > start && (pos + marker.Length == path.Length || path[pos + marker.Length] == '_'))
            return path.Remove(pos, marker.Length);
        return path.Length - start > "M-motion".Length && path.EndsWith("-motion", StringComparison.OrdinalIgnoreCase)
            ? path[..^"-motion".Length] : null;
    }

    private static string? PreviewBasePath(string path)
    {
        if (path.StartsWith("Models/Character/", StringComparison.OrdinalIgnoreCase)) return MotionParent(path);
        if (!path.StartsWith("Models/PLAYERVIEW/PV-", StringComparison.OrdinalIgnoreCase)) return null;
        int nano = path.LastIndexOf("_nano_", StringComparison.OrdinalIgnoreCase);
        if (nano >= 0) return path.Remove(nano, 5);
        // Keep skin, faction and character suffixes intact. The mode tag only
        // selects a candidate for the per-slot UV check.
        if (path.LastIndexOf('/') != "Models/PLAYERVIEW".Length) return null;
        string? parent = null;
        foreach (string tag in ViewModeTags)
        {
            int pos = path.LastIndexOf(tag, StringComparison.OrdinalIgnoreCase);
            if (pos < 0 || pos + tag.Length < path.Length && path[pos + tag.Length] != '_') continue;
            if (parent != null) return null;
            parent = path.Remove(pos, tag.Length);
        }
        return parent;
    }

    private static readonly string[] ViewModeTags = ["_chg", "_ChangeMode", "_Carbine", "_ExtendMag", "_Scope", "_Silencer", "_ODrive"];

    private static void AddMatchingBaseSlots(TextureConfigIndex index, ModelTextureSlotDictionary dictionary,
        string path, LithTechModelDocument document, int[] missing, PreviewSkin[] skins, Dictionary<int, string> common)
    {
        if (PreviewBasePath(path) is not { } parent) return;
        var unresolved = missing.Except(common.Keys).Except(skins.SelectMany(s => s.Paths.Keys))
            .Where(slot => !dictionary.ByModelPath.TryGetValue(path, out var direct) || !direct.ContainsKey(slot))
            .ToArray();
        if (unresolved.Length == 0) return;
        var copies = PreviewModelItems(index, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { parent })
            .Where(item => item.FileExtension.Equals("ltb", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (copies.Length == 0) return;
        var decoded = new Dictionary<string, LithTechModelDocument?>(StringComparer.OrdinalIgnoreCase);
        foreach (int slot in unresolved)
        {
            var texture = ResolveBaseSlot(index, dictionary, parent, slot);
            if (string.IsNullOrWhiteSpace(texture)) continue;
            // Compare the full set of mesh names, render styles and UV triangles on every copy.
            var signature = GetPlayerViewArmTextureUvSignature(document, slot);
            if (signature != null && copies.All(copy =>
                TryDecodeSlotInheritanceModel(copy, GetModelResourcePath(copy), decoded) is { } model &&
                GetPlayerViewArmTextureUvSignature(model, slot) == signature)) common[slot] = texture;
        }
    }

    private static bool IsArmSlot(LithTechModelDocument document, int slot)
    {
        if (document.NativeSkeleton is not { Count: > 0 } nodes) return false;
        var meshes = document.Meshes.Where(m => m.TextureSlotIndices?.Contains(slot) == true).ToArray();
        if (meshes.Length == 0) return false;
        foreach (var mesh in meshes)
        {
            if (mesh.NativeSkinning is not { IsDecoded: true } skin) return false;
            bool forearm = false;
            foreach (var vertex in skin.Vertices.Concat(skin.CornerOverrides.Values))
            for (int i = 0; i < 4; i++)
            {
                if (vertex.GetWeight(i) <= 0) continue;
                int node = vertex.GetNode(i);
                if ((uint)node >= nodes.Count) return false;
                var name = nodes[node].Name;
                if (name.EndsWith(" ForeArm", StringComparison.OrdinalIgnoreCase)) forearm = true;
                else if (!name.EndsWith(" UpperArm", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(" ForeTwist", StringComparison.OrdinalIgnoreCase)) return false;
            }
            if (!forearm) return false;
        }
        return true;
    }

    private static PreviewSkin[] ArmChoices(ModelTextureSlotDictionary dictionary, string path, int[] slots,
        LithTechModelDocument document)
    {
        if (slots.Length == 0 || !dictionary.CftPlayerViewRoleSlotsByModelPath.ContainsKey(path)) return [];
        var boneSlots = slots.Where(slot => IsArmSlot(document, slot)).ToHashSet();
        var choices = new List<Dictionary<int, string>>();
        foreach (var key in dictionary.CftPlayerViewRoleTexturesByContext.Keys)
        {
            // Keep the row and faction together. Alias-only matches can combine different rows.
            if (!key.StartsWith("rowcharactertypecft", StringComparison.OrdinalIgnoreCase)) continue;
            bool gr = key.EndsWith("gr", StringComparison.OrdinalIgnoreCase);
            bool bl = key.EndsWith("bl", StringComparison.OrdinalIgnoreCase);
            if (!gr && !bl || path.EndsWith("_GR", StringComparison.OrdinalIgnoreCase) && !gr ||
                path.EndsWith("_BL", StringComparison.OrdinalIgnoreCase) && !bl) continue;
            var set = new Dictionary<int, string>();
            foreach (var slot in slots)
            {
                var result = ResolveCftPlayerViewRoleTextureContextSlot(dictionary, path, key, slot);
                if (result.Count == 1) set.Add(slot, result[0]);
                else if (boneSlots.Contains(slot) && TryGetUniqueCftPlayerViewRoleTextureCandidate(
                    dictionary.CftPlayerViewRoleTexturesByContext[key], CftPlayerViewTextureRole.Arm, out var arm))
                    set.Add(slot, arm);
            }
            choices.Add(set);
        }
        return DistinctSkins(choices, path.Contains("_WOMAN", StringComparison.OrdinalIgnoreCase)
            ? "FVIEW_HAND_WOMAN" : "FVIEW_HAND_SOV");
    }

    private static PreviewSkin[] DistinctSkins(IEnumerable<Dictionary<int, string>> choices, string preferred)
    {
        return choices.Where(set => set.Count > 0)
            .DistinctBy(set => string.Join("|", set.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}")),
                StringComparer.OrdinalIgnoreCase)
            .Select(set => new PreviewSkin(string.Join(" + ", set.OrderBy(kv => kv.Key)
                .Select(kv => Path.GetFileNameWithoutExtension(kv.Value)).Distinct(StringComparer.OrdinalIgnoreCase)), set))
            .OrderByDescending(s => s.Paths.Count)
            .ThenByDescending(s => s.Label.Equals(preferred, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => s.Label.StartsWith(preferred + "_", StringComparison.OrdinalIgnoreCase))
            .ThenBy(s => s.Label, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
