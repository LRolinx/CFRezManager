using System.IO;
using System.Numerics;

namespace CFRezManager;

public sealed partial class LithTechAnimation
{
    internal static LithTechModelDocument RetargetNamedChild(LithTechModelDocument model,
        LithTechModelDocument motion, int child, string targetPrefix, string sourcePrefix, bool identity = false)
    {
        var target = model.NativeSkeleton ?? throw new InvalidDataException("Missing target skeleton.");
        var source = motion.NativeSkeleton ?? throw new InvalidDataException("Missing source skeleton.");
        if (!identity && (string.IsNullOrWhiteSpace(targetPrefix) || string.IsNullOrWhiteSpace(sourcePrefix)))
            throw new InvalidDataException("Retarget prefixes are required.");
        string TranslateName(string name) => !identity && (name.Equals(targetPrefix, StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(targetPrefix + " ", StringComparison.OrdinalIgnoreCase)
            ) ? sourcePrefix + name[targetPrefix.Length..] : name;
        var byName = source.GroupBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        var indices = new int[target.Count];
        var used = new HashSet<int>();
        for (int i = 0; i < target.Count; i++)
        {
            var node = target[i];
            if (node.Index != i || !byName.TryGetValue(TranslateName(node.Name), out var found) ||
                found.Length != 1 || !used.Add(found[0].Index) || found[0].Flags != node.Flags)
                throw new InvalidDataException("Retarget node is missing, ambiguous or has different flags: " + node.Name);
            indices[i] = found[0].Index;
        }
        for (int i = 0; i < target.Count; i++)
        {
            int parent = target[i].ParentIndex;
            if (source[indices[i]].ParentIndex != (parent < 0 ? -1 : indices[parent]))
                throw new InvalidDataException("Retarget parent mismatch: " + target[i].Name);
        }
        var bindings = model.NativeAnimationBindings.Where(x => x.ChildIndex == child).ToArray();
        if (bindings.Length != 0 && !bindings.Select(x => x.Name).SequenceEqual(motion.NativeAnimations.Select(x => x.Name)))
            throw new InvalidDataException("Retarget animation names do not match.");

        static Matrix4x4[] Globals(IReadOnlyList<LithTechSkeletonNode> bones)
        {
            var result = new Matrix4x4[bones.Count];
            for (int i = 0; i < bones.Count; i++)
            {
                if (bones[i].Index != i || bones[i].ParentIndex >= bones.Count || bones[i].ParentIndex < -1)
                    throw new InvalidDataException("Invalid retarget skeleton indices.");
                var m = LithTechPoseEvaluator.ReadBind(bones[i].GlobalBindMatrix);
                var x = new Vector3(m.M11, m.M12, m.M13);
                var y = new Vector3(m.M21, m.M22, m.M23);
                var z = new Vector3(m.M31, m.M32, m.M33);
                if (MathF.Abs(x.LengthSquared() - 1) > .01f || MathF.Abs(y.LengthSquared() - 1) > .01f ||
                    MathF.Abs(z.LengthSquared() - 1) > .01f || MathF.Abs(Vector3.Dot(x, y)) > .01f ||
                    MathF.Abs(Vector3.Dot(x, z)) > .01f || MathF.Abs(Vector3.Dot(y, z)) > .01f ||
                    Vector3.Dot(Vector3.Cross(x, y), z) < .99f)
                    throw new InvalidDataException("Retarget requires rigid bind matrices.");
                result[i] = m;
            }
            return result;
        }
        static Matrix4x4 Local(Matrix4x4[] global, int index, int parent) =>
            parent < 0 ? global[index] : global[index] * LithTechPoseEvaluator.RigidInverse(global[parent]);
        static Matrix4x4 Rotation(Matrix4x4 m) =>
            Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m)));
        var sg = Globals(source);
        var tg = Globals(target);
        var sourceRest = new Matrix4x4[target.Count];
        var targetRest = new Matrix4x4[target.Count];
        var parentBasis = new Matrix4x4[target.Count];
        for (int i = 0; i < target.Count; i++)
        {
            int s = indices[i], sp = source[s].ParentIndex, tp = target[i].ParentIndex;
            sourceRest[i] = Local(sg, s, sp);
            targetRest[i] = Local(tg, i, tp);
            parentBasis[i] = (sp < 0 ? Matrix4x4.Identity : Rotation(sg[sp])) *
                (tp < 0 ? Matrix4x4.Identity : Matrix4x4.Transpose(Rotation(tg[tp])));
        }
        var clips = motion.NativeAnimations.Select(clip =>
        {
            var tracks = new Track[target.Count];
            for (int i = 0; i < target.Count; i++)
            {
                var original = clip.tracks[indices[i]];
                int frames = clip.Times.Length;
                var positions = new Vector3[frames];
                var rotations = new Quaternion[frames];
                var inverseSourceRotation = Matrix4x4.Transpose(Rotation(sourceRest[i]));
                var targetRotation = Rotation(targetRest[i]);
                for (int f = 0; f < frames; f++)
                {
                    var p = original.Positions.Length switch { 0 => Vector3.Zero, 1 => original.Positions[0], _ => original.Positions[f] };
                    var q = original.Rotations.Length switch { 0 => Quaternion.Identity, 1 => original.Rotations[0], _ => original.Rotations[f] };
                    positions[f] = targetRest[i].Translation + Vector3.TransformNormal(p - sourceRest[i].Translation, parentBasis[i]);
                    var rotation = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q)) * inverseSourceRotation * targetRotation;
                    rotations[f] = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rotation));
                }
                tracks[i] = new(positions, rotations);
            }
            return new LithTechAnimation(clip.Name, clip.Times, clip.Events, clip.InterpolationMilliseconds, tracks)
                { Translation = clip.Translation };
        }).ToArray();
        return motion with { NativeSkeleton = target, NativeAnimations = clips,
            NativeMotionTransformKey = identity ? "rest-retarget-identity-v1" : "rest-retarget-v1:" + targetPrefix + ":" + sourcePrefix };
    }
}
