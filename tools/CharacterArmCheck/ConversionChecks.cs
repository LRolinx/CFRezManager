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
}
