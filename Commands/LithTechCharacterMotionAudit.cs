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
            var session = new BatchSession(root, manifest, loadTextures: false);
            var candidatesSession = candidateRoot is null ? session : new BatchSession(candidateRoot, manifest, loadTextures: false);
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
                        object? mapping = null;
                        if (TryLoadModelDocument(item, out var motion, out _, true) &&
                            motion?.NativeSkeleton is { } bones && doc.NativeSkeleton is { } parentBones)
                        {
                            var targetNames = parentBones.GroupBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
                            var sourceNames = bones.GroupBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
                            var targetIndices = parentBones.ToDictionary(n => n.Index);
                            var sourceIndices = bones.ToDictionary(n => n.Index);
                            string? ParentName(LithTechSkeletonNode node, Dictionary<int, LithTechSkeletonNode> nodes) =>
                                node.ParentIndex < 0 ? "" : nodes.GetValueOrDefault(node.ParentIndex)?.Name;
                            var pairs = parentBones.Where(n => targetNames[n.Name].Length == 1 &&
                                sourceNames.TryGetValue(n.Name, out var matches) && matches.Length == 1)
                                .Select(n => (Target: n, Source: sourceNames[n.Name][0])).ToArray();
                            var parentMismatch = pairs.Where(p => !string.Equals(ParentName(p.Target, targetIndices),
                                ParentName(p.Source, sourceIndices), StringComparison.OrdinalIgnoreCase)).Select(p => p.Target.Name).ToArray();
                            var missing = parentBones.Where(n => !sourceNames.ContainsKey(n.Name)).Select(n => n.Name).ToArray();
                            var flagsMismatch = pairs.Count(p => p.Target.Flags != p.Source.Flags);
                            var bindings = doc.NativeAnimationBindings.Where(b => indices.Length == 1 && b.ChildIndex == indices[0].i + 1)
                                .Select(b => b.Name).ToArray();
                            var indexed = parentBones.Where(n => sourceIndices.ContainsKey(n.Index)).Select(n =>
                            {
                                var s = sourceIndices[n.Index];
                                double delta = n.GlobalBindMatrix.Zip(s.GlobalBindMatrix).Select(v => Math.Abs((double)v.First - v.Second))
                                    .DefaultIfEmpty().Max();
                                return new { index = n.Index, target = n.Name, source = s.Name,
                                    targetParent = n.ParentIndex, sourceParent = s.ParentIndex,
                                    sameFlags = n.Flags == s.Flags, bindDelta = delta };
                            }).ToArray();
                            mapping = new { targetBones = parentBones.Count, sourceBones = bones.Count, matched = pairs.Length,
                                missing, parentMismatch, flagsMismatch, duplicateTargetNames = targetNames.Count(p => p.Value.Length > 1),
                                duplicateSourceNames = sourceNames.Count(p => p.Value.Length > 1), sourceClips = motion.NativeAnimations.Count,
                                targetNodes = parentBones.Select(n => new { n.Index, n.Name, n.ParentIndex, n.Flags }),
                                sourceNodes = bones.Select(n => new { n.Index, n.Name, n.ParentIndex, n.Flags }),
                                indexed,
                                bindingNamesMatch = bindings.Length == 0 || bindings.SequenceEqual(motion.NativeAnimations.Select(a => a.Name)) };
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
                            compatible, reason, sameHierarchy, trackCompatible, maxBindDelta, mapping });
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
