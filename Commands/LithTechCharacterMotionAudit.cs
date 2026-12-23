using System.IO;
using System.Text;
using System.Text.Json;

namespace CFRezManager;

internal static partial class LithTechObjExportCommand
{
    internal static int RunCharacterMotionAudit(string root, string manifest, string output, string? candidateRoot = null)
    {
        try
        {
            var session = new BatchSession(root, manifest);
            var candidatesSession = candidateRoot is null ? session : new BatchSession(candidateRoot, manifest);
            using var writer = new StreamWriter(output, false, new UTF8Encoding(false));
            foreach (var line in File.ReadLines(manifest).Skip(1))
            {
                var fields = line.Split('\t');
                if (fields.Length != 4) continue;
                var (id, model, physical, reference) = (fields[0], fields[1], fields[2], fields[3]);
                try
                {
                    if (!model.Replace('\\', '/').StartsWith("Models/Character/", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Only character models are accepted.");
                    var parent = session.Find(physical.Length > 0 ? physical : model).Single();
                    if (!TryLoadModelDocument(parent, out var doc, out var error, true) || doc?.NativeSkeleton is null)
                        throw new InvalidDataException(error ?? "Parent has no skeleton.");
                    var indices = doc.NativeChildModels.Select((name, i) => (name, i))
                        .Where(p => p.name.Equals(reference, StringComparison.OrdinalIgnoreCase)).ToArray();
                    var candidates = new List<object>();
                    foreach (var item in candidatesSession.CharacterCandidates(reference))
                    {
                        bool compatible = false;
                        string reason = "decode-failed";
                        bool sameHierarchy = false;
                        bool trackCompatible = false;
                        double? maxBindDelta = null;
                        if (TryLoadModelDocument(item, out var motion, out _, true) &&
                            motion?.NativeSkeleton is { } bones && doc.NativeSkeleton is { } parentBones)
                        {
                            sameHierarchy = bones.Count == parentBones.Count && bones.Zip(parentBones).All(pair =>
                                pair.First.Index == pair.Second.Index && pair.First.ParentIndex == pair.Second.ParentIndex &&
                                pair.First.Name.Equals(pair.Second.Name, StringComparison.OrdinalIgnoreCase));
                            if (sameHierarchy && bones.Zip(parentBones).All(pair =>
                                    pair.First.GlobalBindMatrix.Count == pair.Second.GlobalBindMatrix.Count))
                                maxBindDelta = bones.Zip(parentBones).SelectMany(pair =>
                                    pair.First.GlobalBindMatrix.Zip(pair.Second.GlobalBindMatrix)
                                        .Select(v => Math.Abs((double)v.First - v.Second))).DefaultIfEmpty().Max();
                            bool same = LithTechAnimation.SameBindSkeleton(doc, motion);
                            trackCompatible = sameHierarchy && motion.NativeChildModels.Count == 0 &&
                                motion.NativeAnimations.Count > 0 && indices.Length == 1 &&
                                LithTechAnimation.MatchesChild(doc, motion, indices[0].i + 1);
                            compatible = same && motion.NativeChildModels.Count == 0 && motion.NativeAnimations.Count > 0 &&
                                indices.Length == 1 && LithTechAnimation.MatchesChild(doc, motion, indices[0].i + 1);
                            reason = compatible ? "exact-bind-and-tracks" : !same ? "different-bind" : "no-matching-tracks";
                        }
                        candidates.Add(new { physical = GetObjSourceResourcePath(item), hash = item.ArchiveFile?.Md5,
                            compatible, reason, sameHierarchy, trackCompatible, maxBindDelta });
                    }
                    writer.WriteLine(JsonSerializer.Serialize(new { id, model, reference, candidates }));
                }
                catch (Exception ex) { writer.WriteLine(JsonSerializer.Serialize(new { id, model, reference, error = ex.Message })); }
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}
