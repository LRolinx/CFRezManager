using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace CFRezManager;

internal static class MotionLibraries
{
    private static readonly ConditionalWeakTable<ResourceIndex, ILookup<string, ResourceEntry>> ByName = new();
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record Link(int Child, string Reference, string Status, int CandidateCount,
        int? Id = null, string? Path = null, string? Archive = null, int AnimationCount = 0, string? Match = null);
    private sealed record Library(ResourceEntry File, LithTechModelDocument Model, string Digest);

    internal static IEnumerable<ResourceEntry> Candidates(ResourceIndex index, ResourceEntry parent, string declaration)
    {
        string path = LithTechResourceHeuristics.NormalizeResourcePath(declaration);
        if (!path.EndsWith(".ltb", StringComparison.OrdinalIgnoreCase)) return [];
        var lookup = ByName.GetValue(index, static root => root.Entries
            .Where(e => e.Path.EndsWith(".ltb", StringComparison.OrdinalIgnoreCase))
            .ToLookup(e => Path.GetFileName(e.Path), Names));
        // The declaration is only a lookup key, never a physical filename.
        return lookup[Path.GetFileName(path)].Where(e => e.Id != parent.Id &&
            (Names.Equals(e.Path, path) || e.Path.EndsWith("/" + path, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(e => Rank(parent, e)).ThenBy(e => e.Id);
    }

    private static int Rank(ResourceEntry parent, ResourceEntry candidate) =>
        (Names.Equals(Path.GetDirectoryName(parent.Path), Path.GetDirectoryName(candidate.Path)) ? 0 : 2) +
        (Names.Equals(parent.Archive, candidate.Archive) ? 0 : 1);

    // Some PV arm rigs number every exported bone, including the finger chains and weapon dummy.
    private static bool NumberedArmRig(LithTechModelDocument parent, LithTechModelDocument library, int child)
    {
        if (!LithTechAnimation.MatchesIndexedChild(parent, library, child)) return false;
        static string Stem(string name)
        {
            int n = name.Length;
            while (n > 0 && char.IsAsciiDigit(name[n - 1])) n--;
            return name[..n];
        }
        var bones = parent.NativeSkeleton!;
        return bones.Any(b => Names.Equals(Stem(b.Name), "FvARM-bone")) &&
            bones.Zip(library.NativeSkeleton!).All(pair =>
                Names.Equals(Stem(pair.First.Name), Stem(pair.Second.Name)));
    }

    internal static (IReadOnlyList<LithTechObjExportSource> Sources, List<Link> Links) Attach(
        ResourceIndex index, ResourceEntry parent, LithTechObjExportSource source, bool enabled)
    {
        var model = source.Document;
        var links = new List<Link>();
        var resolved = new Dictionary<int, string>();
        var selected = new Dictionary<int, LithTechObjExportSource>();
        var decoded = new Dictionary<int, Library?>();
        long remaining = 256L * 1024 * 1024;

        for (int i = 0; i < model.NativeChildModels.Count; i++)
        {
            int child = i + 1;
            string reference = model.NativeChildModels[i];
            // Keep the writer from retrying unresolved declarations against another child's selection.
            resolved[child] = "";
            if (!enabled)
            {
                links.Add(new(child, reference, "disabled", 0));
                continue;
            }

            var files = Candidates(index, parent, reference).ToArray();
            string status = files.Length == 0 ? "missing" : "incompatible";
            Library? chosen = null;
            string? match = null;
            foreach (var file in files)
            {
                if (chosen != null && Rank(parent, file) != Rank(parent, chosen.File)) break;
                if (!decoded.TryGetValue(file.Id, out var library))
                {
                    if (decoded.Count >= 64 || file.Size > Math.Min(remaining, ConversionSource.MaxBytes))
                    {
                        status = "limit";
                        chosen = null;
                        break;
                    }
                    remaining -= file.Size;
                    try
                    {
                        byte[] bytes = index.Read(file.Id, ConversionSource.MaxBytes);
                        var doc = ModelTools.Decode(file.Path, bytes);
                        library = new(file, doc, Convert.ToHexString(SHA256.HashData(bytes)));
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                    {
                        library = null;
                    }
                    decoded[file.Id] = library;
                }
                if (library == null)
                {
                    status = "unreadable";
                    continue;
                }
                if (model.NativeSkeleton is not { Count: > 1 } ||
                    library.Model is not { NativeSkeleton.Count: > 1, NativeAnimations.Count: > 0, NativeChildModels.Count: 0 })
                    continue;
                bool named = LithTechAnimation.MatchesChild(model, library.Model, child);
                if (!named && !NumberedArmRig(model, library.Model, child)) continue;
                if (chosen != null && chosen.Digest != library.Digest)
                {
                    status = "ambiguous";
                    chosen = null;
                    break;
                }
                chosen ??= library;
                match = named ? "named" : "numberedArm";
            }

            if (chosen == null)
            {
                links.Add(new(child, reference, status, files.Length));
                continue;
            }

            var fileEntry = chosen.File;
            string key = $"{fileEntry.Id}/{fileEntry.Path}";
            resolved[child] = key;
            // BlenderRigWriter applies per-child translations. Never export a library's reference geometry.
            var motion = chosen.Model with { Meshes = [], NativeSkeleton = model.NativeSkeleton };
            selected.TryAdd(fileEntry.Id, new("motion", key, motion, null));
            links.Add(new(child, reference, "linked", files.Length, fileEntry.Id, fileEntry.Path,
                fileEntry.Archive, chosen.Model.NativeAnimations.Count, match));
        }
        var main = source with { Document = model with { NativeResolvedChildPaths = resolved } };
        return ([main, .. selected.Values], links);
    }
}
