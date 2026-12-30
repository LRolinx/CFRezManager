using CFRezManager;
using System.Buffers.Binary;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Program
{
    private const string Logical = "ModelTextures/CopyCheck/Shared.png";
    private static readonly string FixtureRoot = Path.GetFullPath("artifacts/texture-copy-check/fixtures-" + Guid.NewGuid().ToString("N"));
    private static readonly List<string> Results = ["case\texpected\tobserved\tresult"];
    private static readonly Type Loader = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechModelTextureLoader")!;
    private static readonly MethodInfo Global = Loader.GetMethod("CreateGlobalResolver")!;
    private static readonly MethodInfo GlobalState = Loader.GetMethod("CreateGlobalResolverState", BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo Combined = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechObjExportCommand")!.GetMethod("CreateObjTextureResolver", BindingFlags.Static | BindingFlags.NonPublic)!;

    [STAThread]
    private static void Main(string[] args)
    {
        string? resourceRoot = null;
        string output = "artifacts/texture-copy-check/results.tsv";
        for (int index = 0; index < args.Length; index++)
        {
            if (args[index] == "--resources" && index + 1 < args.Length) resourceRoot = args[++index];
            else if (args[index] == "--output" && index + 1 < args.Length) output = args[++index];
            else throw new ArgumentException("Expected --resources <snapshot> or --output <report.tsv>.");
        }
        Directory.CreateDirectory(FixtureRoot);
        byte[] color = [10, 20, 30, 255, 40, 50, 60, 255, 70, 80, 90, 255, 100, 110, 120, 255];
        byte[] different = (byte[])color.Clone(); different[0]++;
        byte[] alpha = (byte[])color.Clone(); alpha[3] = 128;
        byte[] tailColor = (byte[])color.Clone(); tailColor[^2]++;
        byte[] tailAlpha = (byte[])color.Clone(); tailAlpha[^1] = 128;
        byte[] original = Png(color, 2, 2, 96);
        byte[] metadata = Png(color, 2, 2, 144);
        byte[] padded = PngWithTextChunk(original, 1024);
        if (PixelHash(original) != PixelHash(padded)) throw new Exception("PNG metadata fixture changed pixels");
        byte[] other = Png(different, 2, 2, 96);
        byte[] transparent = Png(alpha, 2, 2, 96);
        byte[] dimensions = Png(color, 1, 4, 96);
        byte[] lastColor = Png(tailColor, 2, 2, 96);
        byte[] lastAlpha = Png(tailAlpha, 2, 2, 96);
        if (original.SequenceEqual(metadata)) throw new Exception("Metadata fixture must have different stored bytes");

        foreach (bool loose in new[] { false, true })
        {
            string kind = loose ? "loose" : "REZ";
            Check(kind + " identical bytes", [Copy(kind + "-same-a", original, loose), Copy(kind + "-same-b", original, loose)], true);
            Check(kind + " identical pixels, different DPI/bytes", [Copy(kind + "-meta-a", original, loose), Copy(kind + "-meta-b", metadata, loose)], true);
            Check(kind + " identical PNG pixels at raw-TGA size", [Copy(kind + "-png-a", original, loose), Copy(kind + "-png-b", padded, loose)], true);
            string tgaPath = "ModelTextures/CopyCheck/Shared.tga";
            Check(kind + " PNG payload in TGA reference", [Copy(kind + "-png-tga-a", original, loose, tgaPath), Copy(kind + "-png-tga-b", padded, loose, tgaPath)], true, tgaPath);
            var invalidPng = Copy(kind + "-invalid-png", original[..8].Concat(new byte[56]).ToArray(), loose);
            Expect(kind + " recognized PNG decode failure cannot become raw TGA", Resolver(Root([invalidPng]))(invalidPng.OutputRelativePath), null);
            foreach ((string variant, byte[] data) in new[] { ("RGB difference", other), ("alpha difference", transparent), ("last-row RGB difference", lastColor), ("last-row alpha difference", lastAlpha), ("dimension difference", dimensions), ("invalid copy", Array.Empty<byte>()) })
            {
                ExplorerItem a = Copy(kind + "-" + variant + "-a", original, loose);
                ExplorerItem b = Copy(kind + "-" + variant + "-b", data, loose);
                Check(kind + " " + variant + " forward", [a, b], false);
                Check(kind + " " + variant + " reverse", [b, a], false);
            }
            var differentPath = Copy(kind + "-different-path", original, loose, "ModelTextures/Other/Shared.png");
            Check(kind + " same basename, different logical paths", [Copy(kind + "-path-a", original, loose), differentPath], false, "Shared.png");

            ExplorerItem first = Copy(kind + "-qualified-a", original, loose);
            ExplorerItem second = Copy(kind + "-qualified-b", other, loose);
            var root = Root([first, second]);
            var resolve = Resolver(root);
            Expect(kind + " conflict before explicit source", resolve(Logical), null);
            Expect(kind + " explicit first source", resolve(first.OutputRelativePath), PixelHash(original));
            Expect(kind + " explicit second source", resolve(second.OutputRelativePath), PixelHash(other));
            if (loose)
            {
                string model = Path.Combine(Path.GetDirectoryName(first.SourcePath)!, "../../Models/Check/Model.ltb");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(model))!);
                File.WriteAllBytes(model, []);
                var modelItem = new ExplorerItem { Name = "Model.ltb", Kind = ExplorerItemKind.LocalFile, SourcePath = Path.GetFullPath(model), OutputRelativePath = "Models/Check/Model.ltb" };
                var primary = (Func<string, ImageSource?>)Loader.GetMethod("CreateResolver")!.Invoke(null, [modelItem])!;
                if (primary(Logical) is null) throw new Exception("Local fallback fixture must resolve on its own");
                var combined = (Func<string, ImageSource?>)Combined.Invoke(null, [modelItem, GlobalState.Invoke(null, [root])])!;
                Expect(kind + " combined resolver cannot bypass conflict", combined(Logical), null);
                var unrelated = Copy(kind + "-unrelated", original, true, "ModelTextures/Other/Unrelated.png");
                var outside = (Func<string, ImageSource?>)Combined.Invoke(null, [modelItem, GlobalState.Invoke(null, [Root([unrelated])])])!;
                Expect(kind + " local fallback when global path absent", outside(Logical), PixelHash(original));
            }
            else
            {
                var primary = (Func<string, ImageSource?>)Loader.GetMethod("CreateResolver")!.Invoke(null, [first])!;
                if (primary(Logical) is null) throw new Exception("REZ fallback fixture must resolve on its own");
                var combined = (Func<string, ImageSource?>)Combined.Invoke(null, [first, GlobalState.Invoke(null, [root])])!;
                Expect(kind + " combined resolver cannot bypass conflict", combined(Logical), null);
            }
        }

        ExplorerItem staleA = Copy("stale-a", original, false), staleB = Copy("stale-b", metadata, false);
        staleA.ArchiveFile = WithMd5(staleA.ArchiveFile!, new string('0', 32));
        staleB.ArchiveFile = WithMd5(staleB.ArchiveFile!, new string('1', 32));
        Check("stale index MD5, equal actual pixels", [staleA, staleB], true);
        ExplorerItem forgedA = Copy("forged-a", original, false), forgedB = Copy("forged-b", other, false);
        forgedB.ArchiveFile = WithMd5(forgedB.ArchiveFile!, forgedA.ArchiveFile!.Md5);
        Check("equal index MD5, different actual pixels", [forgedA, forgedB], false);
        var previewRoot = Root([forgedA, forgedB]);
        var resolvePreview = Resolver(previewRoot);
        var copies = (IReadOnlyList<ExplorerItem>)Loader.GetMethod("PreviewCopies", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [previewRoot, Logical])!;
        if (copies.Count != 2) throw new Exception("Missing physical preview choices");
        Expect("first explicit preview copy", resolvePreview(copies[0].OutputRelativePath), PixelHash(original));
        Expect("second explicit preview copy", resolvePreview(copies[1].OutputRelativePath), PixelHash(other));
        Expect("preview selection does not resolve export conflict", resolvePreview(Logical), null);
        CheckPreviewCandidates();

        ExplorerItem conflictA = Copy("alternate-a", original, false), conflictB = Copy("alternate-b", other, false);
        var alternate = Copy("alternate-format", original, false, "ModelTextures/CopyCheck/Shared.bmp");
        Expect("conflicting declared extension cannot fall through", Resolver(Root([conflictA, conflictB, alternate]))(Logical), null);
        var invalid = Copy("invalid-exact", [], true);
        var invalidRoot = Root([invalid, Copy("valid-other", original, true)]);
        Expect("invalid physical source cannot fall through", Resolver(invalidRoot)(invalid.OutputRelativePath), null);
        CheckDatIndex();
        if (resourceRoot is not null) RealDtxCases(resourceRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllLines(output, Results, new UTF8Encoding(false));
        Console.WriteLine($"PASS {Results.Count - 1} texture-copy cases");
    }

    private static void CheckPreviewCandidates()
    {
        var config = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechModelTextureConfigIndex")!;
        var pair = config.GetMethod("IsHandArmTexturePair", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, string, bool>>();
        const string hand = "ModelTextures/PlayerView/FVIEW_HAND_Test_GR.dtx";
        const string arm = "ModelTextures/PlayerView/FVIEW_ARM_Test_GR.dtx";
        if (!pair(hand, arm) || pair(arm, hand) || pair(hand, "ModelTextures/PlayerView/PV-Test.dtx"))
            throw new Exception("Unexpected independent hand and arm group");
        Results.Add("Independent hand and arm texture group\tordered pair\tordered pair\tpassed");
        var limb = config.GetMethod("IsViewLimb", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, int, bool>>();
        if (!limb("Fview-hand2", 0) || !limb("Fview-am2", 1) || limb("Fview-hand2", 1) ||
            limb("TotalKillCount", 0) || limb("Object02", 1))
            throw new Exception("Unexpected preview limb assignment");
        Results.Add("Named limb mesh and shared counter slot\tisolated\tisolated\tpassed");
        var view = config.GetMethod("ViewTextureCandidate", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, Func<string, bool>, string?>>();
        var addCompanions = config.GetMethod("AddViewCompanions", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Action<string, IReadOnlySet<string>, Dictionary<string, string?>>>();
        var companionPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "ModelTextures/PlayerView/A.dtx", "ModelTextures/PlayerView/B.dtx", "ModelTextures/PlayerView/C.dtx" };
        var companions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string ScriptPair(string first, string second) =>
            $"VVIPSkinWeaponShift_ScriptIndex_1 <- {{\nPViewSkinFileName = \"ModelTextures/PlayerView/{first}.dtx\",\n" +
            $"PViewSkinFileName2 = \"ModelTextures/PlayerView/{second}.dtx\",\n}}";
        const string primaryMap = "ModelTextures/PlayerView/A.dtx";
        addCompanions(ScriptPair("A", "B"), companionPaths, companions);
        addCompanions(ScriptPair("a", "B"), companionPaths, companions);
        if (companions.GetValueOrDefault(primaryMap) != "ModelTextures/PlayerView/B.dtx")
            throw new Exception("Missing declared secondary texture");
        addCompanions(ScriptPair("A", "C"), companionPaths, companions);
        addCompanions(ScriptPair("A", "B"), companionPaths, companions);
        addCompanions(ScriptPair("B", "Missing"), companionPaths, companions);
        if (companions.Values.Any(p => p != null)) throw new Exception("Ambiguous or missing secondary texture");
        Results.Add("Declared secondary materials\tunique pairs only\tunique pairs only\tpassed");
        var baseModel = config.GetMethod("PreviewBasePath", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, string?>>();
        const string variant = "Models/PLAYERVIEW/PV-Test";
        if (baseModel(variant + "_ChangeMode_Winter_WOMAN_GR") != variant + "_Winter_WOMAN_GR" ||
            baseModel(variant + "_CHG") != variant ||
            baseModel(variant + "_ScopeBlue_BL") != null ||
            baseModel(variant + "_Scope_ChangeMode_BL") != null ||
            baseModel(variant + "_Scope/Other_BL") != null ||
            baseModel("Models/Scene/PV-Test_ChangeMode") != null)
            throw new Exception("Unexpected variant model candidate");
        Results.Add("View mode candidate\tkeep skin and faction\tkeep skin and faction\tpassed");
        const string target = "Models/PLAYERVIEW/PV-Test_WOMAN_GR";
        const string shared = "ModelTextures/PLAYERVIEW/PV-Test.dtx";
        if (view(target, _ => true) != "ModelTextures/PLAYERVIEW/PV-Test_WOMAN_GR.dtx" ||
            view(target, path => path == shared) != shared || view(target, _ => false) != null ||
            view("Models/Character/PV-Test", _ => true) != null)
            throw new Exception("Unexpected player-view texture candidate");
        Results.Add("Player-view same-folder texture priority\texact first\texact first\tpassed");
        var sharedView = config.GetMethod("SharedViewTexture", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, Func<string, bool>, string?>>();
        if (sharedView("Models/PLAYERVIEW/Family/PV-Test_WOMAN_GR", p => p == shared) != shared ||
            sharedView("Models/PLAYERVIEW/Folder/Family/PV-Test", p => p == shared) != null ||
            sharedView(target, _ => true) != null)
            throw new Exception("Unexpected shared texture directory");
        Results.Add("Player-view parent lookup\tone level\tone level\tpassed");
        var factory = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechModelMeshTextureResolver")!
            .GetMethod("CreateKnownPreviewResolver", BindingFlags.Static | BindingFlags.NonPublic)!;
        const string tile = "MAP30/AI3_Tower_Elevator/AI3_Tower1F_201.DTX";
        const string ceiling = "Models/AI3HELLTOWER/AI3_Tower_elevator_1F_Ceiling.ltb";
        var known = (Func<string, string, int, IReadOnlyList<string>>)factory.Invoke(null, [new[] { tile }])!;
        if (known("Models/Other/Test.ltb", "AI3_Tower_201", 0).Count != 0 ||
            known(ceiling, "AI3_Tower_201", 1).Count != 0 ||
            !known(ceiling, "AI3_Tower_201", 0).SequenceEqual([tile]))
            throw new Exception("Unexpected scene atlas binding");
        Results.Add("Scene atlas scope\tmodel and slot\tmodel and slot\tpassed");
        var familyFactory = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechModelMeshTextureResolver")!
            .GetMethod("CreateSceneFamilyResolver", BindingFlags.Static | BindingFlags.NonPublic)!;
        const string prefix = "ModelTextures/Scene/Tower";
        const string model = "Models/Scene/Tower";
        Func<string, int[], Dictionary<int, string>> Family(params string[] suffixes) =>
            (Func<string, int[], Dictionary<int, string>>)familyFactory.Invoke(null,
                [suffixes.Select(suffix => prefix + suffix + ".DTX").ToArray()])!;
        if (Family("_00", "_01")(model, [1, 0])[1] != prefix + "_01.DTX" ||
            Family("01", "02")(model, [0, 1])[0] != prefix + "01.DTX" ||
            Family("")(model, [0])[0] != prefix + ".DTX")
            throw new Exception("Wrong scene texture ordinal");
        Results.Add("Mirrored texture folder\tzero and one based\tzero and one based\tpassed");
        if (Family("00", "02")(model, [0, 1]).Count != 0 ||
            Family("_01", "-01")(model, [0]).Count != 0 ||
            Family("_00", "_01")(model, [0]).Count != 0 ||
            Family("_00", "_01")(model, [0, 2]).Count != 0)
            throw new Exception("Ambiguous scene texture family");
        Results.Add("Conflicting and incomplete texture ordinals\tskipped\tskipped\tpassed");
        var parentOf = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechModelTextureConfigIndex")!
            .GetMethod("MotionParent", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, string?>>();
        const string folder = "Models/Character/AI_M-motion/";
        if (parentOf(folder + "AI_M-motion_Bear") != folder + "AI_Bear" ||
            parentOf(folder + "Bear_m-MOTION") != folder + "Bear" ||
            parentOf(folder + "Bear") != null || parentOf(folder + "M-motion") != null ||
            parentOf(folder + "AI_M-motionless") != null)
            throw new Exception("Unexpected motion parent");
        Results.Add("Character motion parent\tfilename only\tfilename only\tpassed");
        var npc = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechModelTextureConfigIndex")!
            .GetMethod("NpcFamily", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, int[], ILookup<int, string>, Func<string, bool>, Dictionary<int, string>>>();
        var merchant = new[] { "bdoy", "face_new", "peddlebox_up", "peddlebox_down" }
            .Select((name, i) => (name, i)).ToLookup(x => Math.Min(x.i, 2), x => x.name);
        if (npc("Shop", [0, 1, 2], merchant, _ => true)[2] != "ShopBox.dtx" ||
            npc("Shop", [0, 1, 2], merchant, p => p != "ShopBox.dtx").Count != 0 ||
            npc("Shop", [0], merchant, _ => true).Count != 0)
            throw new Exception("Unexpected merchant texture set");
        Results.Add("Merchant texture slots\tcomplete sets only\tcomplete sets only\tpassed");
        var split = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechModelTextureConfigIndex")!
            .GetMethod("SplitMotionSlots", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<LithTechModelDocument, LithTechModelDocument?[], Dictionary<string, int>?>>();
        var torso = new LithTechMesh("Body", [new(0,0,0), new(1,0,0), new(0,1,0)], [0,1,2],
            [new(0,0), new(1,0), new(0,1)], TextureSlotIndices: [0], HasAuthoritativeTextureBindings: true);
        var single = config.GetMethod("SingleSlotCandidate", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, Func<string, bool>, string?>>();
        if (single("Models/WEAPONS/QV-Test_M", p => p.EndsWith("QV-Test.dtx")) != "ModelTextures/WEAPONS/QV-Test.dtx" ||
            single("Models/WEAPONS/QV-Test_F", _ => true) != "ModelTextures/WEAPONS/QV-Test_F.dtx" ||
            single("Models/WEAPONS/QV-Test_FX", p => p.EndsWith("QV-Test.dtx")) != null ||
            single("Models/CHARACTER/QV-Test_M", _ => true) != null)
            throw new Exception("Unexpected single-slot variant");
        Results.Add("Weapon variant\texact before shared\texact before shared\tpassed");
        var scope = config.GetMethod("NamedScope", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<IReadOnlyList<LithTechMesh>, Func<string, bool>, string?>>();
        var scopePart = torso with { Name = "Test_Scope", TextureSlotIndices = [3] };
        if (scope([scopePart], _ => true) == null || scope([scopePart], _ => false) != null ||
            scope([scopePart, scopePart with { Name = "Body" }], _ => true) != null ||
            scope([scopePart with { TextureSlotIndices = [3, 4] }], _ => true) != null)
            throw new Exception("Unexpected scope material");
        Results.Add("Scope material\tdedicated slot\tdedicated slot\tpassed");
        var matched = config.GetMethod("MatchedLimbPair", BindingFlags.Static | BindingFlags.NonPublic)!;
        var low = new[] { torso with { Name = "Hand_Low" }, torso with { Name = "arm_low", TextureSlotIndices = [1] } };
        Func<string, bool> both = p => p.Equals(hand, StringComparison.OrdinalIgnoreCase) ||
            p.Equals(arm, StringComparison.OrdinalIgnoreCase);
        const string armPath = "ArmModel/Arm_Test_WOMAN_GR";
        if (matched.Invoke(null, [armPath, low, both]) == null ||
            matched.Invoke(null, [armPath, low, (Func<string, bool>)(p => p.Contains("_HAND_"))]) != null ||
            matched.Invoke(null, [armPath, low.Append(torso).ToArray(), both]) != null)
            throw new Exception("Ambiguous or incomplete arm pair");
        Results.Add("Arm model pair\tboth roles required\tboth roles required\tpassed");
        var diffuse = Loader.GetMethod("RemoveUnusedZeroAlphaChannel", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<BitmapSource, BitmapSource>>();
        BitmapSource Pixel(byte alpha) => BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32,
            null, new byte[] { 12, 34, 56, alpha }, 4);
        var partial = Pixel(128);
        byte[] rgb = new byte[3];
        diffuse(Pixel(0)).CopyPixels(rgb, 3, 0);
        if (!rgb.SequenceEqual(new byte[] { 12, 34, 56 }) || diffuse(partial) != partial)
            throw new Exception("Diffuse alpha handling changed color or partial transparency");
        Results.Add("Diffuse alpha\tzero only\tzero only\tpassed");
        var exactBody = config.GetMethod("ExactViewBody", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, IReadOnlyList<LithTechMesh>, Func<string, bool>, string?>>();
        var surface = torso with { TextureSlotIndices = [2] };
        const string inFolder = "Models/PLAYERVIEW/Group/PV-Test_BL";
        if (exactBody(inFolder, [surface], p => p == shared) != shared ||
            exactBody(inFolder, [surface], _ => true) != "ModelTextures/PLAYERVIEW/Group/PV-Test_BL.dtx" ||
            exactBody(inFolder, [surface with { Name = "Fview-hand2" }], _ => true) != null ||
            exactBody(inFolder, [surface with { TextureSlotIndices = [2, 3] }], _ => true) != null ||
            exactBody(inFolder, [surface with { TextureCoordinates = null }], _ => true) != null ||
            view("Models/PLAYERVIEW/PV_Test_GR", p => p.EndsWith("/PV_Test.dtx")) == null)
            throw new Exception("Unexpected independent view body texture");
        Results.Add("Independent body material\tlocal before shared\tlocal before shared\tpassed");
        var remap = config.GetMethod("RemapViewLimbs", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<IReadOnlyList<LithTechMesh>, IReadOnlySet<int>, Dictionary<string, int>?>>();
        var handMesh = torso with { Name = "Fview-hand2" };
        var armMesh = torso with { Name = "Fview-arm2" };
        var free = new HashSet<int> { 0, 1, 2 };
        var sharedSlots = remap([handMesh, armMesh, torso], free);
        if (sharedSlots?.Count != 2 || sharedSlots["Fview-hand2"] != 0 || sharedSlots["Fview-arm2"] != 1 ||
            remap([handMesh with { TextureSlotIndices = [1] }, armMesh with { TextureSlotIndices = [2] }], free)?.Count != 2 ||
            remap([handMesh, armMesh], new HashSet<int> { 1 }) != null ||
            remap([handMesh, armMesh with { TexturePath = "assigned.dtx" }], free) != null ||
            remap([handMesh, armMesh, armMesh], free) != null ||
            remap([armMesh with { TextureSlotIndices = [1] }], free)?.Count != 1)
            throw new Exception("Unexpected shared or shifted limb slot assignment");
        Results.Add("Shared and shifted arm slots\tnamed limbs only\tnamed limbs only\tpassed");
        var faceMesh = torso with { Name = "Face", TextureSlotIndices = [1] };
        var original = new LithTechModelDocument("NPC", [torso, faceMesh], "", 0, 0);
        var motion = original with { Meshes = [faceMesh with { TextureSlotIndices = [0] }, torso] };
        if (split(motion, [original])?["Face"] != 1 ||
            split(motion, [original, null]) != null ||
            split(motion, [original, original with { Meshes = [torso, faceMesh with { RenderStyleIndex = 2 }] }]) != null ||
            split(motion, [original with { Meshes = [torso, faceMesh with { TextureCoordinates = [new(0,0), new(1,0), new(1,1)] }] }]) != null ||
            split(motion, [original with { Meshes = [torso, faceMesh with { Name = "Body" }] }]) != null)
            throw new Exception("Unsafe motion slot inheritance");
        Results.Add("Merged motion slots\tverified copies only\tverified copies only\tpassed");
        var matchActor = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechModelTextureConfigIndex")!
            .GetMethod("MatchesActorSlot", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<LithTechModelDocument, int, LithTechModelDocument, int, bool>>();
        var instance = torso with { Name = "Body001", TextureSlotIndices = [3] };
        var scene = original with { Meshes = [instance, instance with { Name = "Body002" }] };
        if (!matchActor(original, 0, scene, 3) ||
            matchActor(original, 0, scene with { Meshes = [instance, instance with { Name = "BodyXYZ" }] }, 3) ||
            matchActor(original, 0, scene with { Meshes = [instance, instance with { RenderStyleIndex = 9 }] }, 3) ||
            matchActor(original, 0, scene with { Meshes = [instance, instance with { TextureCoordinates = null }] }, 3))
            throw new Exception("Unexpected cutscene instance match");
        Results.Add("Cutscene instances\tall copies verified\tall copies verified\tpassed");
        var socket = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechModelTextureConfigIndex")!
            .GetMethod("SocketTextureCandidates", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, Func<string, bool>, string[]>>();
        const string accessory = "Models/SocketItem/Back/Bag_F";
        const string basePath = "ModelTextures/SocketItem/Back/Bag";
        if (!socket(accessory, _ => true).SequenceEqual([basePath + "_F.dtx"]) ||
            !socket(accessory, p => p == basePath + ".dtx").SequenceEqual([basePath + ".dtx"]) ||
            socket(accessory, p => p == basePath + "_GR.dtx" || p == basePath + "_BL.dtx").Length != 2 ||
            socket("Models/Other/Bag_F", _ => true).Length != 0)
            throw new Exception("Unexpected socket texture options");
        Results.Add("Socket exact, shared and faction textures\tscoped\tscoped\tpassed");
        var match = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechModelTextureConfigIndex")!
            .GetMethod("MatchEffectTexture", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, int[], Func<string, bool>, string?>>();
        if (match("FX3/LTB/Smoke.ltb", [0], p => p == "FX3/Smoke.dtx") != "FX3/Smoke.dtx" ||
            match("FX_MAP2/Fall.ltb", [0], _ => true) != "FX_MAP2/Fall.dtx" ||
            match("FX/LTB/Test.ltb", [0], _ => true) != null ||
            match("FX/Test.ltb", [0, 1], _ => true) != null ||
            match("Models/Test.ltb", [0], _ => true) != null)
            throw new Exception("Unexpected effect texture fallback");
        Results.Add("FX single-slot fallback and ambiguity\tunique\tunique\tpassed");
        byte[] fields = Encoding.ASCII.GetBytes(string.Join('\0', "Model", "ltb|FX/Test.ltb", "Skin0", "dtx|FX/A.dtx",
            "Skin2", "dtx|FX/B.dtx", "Model", "ltb|FX/Test.ltb", "SpriteSkin1", "spr|FX/Smoke.spr"));
        var payload = new byte[8 + fields.Length];
        BinaryPrimitives.WriteInt32LittleEndian(payload, 2);
        fields.CopyTo(payload, 8);
        var decoder = typeof(ExplorerItem).Assembly.GetType("CFRezManager.CrossFireClientFxFxfDecoder")!;
        object?[] args = [payload, null, null];
        if (!(bool)decoder.GetMethod("TryDecode")!.Invoke(null, args)!) throw new Exception(args[2]?.ToString());
        var catalog = args[1]!;
        var mapping = ((IEnumerable<object>)catalog.GetType().GetProperty("Mappings")!.GetValue(catalog)!).Single();
        var sets = (IReadOnlyList<Dictionary<int, string>>)mapping.GetType().GetProperty("SkinSets")!.GetValue(mapping)!;
        if (sets.Count != 2 || sets[0].Count != 2 || sets[0][0] != "FX/A.dtx" || sets[0][2] != "FX/B.dtx" ||
            sets[1].Count != 1 || sets[1][1] != "FX/Smoke.spr") throw new Exception("FXF skin sets were mixed or renumbered");
        Results.Add("FXF sparse slots and sprite variants\t0,2/1\t0,2/1\tpassed");
    }

    private static RezFileNode WithMd5(RezFileNode file, string md5) => new(file.Name, file.FullPath, file.Extension, file.DataOffset, file.Size, file.Time, file.Id, md5);
    private static void CheckDatIndex()
    {
        ExplorerItem Map(string file) => new()
        {
            Kind = ExplorerItemKind.LocalFile, Name = "Map.dat",
            SourcePath = Path.Combine(FixtureRoot, file), OutputRelativePath = "Worlds/Map.dat"
        };
        var empty = Map("empty.dat");
        var valid = Map("valid.dat");
        var later = Map("later.dat");
        File.WriteAllText(empty.SourcePath, "no references");
        File.WriteAllText(later.SourcePath, "Textures/Later.dtx");
        var create = typeof(ExplorerItem).Assembly.GetType("CFRezManager.LithTechDatTextureReferenceIndex")!
            .GetMethod("CreateResolver")!;
        var resolve = (Func<IEnumerable<string>, IReadOnlyList<string>>)create.Invoke(null, [Root([empty, valid, later])])!;
        if (resolve(["Other"]).Count != 0) throw new Exception("Unexpected DAT match");
        // A nonmatching query must not read or cache the missing file.
        File.WriteAllText(valid.SourcePath, "Textures/A.DTX\0Textures/B.png\0Textures/a.dtx");
        string[] expected = ["Textures/A.DTX", "Textures/B.png"];
        if (!resolve(["Map"]).SequenceEqual(expected)) throw new Exception("DAT duplicate selection or order");
        File.WriteAllText(valid.SourcePath, "Textures/Changed.dtx");
        if (!resolve(["Worlds/Map.dat"]).SequenceEqual(expected)) throw new Exception("DAT alias cache");
        Results.Add("DAT deferred read, duplicate order and alias cache\tA,B\tA,B\tpassed");
    }

    private static ExplorerItem Root(IEnumerable<ExplorerItem> copies)
    {
        var root = new ExplorerItem { Name = "root", Kind = ExplorerItemKind.Directory };
        root.Children.AddRange(copies); return root;
    }
    private static Func<string, ImageSource?> Resolver(ExplorerItem root) => (Func<string, ImageSource?>)Global.Invoke(null, [root])!;
    private static void Check(string name, ExplorerItem[] copies, bool success, string path = Logical)
    {
        ImageSource? result = Resolver(Root(copies))(path);
        string? expected = success ? Hash((BitmapSource)((Func<string, ImageSource?>)Loader.GetMethod("CreateResolver")!.Invoke(null, [copies[0]])!)(path)!) : null;
        Expect(name, result, expected);
    }
    private static void Expect(string name, ImageSource? image, string? expected)
    {
        string? actual = image is BitmapSource bitmap ? Hash(bitmap) : null;
        if (actual != expected) throw new Exception($"{name}: expected {expected ?? "unresolved"}, got {actual ?? "unresolved"}");
        Results.Add(string.Join('\t', name, expected ?? "unresolved", actual ?? "unresolved", "passed"));
    }
    private static ExplorerItem Copy(string name, byte[] data, bool loose, string logical = Logical)
    {
        string folder = Path.Combine(FixtureRoot, name.Replace(' ', '-'));
        string source = Path.Combine(folder, logical.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(source)!); File.WriteAllBytes(source, data);
        if (loose) return new ExplorerItem { Name = Path.GetFileName(source), Kind = ExplorerItemKind.LocalFile, SourcePath = source, OutputRelativePath = name + "/" + logical };
        string archivePath = folder + ".rez";
        RezArchiveWriter.WriteFromDirectory(folder, archivePath);
        var archive = new RezArchiveReader().Read(archivePath);
        RezFileNode file = Files(archive.Root).Single();
        return new ExplorerItem { Name = file.Name, Kind = ExplorerItemKind.RezFile, Archive = archive, ArchiveFile = file, OutputRelativePath = name + "/" + logical };
    }
    private static IEnumerable<RezFileNode> Files(RezDirectoryNode folder) => folder.Children.SelectMany(node => node is RezFileNode file ? new[] { file } : Files((RezDirectoryNode)node));
    private static byte[] Png(byte[] pixels, int width, int height, double dpi)
    {
        var image = BitmapSource.Create(width, height, dpi, dpi, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    private static string PixelHash(byte[] png)
    {
        using var stream = new MemoryStream(png);
        return Hash(BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad));
    }
    private static byte[] PngWithTextChunk(byte[] source, int size)
    {
        if (!source.AsSpan(source.Length - 8, 4).SequenceEqual("IEND"u8)) throw new Exception("PNG lacks final IEND");
        int dataLength = size - source.Length - 12;
        byte[] chunk = new byte[dataLength + 12];
        BinaryPrimitives.WriteInt32BigEndian(chunk, dataLength);
        "tEXt"u8.CopyTo(chunk.AsSpan(4));
        "pad\0"u8.CopyTo(chunk.AsSpan(8));
        chunk.AsSpan(12, dataLength - 4).Fill((byte)'x');
        uint crc = uint.MaxValue;
        foreach (byte value in chunk.AsSpan(4, dataLength + 4))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320u : 0);
        }
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), ~crc);
        return source[..^12].Concat(chunk).Concat(source[^12..]).ToArray();
    }
    private static string Hash(BitmapSource bitmap)
    {
        var normalized = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[normalized.PixelWidth * normalized.PixelHeight * 4];
        normalized.CopyPixels(pixels, normalized.PixelWidth * 4, 0);
        byte[] dimensions = new byte[8]; BinaryPrimitives.WriteInt32LittleEndian(dimensions, normalized.PixelWidth); BinaryPrimitives.WriteInt32LittleEndian(dimensions.AsSpan(4), normalized.PixelHeight);
        return Convert.ToHexString(SHA256.HashData(dimensions.Concat(pixels).ToArray()));
    }
    private static void RealDtxCases(string source)
    {
        string[] paths = ["CFPL_Headset_GR.DTX", "The_Fate_Casual_HAIR_GR.DTX", "The_Fates_Casual_HAT_GR.DTX"];
        string[][] manifest = File.ReadAllLines(Path.Combine(source, "resource-manifest.tsv")).Skip(1).Select(line => line.Split('\t')).ToArray();
        foreach (string path in paths)
        {
            var records = manifest.Where(row => Path.GetFileName(row[1]).Equals(path, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (records.Length != 2) throw new Exception("Expected two original DTX copies: " + path);
            var copies = records.Select(row => new ExplorerItem { Name = path, Kind = ExplorerItemKind.LocalFile, SourcePath = Path.GetFullPath(Path.Combine(source, row[5])), OutputRelativePath = row[5].Replace('\\', '/') }).ToArray();
            Check("original " + path + " forward", copies, false, records[0][1]);
            Check("original " + path + " reverse", copies.Reverse().ToArray(), false, records[0][1]);
            var resolver = Resolver(Root(copies));
            foreach (ExplorerItem item in copies)
            {
                var direct = (Func<string, ImageSource?>)Loader.GetMethod("CreateLocalResolver")!.Invoke(null, [Path.Combine(Path.GetDirectoryName(item.SourcePath)!, "Model.ltb")])!;
                Expect("original " + path + " physical " + item.OutputRelativePath.Split('/')[0], resolver(item.OutputRelativePath), Hash((BitmapSource)direct(item.SourcePath)!));
            }
        }
    }
}
