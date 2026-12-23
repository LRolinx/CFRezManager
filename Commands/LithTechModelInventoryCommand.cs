using System.IO;
using System.Text;

namespace CFRezManager;

internal static class LithTechModelInventoryCommand
{
    internal static int Run(string sourceRoot, string output, bool textures = false)
    {
        try
        {
            string root = Path.GetFullPath(sourceRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            string temporary = output + ".tmp";
            using (var writer = new StreamWriter(temporary, false, new UTF8Encoding(false)))
            {
                writer.WriteLine("model\tphysical\tsize\tmd5");
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                var reader = new RezArchiveReader();
                string[] prefixes = textures ? ["ModelTextures/"] : ["Models/Character/", "Models/PlayerView/", "Models/SocketItem/", "Models/Weapons/", "UCC/ModelAssets/"];
                foreach (string path in Directory.EnumerateFiles(root, "*.rez", options).Order(StringComparer.OrdinalIgnoreCase))
                {
                    if (!RezArchiveReader.IsRezArchive(path)) continue;
                    var archive = reader.Read(path);
                    string archivePath = Path.ChangeExtension(Path.GetRelativePath(root, path), null)!.Replace('\\', '/');
                    var nodes = new Stack<RezNode>(); nodes.Push(archive.Root);
                    while (nodes.TryPop(out var node))
                    {
                        if (node is RezDirectoryNode directory)
                            foreach (var child in directory.Children) nodes.Push(child);
                        if (node is not RezFileNode file ||
                            !(textures ? file.Extension.Equals("dtx", StringComparison.OrdinalIgnoreCase) :
                              file.Extension.Equals("ltb", StringComparison.OrdinalIgnoreCase) ||
                              file.Extension.Equals("ltc", StringComparison.OrdinalIgnoreCase) ||
                              file.Extension.Equals("lta", StringComparison.OrdinalIgnoreCase)) ||
                            !prefixes.Any(p => file.FullPath.StartsWith(p, StringComparison.OrdinalIgnoreCase))) continue;
                        writer.WriteLine($"{file.FullPath}\t{archivePath}/{file.FullPath}\t{file.Size}\t{file.Md5}");
                    }
                }
            }
            File.Move(temporary, output, true);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}
