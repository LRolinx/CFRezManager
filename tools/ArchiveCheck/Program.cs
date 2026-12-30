using System.IO;
using System.Reflection;
using CFRezManager;

const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;
int passed = 0;
void Check(bool value, string name)
{
    if (!value) throw new InvalidDataException(name);
    Console.WriteLine($"PASS {name}");
    passed++;
}

object Browser(string method, params object[] args) =>
    typeof(MainWindow).GetMethod(method, Hidden)!.Invoke(null, args)!;

ExplorerItem Scan(string directory) => (ExplorerItem)Browser("BuildDirectoryTree", directory);
List<ExplorerItem> Index(ExplorerItem tree) => (List<ExplorerItem>)Browser("BuildSearchIndex", tree);

(List<ExplorerItem> Items, int Total) Search(List<ExplorerItem> index, string query,
    string filter = "All", CancellationToken token = default)
{
    var kind = Enum.Parse(typeof(MainWindow).GetNestedType("ContentFilter", BindingFlags.NonPublic)!, filter);
    return ((List<ExplorerItem>, int))Browser("FindMatches", index, query, kind, token);
}

var root = Directory.CreateTempSubdirectory("CFRez-ArchiveCheck-");
try
{
    string source = root.CreateSubdirectory("source").FullName;
    string folder = root.CreateSubdirectory("browser").FullName;
    string path = Path.Combine(folder, "Bundle.rez");
    string nested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
    var payload = new byte[300_011];
    new Random(7).NextBytes(payload);
    File.WriteAllBytes(Path.Combine(nested, "Probe.bin"), payload);
    File.WriteAllBytes(Path.Combine(source, "Empty.dat"), []);
    File.WriteAllText(Path.Combine(source, "Probe.txt"), "sample");

    File.WriteAllBytes(path, [0]);
    Check(Scan(folder).Children.Count == 0, "ignore short data files");
    RezArchiveWriter.WriteFromDirectory(source, path);
    var tree = Scan(folder);
    Check(tree.Children.Count == 1, "recognize replacement archive on rescan");
    var reader = new RezArchiveReader();
    var archive = reader.Read(path);
    Check(archive.FileCount == 3 && archive.DirectoryCount == 1, "archive counts");
    var cached = reader.Read(path);
    Check(cached.FileCount == 3 && cached.DirectoryCount == 1, "reopen archive");
    var files = Index(tree).Where(item => item.Kind == ExplorerItemKind.RezFile).ToList();
    Check(files.Count == 3, "index nested files");
    foreach (var item in files)
    {
        var file = item.ArchiveFile!;
        string output = Path.Combine(root.FullName, "out", file.FullPath);
        RezArchiveReader.ExtractFile(item.Archive!, file, output);
        Check(File.ReadAllBytes(output).SequenceEqual(File.ReadAllBytes(Path.Combine(source, file.FullPath))),
            $"round trip {file.Name}");
        using var limited = RezArchiveReader.OpenFileRead(item.Archive!, file);
        limited.Seek(0, SeekOrigin.End);
        Check(limited.Position == file.Size && limited.ReadByte() == -1, $"bounded stream {file.Name}");
    }

    string locked = Path.Combine(folder, "Locked.rez");
    File.Copy(path, locked);
    using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        var index = Index(Scan(folder));
        Check(index.Any(i => i.Name == "Locked" && !i.IsLoaded), "keep unreadable archive visible");
        Check(Search(index, "BUNDLE.rez  probe").Items.Count == 2, "search readable archives by path and name");
        var text = Search(index, "probe", "Text");
        Check(text.Total == 2 && text.Items.Single().Name.Equals("Probe.txt", StringComparison.OrdinalIgnoreCase),
            "count results before type filtering");
        Check(Search(index, "nested probe .TXT").Total == 0, "require all terms");
    }
    Check(Search(Index(Scan(folder)), "probe").Total == 4, "retry after unlocking");
    var many = Enumerable.Range(0, 140_000).Select(i => files[i % files.Count]).ToList();
    var matches = Search(many, "probe");
    Check(matches.Items.SequenceEqual(many.Where(i => i.Name.StartsWith("Probe", StringComparison.OrdinalIgnoreCase))),
        "preserve search order across partitions");
    try
    {
        Search(many, "probe", token: new CancellationToken(true));
        throw new Exception("Cancelled search returned results");
    }
    catch (TargetInvocationException ex) when (ex.InnerException is OperationCanceledException)
    {
        Check(true, "cancel search");
    }

    File.WriteAllBytes(path, [0]);
    Check(Scan(folder).Children.Single().Name == "Locked", "forget replaced archive");
    try
    {
        using var invalid = RezArchiveReader.OpenFileRead(archive, files[0].ArchiveFile!);
        throw new Exception("Accepted a truncated file");
    }
    catch (InvalidDataException)
    {
        Check(true, "reject truncated resource");
    }
    Console.WriteLine($"{passed} archive and search checks passed.");
}
finally
{
    root.Delete(recursive: true);
}
