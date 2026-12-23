using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;

namespace CFRezManager;

internal static partial class LithTechObjExportCommand
{
    private const int MaxObjModelBytes = 128 * 1024 * 1024;
    private const int MaxObjWorldDatBytes = 256 * 1024 * 1024;

    private readonly record struct ModelObjExportJob(ExplorerItem Item, string RelativePath);

    private sealed record Options(string SourceRoot, IReadOnlyList<string> ModelQueries, string OutputPath, string? TextureContext, bool BlenderData, bool NativeCoordinates, string? TextureRoot)
    {
        public string ModelQueryDescription => string.Join(" | ", ModelQueries);
    }

    public static bool IsInvocation(string[] args)
    {
        return args.Any(arg =>
            string.Equals(arg, "--export-obj", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "export-obj", StringComparison.OrdinalIgnoreCase));
    }

    public static int Run(string[] args)
    {
        try
        {
            Options options = ParseOptions(args);
            LithTechObjExportResult result = Export(options, out string mappingReportPath, out int skippedCount, out List<string> skippedDetails);

            string summaryPath = Path.Combine(
                Path.GetDirectoryName(result.ObjPath) ?? Environment.CurrentDirectory,
                $"{Path.GetFileNameWithoutExtension(result.ObjPath)}_cli_export_result.txt");
            WriteSummary(summaryPath, options, result, mappingReportPath, skippedCount, skippedDetails);

            Console.WriteLine($"OBJ: {result.ObjPath}");
            Console.WriteLine($"MTL: {result.MtlPath}");
            Console.WriteLine($"Texture folder: {result.TextureDirectoryPath}");
            if (!string.IsNullOrWhiteSpace(result.TextureReportPath))
            {
                Console.WriteLine($"Texture report: {result.TextureReportPath}");
            }

            if (!string.IsNullOrWhiteSpace(result.TextureSlotReportPath))
            {
                Console.WriteLine($"Texture slot report: {result.TextureSlotReportPath}");
            }

            if (!string.IsNullOrWhiteSpace(mappingReportPath))
            {
                Console.WriteLine($"Mapping report: {mappingReportPath}");
            }

            Console.WriteLine($"Summary: {summaryPath}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static Options ParseOptions(string[] args)
    {
        string? sourceRoot = null;
        var modelQueries = new List<string>();
        string? outputPath = null;
        var textureContexts = new List<string>();
        string? textureRoot = null;

        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];
            if (string.Equals(arg, "--export-obj", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "export-obj", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TryReadOptionValue(args, ref index, "--source-root", out string? sourceRootValue) ||
                TryReadOptionValue(args, ref index, "--root", out sourceRootValue))
            {
                sourceRoot = sourceRootValue;
                continue;
            }

            if (TryReadOptionValue(args, ref index, "--model", out string? modelValue) ||
                TryReadOptionValue(args, ref index, "--query", out modelValue))
            {
                modelQueries.Add(modelValue!);
                continue;
            }

            if (TryReadOptionValue(args, ref index, "--output", out string? outputValue) ||
                TryReadOptionValue(args, ref index, "-o", out outputValue))
            {
                outputPath = outputValue;
                continue;
            }

            if (TryReadOptionValue(args, ref index, "--texture-context", out string? textureContextValue))
            {
                if (!string.IsNullOrWhiteSpace(textureContextValue)) textureContexts.Add(textureContextValue);
                continue;
            }

            if (TryReadOptionValue(args, ref index, "--texture-root", out string? textureRootValue))
            {
                textureRoot = textureRootValue;
                continue;
            }

            if (arg.Equals("--blender-data", StringComparison.OrdinalIgnoreCase) || arg.Equals("--native-coordinates", StringComparison.OrdinalIgnoreCase)) continue;
            if (modelQueries.Count == 0)
            {
                modelQueries.Add(arg);
            }
            else if (outputPath is null)
            {
                outputPath = arg;
            }
        }

        if (args.Contains("--blender-data", StringComparer.OrdinalIgnoreCase) &&
            args.Contains("--native-coordinates", StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("--native-coordinates cannot be combined with --blender-data.");

        UserSettings settings = UserSettings.Load();
        sourceRoot ??= Directory.Exists(settings.LastRezDirectory)
            ? settings.LastRezDirectory
            : settings.LastDirectory;

        if (string.IsNullOrWhiteSpace(sourceRoot) || !Directory.Exists(sourceRoot))
        {
            throw new InvalidOperationException("Missing --source-root, and no saved resource root directory is available.");
        }

        if (modelQueries.Count == 0 || modelQueries.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidOperationException("Missing --model <model name or resource path>; specify --model more than once to export multiple models together.");
        }

        if (string.IsNullOrWhiteSpace(outputPath))
        {
            string outputDirectory = Directory.Exists(settings.LastOutputDirectory)
                ? settings.LastOutputDirectory
                : Environment.CurrentDirectory;
            string outputStem = Path.GetFileNameWithoutExtension(modelQueries[0]);
            if (modelQueries.Count > 1)
            {
                outputStem = $"{outputStem}_batch_{modelQueries.Count.ToString(CultureInfo.InvariantCulture)}";
            }

            outputPath = Path.Combine(outputDirectory, $"{SanitizePathSegment(outputStem)}.obj");
        }

        string? textureContext = textureContexts.Count == 0 ? null : string.Join(';', textureContexts);
        return new Options(Path.GetFullPath(sourceRoot), modelQueries.ToArray(), Path.GetFullPath(outputPath), textureContext,
            args.Contains("--blender-data", StringComparer.OrdinalIgnoreCase),
            args.Contains("--native-coordinates", StringComparer.OrdinalIgnoreCase), textureRoot);
    }

    private static bool TryReadOptionValue(string[] args, ref int index, string optionName, out string? value)
    {
        value = null;
        string arg = args[index];
        if (!string.Equals(arg, optionName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (index + 1 >= args.Length)
        {
            throw new InvalidOperationException($"Missing value for {optionName}.");
        }

        index++;
        value = args[index];
        return true;
    }

    // A batch keeps the archive tree and texture indices alive across individual exports.
    private sealed class BatchSession
    {
        internal readonly ExplorerItem Root;
        internal LithTechModelTextureLoader.GlobalTextureResolverState? Textures;
        internal readonly Dictionary<string, ExplorerItem> Ltc;
        private readonly Dictionary<string, List<ExplorerItem>> models = new(StringComparer.OrdinalIgnoreCase);
        private readonly RezArchive?[] archives;
        private readonly Dictionary<string, Dictionary<string, Dictionary<int, string>>>? bindings;
        private readonly Dictionary<string, Dictionary<string, Dictionary<int, string>>>? inferredBindings;
        private readonly Dictionary<string, Dictionary<string, string>>? childBindings;
        internal sealed record ChildDeclaration(string Physical, string Md5, string Evidence, bool Alternative = false,
            bool ByIndex = false, string? RetargetTargetPrefix = null, string? RetargetSourcePrefix = null,
            bool ReferenceAlias = false, bool RetargetIdentity = false);
        private readonly Dictionary<string, Dictionary<string, ChildDeclaration>>? childDeclarations;
        internal bool HasBindings => bindings is not null;

        internal BatchSession(string directory, string manifest, bool loadTextures = true)
        {
            string bindingFile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifest))!, "bindings.json");
            string childFile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifest))!, "child-bindings.json");
            if (File.Exists(childFile))
                childBindings = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(
                    File.ReadAllText(childFile)) ?? throw new InvalidDataException("Invalid child bindings");
            string declarationsFile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifest))!, "child-declarations.json");
            if (File.Exists(declarationsFile))
                childDeclarations = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, ChildDeclaration>>>(
                    File.ReadAllText(declarationsFile), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new InvalidDataException("Invalid child declarations");
            if (File.Exists(bindingFile))
                bindings = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Dictionary<int, string>>>>(
                    File.ReadAllText(bindingFile)) ?? throw new InvalidDataException("Invalid batch bindings");
              string inferredFile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifest))!, "inferred-bindings.json");
              if (File.Exists(inferredFile))
                  inferredBindings = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Dictionary<int, string>>>>(
                      File.ReadAllText(inferredFile)) ?? throw new InvalidDataException("Invalid inferred bindings");
            Root = BuildDirectoryTree(directory);
            LoadAllArchives(Root);
            var files = EnumerateFiles(Root).ToArray();
            archives = files.Select(x => x.Archive).Where(x => x is not null).Distinct().ToArray();
            Ltc = files.Where(x => x.FileExtension.Equals("ltc", StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => NormalizePath(x.OutputRelativePath), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var item in files.Where(x => LithTechModelDecoder.IsCandidate(x.FileExtension)))
            {
                string full = NormalizePath(GetObjSourceResourcePath(item));
                Add(full, item);
                // Archive names may contain characters sanitized for disk output.
                // Keep the archive's own spelling as a lookup key as well.
                if (item.ArchiveFile is not null)
                {
                    string logical = NormalizePath(item.ArchiveFile.FullPath);
                    Add(logical, item);
                    string prefix = string.Join("/", full.Split('/').Take(2));
                    Add(prefix + "/" + logical, item);
                }
                // REZ entries have an archive directory preceding the logical resource path.
                var match = System.Text.RegularExpressions.Regex.Match(full, @"^rez\d*/[^/]+/(.+)$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (match.Success) Add(match.Groups[1].Value, item);
            }
            if (loadTextures) Textures = LithTechModelTextureLoader.CreateGlobalResolverState(Root);
        }

        internal IReadOnlyList<string> ResolveBinding(string id, string mesh, int slot)
        {
              return TryBinding(bindings, id, mesh, slot) is string recorded ? [recorded] :
                  TryBinding(inferredBindings, id, mesh, slot) is string inferred ? [inferred] : [];
        }

        private static string? TryBinding(Dictionary<string, Dictionary<string, Dictionary<int, string>>>? source,
            string id, string mesh, int slot) =>
            source is not null && source.TryGetValue(id, out var meshes) &&
            meshes.TryGetValue(mesh.Trim().ToLowerInvariant(), out var slots) && slots.TryGetValue(slot, out var texture)
                ? texture : null;

        internal string BindingSource(string id, string mesh, int slot) =>
            TryBinding(bindings, id, mesh, slot) is not null ? "recorded-mesh-slot" :
            TryBinding(inferredBindings, id, mesh, slot) is not null ? "unique-basename-inferred" : "unmapped";

        internal bool HasRecordedBindings(string id) => bindings?.ContainsKey(id) == true;

        internal void ClearTextureCaches()
        {
            Textures = null;
            LithTechModelTextureLoader.ClearDecodedTextureCaches(Root, archives);
            Textures = LithTechModelTextureLoader.CreateGlobalResolverState(Root);
            GC.Collect();
        }

        private void Add(string path, ExplorerItem item)
        {
            if (!models.TryGetValue(path, out var entries)) models[path] = entries = [];
            if (!entries.Contains(item)) entries.Add(item);
        }

        private readonly Dictionary<ExplorerItem, string> hashes = new(ReferenceEqualityComparer.Instance);

        internal IEnumerable<ExplorerItem> CharacterCandidates(string reference)
        {
            string name = Path.GetFileName(reference.Replace('\\', '/'));
            return models.Values.SelectMany(items => items).Distinct()
                .Where(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    (item.ArchiveFile?.FullPath.Replace('\\', '/') ?? "")
                        .StartsWith("Models/Character/", StringComparison.OrdinalIgnoreCase));
        }

        internal string? ChildOverride(string id, string reference) =>
            childBindings is not null && childBindings.TryGetValue(id, out var children) &&
            children.TryGetValue(reference, out var path) ? path : null;

        internal ChildDeclaration? Declaration(string id, string reference) =>
            childDeclarations is not null && childDeclarations.TryGetValue(id, out var children) &&
            children.TryGetValue(reference, out var declaration) ? declaration : null;

        internal ExplorerItem? FindChild(ExplorerItem parent, string reference)
        {
            string parentPath = NormalizePath(GetObjSourceResourcePath(parent));
            string child = NormalizePath(reference).TrimStart('/');
            string relative = parentPath[..(parentPath.LastIndexOf('/') + 1)] + child;
            if (models.TryGetValue(relative, out var local) && local.Count == 1) return local[0];
            // Child names are often relative to the logical directory and may
            // reside in a different REZ package from the parent.
            string logicalParent = NormalizePath(parent.ArchiveFile?.FullPath ?? parentPath);
            string logicalRelative = logicalParent[..(logicalParent.LastIndexOf('/') + 1)] + child;
            if (!models.TryGetValue(logicalRelative, out var candidates) &&
                !models.TryGetValue(child, out candidates)) return null;
            if (candidates.Count == 0) return null;
            if (candidates.Count == 1) return candidates[0];
            string archive = string.Join("/", parentPath.Split('/').Take(2)) + "/";
            var sameArchive = candidates.Where(x => NormalizePath(GetObjSourceResourcePath(x))
                .StartsWith(archive, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (sameArchive.Length == 1) return sameArchive[0];
            string Hash(ExplorerItem item)
            {
                if (!hashes.TryGetValue(item, out string? hash))
                    hashes[item] = hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                        ReadExplorerFileBytes(item, MaxObjModelBytes)));
                return hash;
            }
            return candidates.Select(Hash).Distinct(StringComparer.Ordinal).Count() == 1
                ? candidates.OrderBy(x => GetObjSourceResourcePath(x), StringComparer.OrdinalIgnoreCase).First() : null;
        }

        internal IReadOnlyList<ExplorerItem> Find(string path)
        {
            if (!models.TryGetValue(NormalizePath(path), out var entries))
                throw new InvalidOperationException("Model path was not found: " + path);
            if (entries.Count != 1)
            {
                string Hash(ExplorerItem item)
                {
                    if (!hashes.TryGetValue(item, out string? hash))
                        hashes[item] = hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                            ReadExplorerFileBytes(item, MaxObjModelBytes)));
                    return hash;
                }
                if (entries.Select(Hash).Distinct(StringComparer.Ordinal).Count() != 1)
                    throw new InvalidOperationException("Multiple physical copies; supply an archive-qualified path: " + path);
                return [entries.OrderBy(GetObjSourceResourcePath, StringComparer.OrdinalIgnoreCase).First()];
            }
            return entries;
        }
    }

    internal static int RunBatch(string sourceRoot, string manifest, string output)
    {
        try
        {
            Directory.CreateDirectory(output);
            var lines = File.ReadAllLines(manifest);
            var session = new BatchSession(sourceRoot, manifest);
            string logPath = Path.Combine(output, "export-status.tsv");
            using var log = new StreamWriter(logPath, append: true, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            int failed = 0;
            int attempted = 0;
            foreach (string line in lines.Skip(1))
            {
                var fields = line.Split('\t');
                if (fields.Length != 4 || fields[0].Length == 0) continue;
                string id = fields[0], model = fields[1], context = fields[2], physical = fields[3];
                if (id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
                    throw new InvalidDataException("Invalid batch id");
                string folder = Path.Combine(output, id);
                string obj = Path.Combine(folder, id + ".obj");
                string done = Path.Combine(folder, "export.done");
                if (File.Exists(done)) continue;
                try
                {
                    Directory.CreateDirectory(folder);
                    var options = new Options(sourceRoot, [string.IsNullOrEmpty(physical) ? model : physical], obj,
                        string.IsNullOrEmpty(context) ? null : context, true, false, null);
                    LithTechObjExportResult result;
                    if (session.HasBindings) result = ExportRecordedBatch(session, options, id);
                    else
                    {
                        result = Export(options, out _, out int skipped, out var details, session);
                        if (skipped > 0) throw new InvalidOperationException(string.Join(" | ", details));
                    }
                    File.WriteAllText(done, result.MissingTextureCount.ToString(CultureInfo.InvariantCulture));
                    log.WriteLine($"{id}\texported\t{result.MissingTextureCount}\t");
                }
                catch (Exception ex)
                {
                    failed++;
                    log.WriteLine($"{id}\tfailed\t\t{ex.Message.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')}");
                }
                if (++attempted % 64 == 0) session.ClearTextureCaches();
            }
            return failed == 0 ? 0 : 1;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    private static LithTechObjExportResult ExportRecordedBatch(BatchSession session, Options options, string id)
    {
        ExplorerItem item = session.Find(options.ModelQueries[0]).Single();
        if (!TryLoadModelDocument(item, out var document, out string? error, true) || document is null)
            throw new InvalidOperationException(error ?? "Decoder returned no model document.");
        document = ApplyLtcShapeTextureBindings(item, document, session.Ltc);
        string? inferred = null;
        string context = options.TextureContext ?? "";
        string revision = context.StartsWith("wegame:", StringComparison.Ordinal) ? context.Split('|', 2)[0][7..] : "";
        string originalContext = revision.Length > 0 ? context[(context.IndexOf('|') + 1)..] : context;
        if (!session.HasRecordedBindings(id) && originalContext.StartsWith("inventory:", StringComparison.Ordinal) && session.Textures is not null)
        {
            int[] slots = document.Meshes.SelectMany(m => m.TextureSlotIndices ?? []).Distinct().ToArray();
            string logical = item.ArchiveFile?.FullPath.Replace('\\', '/') ?? "";
            if (slots.Length == 1 && logical.StartsWith("Models/", StringComparison.OrdinalIgnoreCase))
            {
                string candidate = "ModelTextures/" + Path.ChangeExtension(logical[7..], ".dtx").Replace('\\', '/');
                if (session.Textures.Resolve(candidate) is not null) inferred = candidate;
            }
        }
        string ResourcePath(ExplorerItem resource) => revision.Length == 0 ? GetObjSourceResourcePath(resource) :
            "wegame/" + (resource.ArchiveFile?.Md5 ?? revision) + "/" + GetObjSourceResourcePath(resource);
        var resolvedChildren = new Dictionary<int, string>();
        document = document with { NativeResolvedChildPaths = resolvedChildren };
        var source = new LithTechObjExportSource(Path.GetFileNameWithoutExtension(item.Name),
            ResourcePath(item), document, CreateObjTextureResolver(item, session.Textures),
            TextureContext: options.TextureContext,
            BatchMeshSlotResolver: (mesh, slot) => inferred is not null ? [inferred] : session.ResolveBinding(id, mesh, slot),
              BatchBindingSourceResolver: (mesh, slot) => inferred is not null ? "unique-path-inferred" : session.BindingSource(id, mesh, slot));
        var sources = new List<LithTechObjExportSource> { source };
        if (document.NativeSkeleton is { Count: > 1 })
        {
            for (int i = 0; i < document.NativeChildModels.Count; i++)
            {
                string reference = document.NativeChildModels[i];
                string? childOverride = session.ChildOverride(id, reference);
                var declaration = session.Declaration(id, reference);
                if (childOverride is not null && declaration is not null)
                    throw new InvalidDataException("Duplicate child selection: " + reference);
                string? selected = childOverride ?? declaration?.Physical;
                var child = selected is null ? session.FindChild(item, reference) : session.Find(selected).Single();
                if (child is null || !TryLoadModelDocument(child, out var motion, out _, true) ||
                    motion?.NativeSkeleton is not { Count: > 1 } || motion.NativeChildModels.Count != 0 ||
                    motion.NativeAnimations.Count == 0)
                {
                    if (declaration is not null) throw new InvalidDataException("Declared child could not be decoded: " + reference);
                    continue;
                }
                bool namedRetarget = declaration?.RetargetTargetPrefix is not null || declaration?.RetargetSourcePrefix is not null;
                bool retarget = namedRetarget || declaration?.RetargetIdentity == true;
                if (retarget && declaration!.ByIndex || namedRetarget && declaration!.RetargetIdentity)
                    throw new InvalidDataException("Conflicting child mapping modes: " + reference);
                if (declaration is not null)
                {
                    static string Package(string path) => string.Join("/", path.Replace('\\', '/').Split('/').Take(2));
                    bool nameMatches = string.Equals(Path.GetFileName(reference.Replace('\\', '/')), child.Name, StringComparison.OrdinalIgnoreCase);
                    bool verifiedAlias = declaration.ReferenceAlias && LithTechAnimation.SameBindSkeleton(document, motion);
                    if ((!retarget && !document.NativeSkeleton!.Zip(motion.NativeSkeleton).All(p => p.First.Flags == p.Second.Flags)) ||
                        (!nameMatches && !verifiedAlias) || (declaration.ReferenceAlias && !verifiedAlias) ||
                        (!declaration.Alternative && !Package(GetObjSourceResourcePath(item)).Equals(Package(GetObjSourceResourcePath(child)), StringComparison.OrdinalIgnoreCase)) ||
                        !string.Equals(child.ArchiveFile?.Md5, declaration.Md5, StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(declaration.Evidence))
                        throw new InvalidDataException("Declared child failed source or skeleton checks: " + reference);
                }
                if (retarget)
                    motion = LithTechAnimation.RetargetNamedChild(document, motion, i + 1,
                        declaration!.RetargetTargetPrefix ?? "", declaration.RetargetSourcePrefix ?? "", declaration.RetargetIdentity);
                bool matches = declaration?.ByIndex == true
                    ? LithTechAnimation.MatchesIndexedChild(document, motion, i + 1)
                    : LithTechAnimation.MatchesChild(document, motion, i + 1);
                if (!matches)
                {
                    if (declaration is not null) throw new InvalidDataException("Declared child hierarchy mismatch: " + reference);
                    continue;
                }
                if (declaration?.ByIndex == true)
                    motion = motion with { NativeSkeleton = document.NativeSkeleton, NativeMotionTransformKey = "indexed-v1" };
                if (selected is not null)
                {
                    if (declaration is null && !LithTechAnimation.SameBindSkeleton(document, motion))
                        throw new InvalidDataException("Child override has a different bind skeleton: " + reference);
                    resolvedChildren[i + 1] = ResourcePath(child);
                }
                sources.Add(source with { Name = Path.GetFileNameWithoutExtension(child.Name),
                    ResourcePath = ResourcePath(child), Document = motion,
                    TextureResolver = CreateObjTextureResolver(child, session.Textures) });
            }
        }
        string motions = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(options.OutputPath))!, "motions");
        return LithTechObjExporter.ExportForBlender(options.OutputPath, sources, motions);
    }

    private static LithTechObjExportResult Export(
        Options options,
        out string mappingReportPath,
        out int skippedCount,
        out List<string> skippedDetails,
        BatchSession? batch = null)
    {
        ExplorerItem root = batch?.Root ?? BuildDirectoryTree(options.SourceRoot);
        if (batch is null) LoadAllArchives(root);

        var matches = new List<ExplorerItem>();
        var seenMatches = new HashSet<ExplorerItem>(ReferenceEqualityComparer.Instance);
        foreach (string modelQuery in options.ModelQueries)
        {
            foreach (ExplorerItem item in batch is null ? FindModelItems(root, modelQuery) : batch.Find(modelQuery))
            {
                if (seenMatches.Add(item))
                {
                    matches.Add(item);
                }
            }
        }

        matches = matches.OrderBy(item => item.OutputRelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        if (matches.Count == 0)
        {
            throw new InvalidOperationException($"No model matched '{options.ModelQueryDescription}'.");
        }

        if (matches.Count > 50)
        {
            throw new InvalidOperationException($"Model queries matched {matches.Count.ToString(CultureInfo.InvariantCulture)} files; use more specific paths.");
        }

        var globalTextureResolver = batch?.Textures ?? LithTechModelTextureLoader.CreateGlobalResolverState(root);
        Func<IEnumerable<string>, IReadOnlyList<string>>? textureConfigResolver = LithTechModelTextureConfigIndex.CreateResolver(root);
        Func<string, int, IReadOnlyList<string>>? textureSlotResolver = LithTechModelTextureConfigIndex.CreateTextureSlotResolver(root);
        Func<string, int, IReadOnlyList<string>>? inferredTextureSlotResolver =
            LithTechModelTextureConfigIndex.CreateInferredTextureSlotResolver(root);
        Func<string, int, IReadOnlyList<string>>? previewCharacterRoleTextureSlotResolver =
            LithTechModelTextureConfigIndex.CreatePreviewCharacterRoleTextureSlotResolver(root);
        Func<string, bool>? modelTextureSlotMappingPresenceResolver =
            LithTechModelTextureConfigIndex.CreateModelTextureSlotMappingPresenceResolver(root);
        Func<string, string, int, IReadOnlyList<string>>? textureContextSlotResolver = string.IsNullOrWhiteSpace(options.TextureContext)
            ? null
            : LithTechModelTextureConfigIndex.CreateTextureContextSlotResolver(root);
        Func<string, string, int, IReadOnlyList<string>>? inferredTextureContextSlotResolver = string.IsNullOrWhiteSpace(options.TextureContext)
            ? null
            : LithTechModelTextureConfigIndex.CreateInferredTextureContextSlotResolver(root);
        Func<string, int, IReadOnlyList<string>>? ltcPreviewVariantTextureSlotResolver =
            LithTechModelTextureConfigIndex.CreateLtcPreviewVariantTextureSlotResolver(root);
        Func<string, string, int, IReadOnlyList<string>>? ltcPreviewVariantTextureContextSlotResolver = string.IsNullOrWhiteSpace(options.TextureContext)
            ? null
            : LithTechModelTextureConfigIndex.CreateLtcPreviewVariantTextureContextSlotResolver(root);
        Func<string, int, IReadOnlyList<string>>? previewNormalizedBasenameTextureSlotResolver =
            LithTechModelTextureConfigIndex.CreatePreviewNormalizedBasenameTextureSlotResolver(root);
        Func<string, int, IReadOnlyList<string>>? variantSlotUvTextureSlotResolver =
            LithTechModelTextureConfigIndex.CreateVariantSlotUvTextureSlotResolver(root);
        Func<string, string, int, IReadOnlyList<string>>? variantSlotUvTextureContextSlotResolver = string.IsNullOrWhiteSpace(options.TextureContext)
            ? null
            : LithTechModelTextureConfigIndex.CreateVariantSlotUvTextureContextSlotResolver(root);
        Func<string, int, IReadOnlyList<string>>? motionParentSlotTextureSlotResolver =
            LithTechModelTextureConfigIndex.CreateMotionParentSlotTextureSlotResolver(root);
        Func<string, string, int, IReadOnlyList<string>>? motionParentContextSlotResolver = string.IsNullOrWhiteSpace(options.TextureContext)
            ? null
            : LithTechModelTextureConfigIndex.CreateMotionParentContextSlotResolver(root);
        Func<string, int, IReadOnlyList<string>>? meshNameDerivedTextureSlotResolver =
            LithTechModelTextureConfigIndex.CreateMeshNameDerivedTextureSlotResolver(root);
        Func<string, string, int, IReadOnlyList<string>>? meshNameDerivedTextureContextSlotResolver = string.IsNullOrWhiteSpace(options.TextureContext)
            ? null
            : LithTechModelTextureConfigIndex.CreateMeshNameDerivedTextureContextSlotResolver(root);
        Func<string, string, int, string, IReadOnlyList<string>>? meshTextureResolver = LithTechModelMeshTextureResolver.CreateResolver(root);
        Func<string, string, int, IReadOnlyList<string>>? equivalentArmTextureContextSlotResolver = string.IsNullOrWhiteSpace(options.TextureContext)
            ? null
            : LithTechModelTextureConfigIndex.CreateEquivalentArmTextureContextSlotResolver(root);
        Func<string, string, int, IReadOnlyList<string>>? cftPlayerViewRoleTextureContextSlotResolver = string.IsNullOrWhiteSpace(options.TextureContext)
            ? null
            : LithTechModelTextureConfigIndex.CreateCftPlayerViewRoleTextureContextSlotResolver(root);
        Func<string, string, int, IReadOnlyList<string>>? cftIdentityModelAliasTextureContextSlotResolver = string.IsNullOrWhiteSpace(options.TextureContext)
            ? null
            : LithTechModelTextureConfigIndex.CreateCftIdentityModelAliasTextureContextSlotResolver(root);
        Func<string, string, int, IReadOnlyList<string>>? weaponPreviewVariantTextureContextSlotResolver = string.IsNullOrWhiteSpace(options.TextureContext)
            ? null
            : LithTechModelTextureConfigIndex.CreateWeaponPreviewVariantTextureContextSlotResolver(root);
        Func<string, int, IReadOnlyList<string>>? weaponPreviewVariantTextureSlotResolver =
            LithTechModelTextureConfigIndex.CreateWeaponPreviewVariantTextureSlotResolver(root);
        Func<IEnumerable<string>, IReadOnlyList<string>>? datTextureReferenceResolver = LithTechDatTextureReferenceIndex.CreateResolver(root);
        Func<IEnumerable<string>, IReadOnlyList<string>>? textureReferenceResolver =
            TextureReferenceResolver.Combine(textureConfigResolver, datTextureReferenceResolver);
        Dictionary<string, ExplorerItem> ltcItemsByPath = batch?.Ltc ?? EnumerateFiles(root)
            .Where(item => string.Equals(item.FileExtension, "ltc", StringComparison.OrdinalIgnoreCase))
            .GroupBy(item => NormalizePath(item.OutputRelativePath), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var sources = new List<LithTechObjExportSource>();
        skippedCount = 0;
        skippedDetails = [];

        foreach (ModelObjExportJob job in batch is null ? BuildModelObjExportJobs(matches) :
                 matches.Select(item => new ModelObjExportJob(item, SanitizePathSegment(Path.GetFileNameWithoutExtension(item.Name)))).ToList())
        {
            if (TryLoadModelDocument(job.Item, out LithTechModelDocument? document, out string? decodeError, options.BlenderData) &&
                document is not null)
            {
                document = ApplyLtcShapeTextureBindings(job.Item, document, ltcItemsByPath);
                if (document.StorageDescription.Contains("DAT world", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(options.TextureRoot))
                {
                    string textureRoot = NormalizePath(options.TextureRoot).TrimEnd('/');
                    document = document with
                    {
                        Meshes = document.Meshes.Select(mesh => string.IsNullOrWhiteSpace(mesh.TexturePath)
                            ? mesh
                            : mesh with
                            {
                                TexturePath = mesh.TexturePath.StartsWith(textureRoot + "/", StringComparison.OrdinalIgnoreCase)
                                    ? mesh.TexturePath
                                    : textureRoot + "/" + mesh.TexturePath.TrimStart('/')
                            }).ToArray()
                    };
                }
                sources.Add(new LithTechObjExportSource(
                    CreateObjSourceName(job),
                    GetObjSourceResourcePath(job.Item),
                    document,
                    CreateObjTextureResolver(job.Item, globalTextureResolver),
                    textureReferenceResolver,
                    textureSlotResolver,
                    meshTextureResolver,
                    options.TextureContext,
                    textureContextSlotResolver,
                    modelTextureSlotMappingPresenceResolver,
                    inferredTextureSlotResolver,
                    inferredTextureContextSlotResolver,
                    equivalentArmTextureContextSlotResolver,
                    weaponPreviewVariantTextureContextSlotResolver,
                    weaponPreviewVariantTextureSlotResolver,
                    ltcPreviewVariantTextureSlotResolver,
                    ltcPreviewVariantTextureContextSlotResolver,
                    previewNormalizedBasenameTextureSlotResolver,
                    variantSlotUvTextureSlotResolver,
                    motionParentSlotTextureSlotResolver,
                    motionParentContextSlotResolver,
                    cftPlayerViewRoleTextureContextSlotResolver,
                    cftIdentityModelAliasTextureContextSlotResolver,
                    previewCharacterRoleTextureSlotResolver,
                    variantSlotUvTextureContextSlotResolver,
                    meshNameDerivedTextureSlotResolver,
                    meshNameDerivedTextureContextSlotResolver));

                if (batch is not null && document.NativeSkeleton is { Count: > 1 })
                {
                    var parentSource = sources[^1];
                    for (int childIndex = 0; childIndex < document.NativeChildModels.Count; childIndex++)
                    {
                        var child = batch.FindChild(job.Item, document.NativeChildModels[childIndex]);
                        if (child is null || !TryLoadModelDocument(child, out var motion, out _, true) ||
                            motion?.NativeSkeleton is not { Count: > 1 } || motion.NativeChildModels.Count != 0 ||
                            motion.NativeAnimations.Count == 0 || !LithTechAnimation.MatchesChild(document, motion, childIndex + 1))
                            continue;
                        sources.Add(parentSource with
                        {
                            Name = Path.GetFileNameWithoutExtension(child.Name),
                            ResourcePath = GetObjSourceResourcePath(child),
                            Document = motion,
                            TextureResolver = CreateObjTextureResolver(child, globalTextureResolver)
                        });
                    }
                }
            }
            else
            {
                skippedCount++;
                string sourcePath = GetObjSourceResourcePath(job.Item);
                skippedDetails.Add($"{sourcePath}: {decodeError ?? "Decoder returned no model document."}");
            }
        }

        if (sources.Count == 0)
        {
            throw new InvalidOperationException("Matched files were found, but no model could be decoded for OBJ export.");
        }

        LithTechObjExportResult result = options.BlenderData
            ? LithTechObjExporter.ExportForBlender(options.OutputPath, sources,
                batch is null ? null : Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(options.OutputPath))!, "motions"))
            : LithTechObjExporter.Export(options.OutputPath, sources, options.NativeCoordinates);
        if (result.MissingTextureCount > 0)
        {
            Console.Error.WriteLine($"Warning: OBJ exported with missing textures on {result.MissingTextureCount} mesh(es). " +
                "Textures may be in other REZ archives. Set --root to the full game directory. " +
                $"Report: {result.TextureReportPath}");
        }
        mappingReportPath = result.MissingTextureCount == 0
            ? string.Empty
            : LithTechTextureMappingScanner.WriteReport(result.ObjPath, root, sources);
        return result;
    }

    private static LithTechModelDocument ApplyLtcShapeTextureBindings(
        ExplorerItem modelItem,
        LithTechModelDocument document,
        IReadOnlyDictionary<string, ExplorerItem> ltcItemsByPath)
    {
        if (!string.Equals(modelItem.FileExtension, "ltb", StringComparison.OrdinalIgnoreCase))
        {
            return document;
        }

        string ltcPath = NormalizePath(GetObjSourceResourcePath(modelItem));
        int ltbDirectoryIndex = ltcPath.LastIndexOf("/LTB/", StringComparison.OrdinalIgnoreCase);
        if (ltbDirectoryIndex >= 0)
        {
            ltcPath = ltcPath[..ltbDirectoryIndex] + "/LTC/" + ltcPath[(ltbDirectoryIndex + "/LTB/".Length)..];
        }

        ltcPath = Path.ChangeExtension(ltcPath, ".ltc")?.Replace('\\', '/') ?? string.Empty;
        if (ltcPath.Length == 0 || !ltcItemsByPath.TryGetValue(ltcPath, out ExplorerItem? ltcItem))
        {
            return document;
        }

        try
        {
            byte[] data = ReadExplorerFileBytes(ltcItem, MaxObjModelBytes);
            if (!CrossFireLtcDecoder.TryDecodeNativeText(data, out CrossFireLtcTextDocument? ltcDocument, out _) ||
                ltcDocument is null ||
                !LithTechModelDecoder.TryParseShapeTextureBindings(
                    ltcDocument.Text,
                    out IReadOnlyList<LithTechShapeTextureBinding> bindings,
                    out _))
            {
                return document;
            }

            var bindingsByName = new Dictionary<string, LithTechShapeTextureBinding>(StringComparer.OrdinalIgnoreCase);
            var ambiguousNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LithTechShapeTextureBinding binding in bindings)
            {
                if (ambiguousNames.Contains(binding.ShapeName))
                {
                    continue;
                }

                if (bindingsByName.TryGetValue(binding.ShapeName, out LithTechShapeTextureBinding? existing))
                {
                    bool identicalBinding = existing.RenderStyleIndex == binding.RenderStyleIndex &&
                                            existing.TextureIndices.SequenceEqual(binding.TextureIndices);
                    if (!identicalBinding)
                    {
                        bindingsByName.Remove(binding.ShapeName);
                        ambiguousNames.Add(binding.ShapeName);
                    }

                    continue;
                }

                bindingsByName.Add(binding.ShapeName, binding);
            }

            bool anyMatched = false;
            LithTechMesh[] meshes = document.Meshes.Select(mesh =>
            {
                if (!bindingsByName.TryGetValue(mesh.Name, out LithTechShapeTextureBinding? binding))
                {
                    return mesh;
                }

                anyMatched = true;
                return mesh with
                {
                    TextureSlotIndices = binding.TextureIndices,
                    RenderStyleIndex = binding.RenderStyleIndex,
                    HasAuthoritativeTextureBindings = true
                };
            }).ToArray();

            return anyMatched ? document with { Meshes = meshes } : document;
        }
        catch
        {
            return document;
        }
    }

    private static void WriteSummary(
        string summaryPath,
        Options options,
        LithTechObjExportResult result,
        string mappingReportPath,
        int skippedCount,
        IReadOnlyList<string> skippedDetails)
    {
        using var writer = new StreamWriter(summaryPath, false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.WriteLine("CF Rez Manager command-line OBJ export");
        writer.WriteLine();
        writer.WriteLine($"Source root: {options.SourceRoot}");
        writer.WriteLine($"Model query: {options.ModelQueryDescription}");
        if (!string.IsNullOrWhiteSpace(options.TextureContext))
        {
            writer.WriteLine($"Texture context: {options.TextureContext}");
        }
        writer.WriteLine($"OBJ: {result.ObjPath}");
        writer.WriteLine($"MTL: {result.MtlPath}");
        writer.WriteLine($"Texture folder: {result.TextureDirectoryPath}");
        if (!string.IsNullOrWhiteSpace(result.TextureReportPath))
        {
            writer.WriteLine($"Texture report: {result.TextureReportPath}");
        }

        if (!string.IsNullOrWhiteSpace(result.TextureSlotReportPath))
        {
            writer.WriteLine($"Texture slot report: {result.TextureSlotReportPath}");
        }

        if (!string.IsNullOrWhiteSpace(mappingReportPath))
        {
            writer.WriteLine($"Mapping report: {mappingReportPath}");
        }

        writer.WriteLine();
        writer.WriteLine($"Sources: {result.SourceCount.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"Meshes: {result.MeshCount.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"Vertices: {result.VertexCount.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"Triangles: {result.TriangleCount.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"Meshes skipped (non-finite geometry): {result.InvalidGeometryMeshCount.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"Textures exported: {result.TextureCount.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"Missing textures: {result.MissingTextureCount.ToString(CultureInfo.InvariantCulture)}");
        writer.WriteLine($"Skipped matched files: {skippedCount.ToString(CultureInfo.InvariantCulture)}");
        if (skippedDetails.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("Skipped file decode errors:");
            foreach (string detail in skippedDetails)
            {
                writer.WriteLine($"- {detail}");
            }
        }
    }

    private static List<ExplorerItem> FindModelItems(ExplorerItem root, string query)
    {
        string normalizedQuery = NormalizePath(query);
        bool queryLooksLikePath = normalizedQuery.Contains('/', StringComparison.Ordinal);
        string queryName = Path.GetFileName(normalizedQuery);
        string queryStem = Path.GetFileNameWithoutExtension(queryName);
        List<ExplorerItem> modelItems = EnumerateFiles(root)
            .Where(item => LithTechModelDecoder.IsCandidate(item.FileExtension) || LithTechWorldDatDecoder.IsCandidate(item.FileExtension))
            .ToList();

        List<ExplorerItem> exact = modelItems
            .Where(item => MatchesModelQuery(item, normalizedQuery, queryName, queryStem, queryLooksLikePath, exact: true))
            .ToList();
        if (exact.Count > 0)
        {
            return exact
                .OrderBy(item => item.OutputRelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        return modelItems
            .Where(item => MatchesModelQuery(item, normalizedQuery, queryName, queryStem, queryLooksLikePath, exact: false))
            .OrderBy(item => item.OutputRelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool MatchesModelQuery(
        ExplorerItem item,
        string normalizedQuery,
        string queryName,
        string queryStem,
        bool queryLooksLikePath,
        bool exact)
    {
        string path = NormalizePath(string.IsNullOrWhiteSpace(item.OutputRelativePath) ? item.Name : item.OutputRelativePath);
        string name = NormalizePath(item.Name);
        string stem = Path.GetFileNameWithoutExtension(name);
        string pathStem = NormalizePath(Path.ChangeExtension(path, null) ?? path);

        if (exact)
        {
            bool exactPathMatch =
                string.Equals(path, normalizedQuery, StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith("/" + normalizedQuery, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(pathStem, normalizedQuery, StringComparison.OrdinalIgnoreCase);
            if (queryLooksLikePath)
            {
                return exactPathMatch;
            }

            return exactPathMatch ||
                   string.Equals(name, queryName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(stem, queryStem, StringComparison.OrdinalIgnoreCase);
        }

        if (queryLooksLikePath)
        {
            return path.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase);
        }

        return path.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase) ||
               name.Contains(queryName, StringComparison.OrdinalIgnoreCase) ||
               (!string.IsNullOrWhiteSpace(queryStem) && stem.Contains(queryStem, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<ExplorerItem> EnumerateFiles(ExplorerItem item)
    {
        if (item.IsFile)
        {
            yield return item;
        }

        foreach (ExplorerItem child in item.Children)
        {
            foreach (ExplorerItem file in EnumerateFiles(child))
            {
                yield return file;
            }
        }
    }

    internal static ExplorerItem BuildDirectoryTree(string folder)
    {
        string rootName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(rootName))
        {
            rootName = folder;
        }

        var root = new ExplorerItem
        {
            Name = rootName,
            Kind = ExplorerItemKind.Directory,
            SourcePath = folder,
            OutputRelativePath = string.Empty
        };

        PopulateDirectory(root, folder, folder);
        root.SortChildren();
        return root;
    }

    private static void PopulateDirectory(ExplorerItem parent, string folder, string rootFolder)
    {
        foreach (string directory in SafeEnumerateDirectories(folder))
        {
            string relativePath = Path.GetRelativePath(rootFolder, directory);
            var directoryItem = new ExplorerItem
            {
                Name = Path.GetFileName(directory),
                Kind = ExplorerItemKind.Directory,
                SourcePath = directory,
                OutputRelativePath = SanitizeRelativePath(relativePath)
            };

            PopulateDirectory(directoryItem, directory, rootFolder);
            if (directoryItem.Children.Count > 0)
            {
                parent.AddChild(directoryItem);
            }
        }

        foreach (string rezPath in SafeEnumerateRezFiles(folder))
        {
            parent.AddChild(CreateArchivePlaceholderItem(rezPath, rootFolder));
        }

        foreach (string filePath in SafeEnumerateResourceFiles(folder))
        {
            parent.AddChild(CreateLocalFileItem(filePath, rootFolder));
        }
    }

    private static ExplorerItem CreateArchivePlaceholderItem(string rezPath, string rootFolder)
    {
        string relativePath = Path.ChangeExtension(Path.GetRelativePath(rootFolder, rezPath), null) ?? Path.GetFileNameWithoutExtension(rezPath);
        return new ExplorerItem
        {
            Name = Path.GetFileNameWithoutExtension(rezPath),
            Kind = ExplorerItemKind.RezArchive,
            SourcePath = rezPath,
            OutputRelativePath = SanitizeRelativePath(relativePath),
            IsLoaded = false
        };
    }

    private static ExplorerItem CreateLocalFileItem(string filePath, string rootFolder)
    {
        string relativePath = Path.GetRelativePath(rootFolder, filePath);
        return new ExplorerItem
        {
            Name = Path.GetFileName(filePath),
            Kind = ExplorerItemKind.LocalFile,
            SourcePath = filePath,
            OutputRelativePath = SanitizeRelativePath(relativePath)
        };
    }

    private static ExplorerItem CreateArchiveChildItem(RezNode node, RezArchive archive, string parentOutputPath)
    {
        string outputRelativePath = CombineRelativePath(parentOutputPath, SanitizePathSegment(node.Name));

        if (node is RezDirectoryNode directory)
        {
            return new ExplorerItem
            {
                Name = directory.Name,
                Kind = ExplorerItemKind.RezDirectory,
                SourcePath = archive.FilePath,
                OutputRelativePath = outputRelativePath,
                Archive = archive,
                ArchiveDirectory = directory,
                IsLoaded = false
            };
        }

        var file = (RezFileNode)node;
        return new ExplorerItem
        {
            Name = file.Name,
            Kind = ExplorerItemKind.RezFile,
            SourcePath = archive.FilePath,
            OutputRelativePath = outputRelativePath,
            Archive = archive,
            ArchiveFile = file
        };
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string folder)
    {
        try
        {
            return Directory.EnumerateDirectories(folder).ToList();
        }
        catch
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeEnumerateRezFiles(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder)
                .Where(file => string.Equals(Path.GetExtension(file), ".rez", StringComparison.OrdinalIgnoreCase))
                .Where(RezArchiveReader.IsRezArchive)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeEnumerateResourceFiles(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder)
                .Where(file => !string.Equals(Path.GetExtension(file), ".rez", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    internal static void LoadAllArchives(ExplorerItem rootItem)
        => LoadArchives(rootItem, false);

    internal static void LoadArchives(ExplorerItem rootItem, bool skipUnreadable)
    {
        var archives = new List<ExplorerItem>();
        CollectArchiveItems(rootItem, archives);

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4)
        };

        Parallel.ForEach(archives, options, archive =>
        {
            try
            {
                LoadContainerChildren(archive);
                LoadAllRezDirectories(archive);
            }
            catch (Exception ex) when (skipUnreadable && ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        });
    }

    private static void CollectArchiveItems(ExplorerItem item, List<ExplorerItem> archives)
    {
        if (item.Kind == ExplorerItemKind.RezArchive)
        {
            archives.Add(item);
            return;
        }

        foreach (ExplorerItem child in item.Children)
        {
            CollectArchiveItems(child, archives);
        }
    }

    private static void LoadAllRezDirectories(ExplorerItem item)
    {
        foreach (ExplorerItem child in item.Children.ToArray())
        {
            if (child.Kind == ExplorerItemKind.RezDirectory)
            {
                LoadContainerChildren(child);
                LoadAllRezDirectories(child);
            }
        }
    }

    private static void LoadContainerChildren(ExplorerItem item)
    {
        if (item.IsLoaded)
        {
            return;
        }

        if (item.Kind == ExplorerItemKind.RezArchive)
        {
            var reader = new RezArchiveReader();
            RezArchive archive = reader.Read(item.SourcePath);
            item.Archive = archive;
            item.ArchiveDirectory = archive.Root;
        }

        if (item.Archive is null || item.ArchiveDirectory is null)
        {
            item.IsLoaded = true;
            return;
        }

        item.Children.Clear();
        foreach (RezNode child in item.ArchiveDirectory.Children)
        {
            item.AddChild(CreateArchiveChildItem(child, item.Archive, item.OutputRelativePath));
        }

        item.SortChildren();
        item.IsLoaded = true;
    }

    private static List<ModelObjExportJob> BuildModelObjExportJobs(IEnumerable<ExplorerItem> items)
    {
        var jobs = new List<ModelObjExportJob>();
        var seenItems = new HashSet<ExplorerItem>();
        var usedRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (ExplorerItem item in LithTechModelPartGrouper.ExpandNumberedSiblingParts(items))
        {
            string selectedRootPath = item.IsFile
                ? SanitizePathSegment(Path.GetFileNameWithoutExtension(item.Name))
                : SanitizePathSegment(item.Name);
            CollectModelObjExportJobs(item, selectedRootPath, jobs, seenItems, usedRelativePaths);
        }

        return jobs;
    }

    private static void CollectModelObjExportJobs(
        ExplorerItem item,
        string relativePath,
        List<ModelObjExportJob> jobs,
        HashSet<ExplorerItem> seenItems,
        HashSet<string> usedRelativePaths)
    {
        if (item.Kind == ExplorerItemKind.LocalFile ||
            item.Kind == ExplorerItemKind.RezFile && item.Archive is not null && item.ArchiveFile is not null)
        {
            if (LithTechModelDecoder.IsCandidate(item.FileExtension) || LithTechWorldDatDecoder.IsCandidate(item.FileExtension))
            {
                AddModelObjExportJob(item, relativePath, jobs, seenItems, usedRelativePaths);
            }

            return;
        }

        foreach (ExplorerItem child in item.Children)
        {
            string childRelativePath = CombineRelativePath(relativePath, SanitizePathSegment(child.Name));
            CollectModelObjExportJobs(child, childRelativePath, jobs, seenItems, usedRelativePaths);
        }
    }

    private static void AddModelObjExportJob(
        ExplorerItem item,
        string relativePath,
        List<ModelObjExportJob> jobs,
        HashSet<ExplorerItem> seenItems,
        HashSet<string> usedRelativePaths)
    {
        if (!seenItems.Add(item))
        {
            return;
        }

        string safeRelativePath = string.IsNullOrWhiteSpace(relativePath)
            ? SanitizePathSegment(Path.GetFileNameWithoutExtension(item.Name))
            : relativePath;
        string withoutExtension = Path.ChangeExtension(safeRelativePath, null) ?? safeRelativePath;
        jobs.Add(new ModelObjExportJob(item, MakeUniqueRelativePath(withoutExtension, usedRelativePaths)));
    }

    private static string MakeUniqueRelativePath(string relativePath, HashSet<string> usedRelativePaths)
    {
        if (usedRelativePaths.Add(relativePath))
        {
            return relativePath;
        }

        string? directory = Path.GetDirectoryName(relativePath);
        string fileName = Path.GetFileNameWithoutExtension(relativePath);
        string extension = Path.GetExtension(relativePath);
        for (int index = 2; ; index++)
        {
            string candidateName = $"{fileName} ({index}){extension}";
            string candidate = string.IsNullOrEmpty(directory)
                ? candidateName
                : Path.Combine(directory, candidateName);
            if (usedRelativePaths.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static string CreateObjSourceName(ModelObjExportJob job)
    {
        string name = Path.ChangeExtension(job.RelativePath, null) ?? job.RelativePath;
        return name
            .Replace(Path.DirectorySeparatorChar, '_')
            .Replace(Path.AltDirectorySeparatorChar, '_')
            .Replace('/', '_')
            .Replace('\\', '_');
    }

    private static string GetObjSourceResourcePath(ExplorerItem item)
    {
        return string.IsNullOrWhiteSpace(item.OutputRelativePath)
            ? item.Name
            : item.OutputRelativePath;
    }

    internal static Func<string, ImageSource?>? CreateObjTextureResolver(
        ExplorerItem item,
        LithTechModelTextureLoader.GlobalTextureResolverState? globalTextureResolver)
    {
        Func<string, ImageSource?>? primaryResolver = LithTechModelTextureLoader.CreateResolver(item);
        if (primaryResolver is null)
        {
            return globalTextureResolver?.Resolve;
        }

        if (globalTextureResolver is null)
        {
            return primaryResolver;
        }

        return texturePath => globalTextureResolver.Resolve(texturePath) ??
            (globalTextureResolver.HasMatchingResource(texturePath) ? null : primaryResolver(texturePath));
    }

    private static bool TryLoadModelDocument(ExplorerItem item, out LithTechModelDocument? document, out string? errorMessage, bool blenderData)
    {
        document = null;
        errorMessage = null;

        try
        {
            string extension = item.FileExtension;
            int maxBytes = LithTechWorldDatDecoder.IsCandidate(extension)
                ? MaxObjWorldDatBytes
                : MaxObjModelBytes;
            byte[] data = ReadExplorerFileBytes(item, maxBytes);
            if (blenderData && item.FileExtension.Equals("ltb", StringComparison.OrdinalIgnoreCase) &&
                LithTechModelDecoder.TryDecodeWithSkinning(data, item.Name, out document, out errorMessage))
                return true;
            if (LithTechWorldDatDecoder.IsCandidate(extension))
            {
                return LithTechWorldDatDecoder.TryDecode(data, item.Name, out document, out errorMessage);
            }

            return LithTechModelDecoder.TryDecode(data, item.Name, extension, out document, out errorMessage);
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static byte[] ReadExplorerFileBytes(ExplorerItem item, int maxBytes)
    {
        if (item.Kind == ExplorerItemKind.LocalFile)
        {
            var info = new FileInfo(item.SourcePath);
            if (!info.Exists || info.Length < 0 || info.Length > maxBytes || info.Length > int.MaxValue)
            {
                throw new InvalidOperationException($"File is too large for export: {item.Name}");
            }

            return File.ReadAllBytes(item.SourcePath);
        }

        if (item.Archive is null ||
            item.ArchiveFile is null ||
            item.ArchiveFile.Size < 0 ||
            item.ArchiveFile.Size > maxBytes)
        {
            throw new InvalidOperationException($"File is too large for export: {item.Name}");
        }

        byte[] data = new byte[item.ArchiveFile.Size];
        using Stream source = RezArchiveReader.OpenFileRead(item.Archive, item.ArchiveFile);
        source.ReadExactly(data);
        return data;
    }

    private static string SanitizeRelativePath(string relativePath)
    {
        string[] parts = relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return Path.Combine(parts.Select(SanitizePathSegment).ToArray());
    }

    private static string SanitizePathSegment(string value)
    {
        char[] invalidChars = Path.GetInvalidFileNameChars();
        string sanitized = new string(value.Select(ch => invalidChars.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? "_" : sanitized;
    }

    private static string CombineRelativePath(string parent, string child)
    {
        return string.IsNullOrEmpty(parent) ? child : Path.Combine(parent, child);
    }

    private static string NormalizePath(string value)
    {
        return value
            .Trim()
            .Trim('"', '\'')
            .Replace('\\', '/')
            .TrimStart('/');
    }
}
