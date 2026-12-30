using CFRezManager;
using System.IO;
using System.Reflection;
using System.Text;

static partial class Program
{
    static void RunConversionChecks(string run)
    {
        object Storage(string name) => Enum.Parse(App.GetType("CFRezManager.LtcStorage", true)!, name);
        byte[] Encode(byte[] data, bool csv, string storage = "Auto") =>
            (byte[])Call("LtcTextConverter", "Encode", data, csv, Storage(storage))!;
        byte[] Decode(byte[] data, bool csv) => (byte[])Call("LtcTextConverter", "Decode", data, csv)!;

        string sample = "\r\n( Model \n\t( Name \"角色, A\" ) // 모델\r( Pos -1 2 3 )\n" +
            string.Concat(Enumerable.Repeat("( Item 0004 )\n", 800)) + "\t( Item 100 )\r\n)";
        byte[] raw = Encoding.UTF8.GetBytes(sample);
        foreach (string storage in new[] { "Standard", "CrossFire" })
        {
            byte[] ltc = Encode(raw, false, storage);
            byte[] csv = Decode(ltc, true);
            byte[] rebuilt = Encode(csv, true);
            Check(storage + " LTC preserves mixed EOLs, quoted text, comments and repeated keys",
                ltc.Length < raw.Length && rebuilt.Take(4).SequenceEqual(ltc.Take(4)) && Decode(rebuilt, false).SequenceEqual(raw));
            string edited = Encoding.UTF8.GetString(csv).Replace("\"100\"", "\"200\"");
            Check(storage + " edited CSV updates exactly one value",
                Encoding.UTF8.GetString(Decode(Encode(Encoding.UTF8.GetBytes(edited), true), false)) == sample.Replace("100", "200"));
        }
        byte[] table = "id,name\r\n1,\"a,b\"\r\n"u8.ToArray();
        Check("plain CSV bytes survive LTC compression", Decode(Encode(table, true), true).SequenceEqual(table));
        bool rejected = false;
        try { Encode("Key,Value,Prefix,Separator,Suffix,EOL,Encoding,Storage\nx,y"u8.ToArray(), true); }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException) { rejected = true; }
        Check("truncated LTC CSV row is rejected", rejected);

        byte[] lta = (byte[])Call("LithTechLtaWriter", "Convert", Model(), "model.ltb")!;
        object?[] args = [lta, "model.lta", "lta", null, null];
        bool read = (bool)App.GetType("CFRezManager.LithTechModelDecoder", true)!.GetMethods()
            .Single(m => m.Name == "TryDecode" && m.GetParameters().Length == 5).Invoke(null, args)!;
        Check("LTB to LTA preserves triangles and UVs", read && args[3] is LithTechModelDocument model &&
            model.Meshes.Count == 2 && model.TriangleCount == 2 && model.Meshes.All(m => m.HasTextureCoordinates));
        Check("LTA model bytes survive both LTC modes",
            Decode(Encode(lta, false, "Standard"), false).SequenceEqual(lta) &&
            Decode(Encode(lta, false, "CrossFire"), false).SequenceEqual(lta));
        RunModelConversionChecks(lta);

