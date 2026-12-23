using System.IO;
using System.Text;
using System.Text.Json;

namespace CFRezManager;

internal static partial class LithTechObjExportCommand
{
    internal static int RunCharacterMotionAudit(string root, string manifest, string output)
    {
        try
        {
            var session = new BatchSession(root, manifest);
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
                    foreach (var item in session.CharacterCandidates(reference))
                    {
                        bool compatible = false;
                        string reason = "decode-failed";
                        if (TryLoadModelDocument(item, out var motion, out _, true) &&
                            motion?.NativeSkeleton is { } bones && doc.NativeSkeleton is { } parentBones)
                        {
                            bool same = LithTechAnimation.SameBindSkeleton(doc, motion);
                            compatible = same && motion.NativeChildModels.Count == 0 && motion.NativeAnimations.Count > 0 &&
                                indices.Length == 1 && LithTechAnimation.MatchesChild(doc, motion, indices[0].i + 1);
                            reason = compatible ? "exact-bind-and-tracks" : !same ? "different-bind" : "no-matching-tracks";
                        }
                        candidates.Add(new { physical = GetObjSourceResourcePath(item), hash = item.ArchiveFile?.Md5,
                            compatible, reason });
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