        string folder = Path.Combine(run, "convert");
        string archive = Path.Combine(run, "convert.rez");
        Directory.CreateDirectory(Path.Combine(folder, "nested"));
        byte[] packed = Encode(raw, false);
        File.WriteAllBytes(Path.Combine(folder, "nested", "sample.ltc"), packed);
        RezArchiveWriter.WriteFromDirectory(folder, archive);
        var item = Call("MainWindow", "CreateArchivePlaceholderItem", archive, run)!;
        var selected = Array.CreateInstance(item.GetType(), 1);
        selected.SetValue(item, 0);
        var sources = (Array)Call("MainWindow", "BuildConversionSources", (object)selected)!;
        var source = sources.GetValue(0)!;
        var readBytes = (Func<byte[]>)source.GetType().GetProperty("Read")!.GetValue(source)!;
        Check("nested REZ conversion reads the same bytes as the loose file",
            sources.Length == 1 && readBytes().SequenceEqual(packed) &&
            (string)source.GetType().GetProperty("Extension")!.GetValue(source)! == "ltc");
    }

    static void RunModelConversionChecks(byte[] exported)
    {
        static byte[] Compile(byte[] text) => (byte[])Call("LithTechLtbWriter", "Convert", text, "test.lta")!;
        static byte[] Export(byte[] binary) => (byte[])Call("LithTechLtaWriter", "Convert", binary, "test.ltb")!;
        static LithTechModelDocument Load(byte[] binary)
        {
            object?[] args = [binary, "test.ltb", null, null];
            if (!(bool)Call("LithTechNativeLtbDecoder", "TryDecodeForConversion", args)!)
                throw new InvalidDataException(args[3]?.ToString());
            return (LithTechModelDocument)args[2]!;
        }
        Check("generated model survives LTA to LTB to LTA", Export(Compile(exported)).SequenceEqual(exported));
        const string text = """
            (lt-model-0
              (on-load-cmds (
                (set-command-string "custom_shader")
                (set-global-radius 85)
                (set-node-flags (("Root" 1) ("Arm" 2) ("Tip" 0)))
                (add-node-obb-list ((add-node-obb "Arm" (position (1 2 3)) (orientation (0 0 0 1)) (dimensions (4 5 6)))))
                (add-sockets ((socket "weapon" (parent "Tip") (pos (1 2 3)) (quat (0 0 0 1)) (scale (1 1 2)))))
                (anim-weightsets ((anim-weightset (name "upper") (weights (0 0.5 1)))))
                (add-childmodels ((child-model (filename "Models\external.ltb"))))
                (anim-bindings (
                  (anim-binding (name "Walk") (dims (12 24 36)) (translation (1 2 3)) (interp-time 95))
                  (anim-binding (name "Run") (dims (8 9 10)) (translation (4 5 6)) (child-index 1))))
                (lod-groups ((create-lod-group "piece" (lod-dists (0 64)) (shapes ("body" "NULL")))))
                (add-deformer (skel-deformer (target "body") (influences ("Root" "Arm" "Tip"))
                  (weightsets ((0 0.32 1 0.2 2 0.48) (0 0.25 1 0.75) (2 1)))))))
              (hierarchy (children ((transform "Root" (children ((transform "Arm"
                (matrix ((1 0 0 5) (0 1 0 0) (0 0 1 0) (0 0 0 1))) (children ((transform "Tip"))))))))))
              (shape "body" (geometry (mesh "body"
                (vertex ((0 0 0) (1 0 0) (0 1 0))) (tri-fs (0 1 2 2 1 0))
                (normals ((0 0 1) (0 0 1) (0 0 1)))
                (uvs ((0 0) (1 0) (0 1) (0.5 0.5))) (tex-fs (0 1 2 2 1 3))
                (uvs2 ((0 0) (1 0) (0 1))) (tex-fs2 (0 1 2 2 1 0))
                (colors (255 128 64))))
                (texture-indices (7 12)) (renderstyle-index 4) (render-priority 8))
              (animset "Walk" (dims (7 8 9)) (keyframe (keyframe (times (0 100)) (values ("" "step"))))
                (anims ((anim (parent "Root") (frames (posquat (
                  ((0 0 0) (0 0 0 1)) ((1 0 0) (0 0 1 0))))))))))
            """;
        byte[] binary = Compile(Encoding.UTF8.GetBytes(text));
        var doc = Load(binary);
        var mesh = doc.Meshes.Single();
        Check("v25 bone hierarchy, flags and global bind matrix", doc.NativeSkeleton is { Count: 3 } nodes &&
            nodes[2].ParentIndex == 1 && nodes[1].Flags == 2 && nodes[1].GlobalBindMatrix[3] == 5);
        Check("split UV seam retains all three exact weight values", mesh.Vertices.Count == 4 &&
            mesh.NativeSkinning is { IsDecoded: true } skin && skin.Vertices[0] == skin.Vertices[3] &&
            skin.Vertices[0].Weight2 == 0.48f && skin.Vertices[0].Node2 == 2);
        Check("material slots, style and independent UV sets", mesh.TextureSlotIndices!.SequenceEqual(new[] { 7, 12 }) &&
            mesh.RenderStyleIndex == 4 && mesh.TextureCoordinateSetCount == 2 &&
            mesh.GetTextureCoordinateSet(0)![3].X == 0.5 && mesh.GetTextureCoordinateSet(1)![3].X == 0);
        var clip = doc.NativeAnimations.Single();
        Check("animation timing, events, tracks and missing-track bind fallback",
            clip.InterpolationMilliseconds == 95 && clip.Times[1] == 100 && clip.Events[1] == "step" &&
            clip.Sample(1)[0].Position.X == 1 && clip.Sample(1)[1].Position.X == 5);
        Check("external child binding survives with a literal slash", doc.NativeChildModels.Single() == @"Models\external.ltb" &&
            doc.NativeAnimationBindings[1].ChildIndex == 1 && doc.NativeAnimationBindings[1].Translation.Z == 6);
        var rendered = Export(binary);
        string saved = Encoding.UTF8.GetString(rendered);
        Check("sockets, masks, OBBs, LODs, colors, dimensions and render priority survive",
            new[] { "(socket \"weapon\"", "(weights (0 0.5 1))", "(add-node-obb \"Arm\"", "(lod-dists (0 64))",
                "(colors (", "(dims (7 8 9))", "(dims (12 24 36))", "(render-priority 8)" }.All(saved.Contains));
        var edited = saved.Replace("(7 12)", "(7 14)").Replace("\"step\"", "\"jump\"");
        var changed = Load(Compile(Encoding.UTF8.GetBytes(edited)));
        Check("edited LTA material and animation are compiled",
            changed.Meshes[0].TextureSlotIndices![1] == 14 && changed.NativeAnimations[0].Events[1] == "jump");
        Check("rich model export is stable", Export(Compile(rendered)).SequenceEqual(rendered));
        const string legacy = """
            (shape "part" (parent "Tip") (geometry (mesh "part"
              (vertex ((0 0 0) (1 0 0) (0 1 0))) (tri-fs (0 1 2))
              (normals ((0, 0, 1) (0, 0, 1) (0, 0, 1))))))
            (hierarchy (children ((transform "Root" (children ((transform "Tip")))))))
            """;
        var rigid = Load(Compile(Encoding.UTF8.GetBytes(legacy)));
        Check("legacy unwrapped shape uses its declared rigid parent", rigid.Meshes.Single().NativeSkinning!.Vertices.All(v => v.Node0 == 1));
        foreach (string invalid in new[] { "(Config (id 1))", text[..^1], text.Replace("(0 1 2 2 1 0)", "(0 1 9 2 1 0)"),
            text.Replace("(parent \"Tip\")", "(parent \"Missing\")") })
        {
            bool rejected = false;
            try { Compile(Encoding.UTF8.GetBytes(invalid)); }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException) { rejected = true; }
            Check("invalid model input fails before output", rejected);
        }
    }
}
