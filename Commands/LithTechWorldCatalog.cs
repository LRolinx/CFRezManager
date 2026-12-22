using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CFRezManager;

internal static class LithTechWorldCatalog
{
    private sealed record Row(string Id, string Archive, string Resource, string Hash, int Spawns);

    public static int Extract(string directory, string output)
    {
        string destination = Path.GetFullPath(output);
        Directory.CreateDirectory(destination);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reader = new RezArchiveReader();
        static IEnumerable<RezFileNode> Files(RezDirectoryNode dir) => dir.Children.SelectMany(n => n switch
        {
            RezFileNode f => new[] { f },
            RezDirectoryNode d => Files(d),
            _ => Enumerable.Empty<RezFileNode>()
        });
        foreach (string path in Directory.EnumerateFiles(Path.GetFullPath(directory))
                     .Where(p => p.EndsWith(".rez", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var archive = reader.Read(path);
            foreach (var file in Files(archive.Root).Where(f =>
                         f.Extension.Equals("dat", StringComparison.OrdinalIgnoreCase) && f.Size >= 60))
            {
                using var source = RezArchiveReader.OpenFileRead(archive, file);
                using var buffer = new MemoryStream();
                source.CopyTo(buffer);
                byte[]? data = LzmaAloneDecoder.TryPrepareData(buffer.ToArray(), 512L * 1024 * 1024);
                if (data == null || data.Length < 60 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 85 ||
                    !TryCountSpawns(data, out _)) continue;
                string id = Path.GetFileNameWithoutExtension(file.Name).ToUpperInvariant();
                if (id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') || !seen.Add(id))
                    throw new InvalidDataException("Invalid or duplicate world ID: " + id);
                string target = Path.Combine(destination, id + ".dat");
                if (!File.Exists(target) || !File.ReadAllBytes(target).AsSpan().SequenceEqual(data))
                    File.WriteAllBytes(target, data);
            }
        }
        Console.WriteLine($"Extracted {seen.Count} worlds to {destination}.");
        return 0;
    }

    public static int Export(string directory, string output)
    {
        var rows = new List<Row>();
        var reader = new RezArchiveReader();
        int candidates = 0, invalid = 0;
        static IEnumerable<RezFileNode> Files(RezDirectoryNode dir) => dir.Children.SelectMany(n => n switch
        {
            RezFileNode f => new[] { f },
            RezDirectoryNode d => Files(d),
            _ => Enumerable.Empty<RezFileNode>()
        });

        foreach (string path in Directory.EnumerateFiles(Path.GetFullPath(directory))
                     .Where(p => p.EndsWith(".rez", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var archive = reader.Read(path);
            foreach (var file in Files(archive.Root).Where(f =>
                         f.Extension.Equals("dat", StringComparison.OrdinalIgnoreCase) && f.Size >= 60))
            {
                candidates++;
                using var source = RezArchiveReader.OpenFileRead(archive, file);
                using var buffer = new MemoryStream();
                source.CopyTo(buffer);
                byte[]? data = LzmaAloneDecoder.TryPrepareData(buffer.ToArray(), 512L * 1024 * 1024);
                if (data == null || data.Length < 60 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 85)
                    continue;
                if (!TryCountSpawns(data, out int spawns)) { invalid++; continue; }
                rows.Add(new Row(Path.GetFileNameWithoutExtension(file.Name).ToUpperInvariant(),
                    Path.GetFileName(path), file.FullPath, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), spawns));
            }
        }
        static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var lines = new List<string> { "map_id,archive,resource,world_version,world_sha256,spawn_count" };
        foreach (var row in rows.OrderBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(r => r.Archive, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(r => r.Resource, StringComparer.OrdinalIgnoreCase))
            lines.Add(string.Join(",", Csv(row.Id), Csv(row.Archive), Csv(row.Resource), "85", Csv(row.Hash), row.Spawns.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        string destination = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllLines(destination, lines, new UTF8Encoding(true));
        Console.WriteLine($"Cataloged {rows.Count} v85 worlds from {candidates} DAT files; {invalid} invalid world headers or object tables.");
        return 0;
    }

    private static bool TryCountSpawns(byte[] data, out int spawns)
    {
        spawns = 0;
        uint objects = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        uint render = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(24));
        if (objects < 60 || objects > data.Length - 4 || render < 60 || render >= data.Length) return false;
        try
        {
            using var r = new BinaryReader(new MemoryStream(data), Encoding.ASCII);
            string Str()
            {
                int n = r.ReadUInt16();
                byte[] bytes = r.ReadBytes(n);
                if (bytes.Length != n) throw new EndOfStreamException();
                return Encoding.ASCII.GetString(bytes).TrimEnd('\0');
            }
            r.BaseStream.Position = objects;
            uint count = r.ReadUInt32();
            if (count > 1_000_000) return false;
            for (uint i = 0; i < count; i++)
            {
                int length = r.ReadUInt16();
                long end = r.BaseStream.Position + length;
                if (end > data.Length) return false;
                string type = Str();
                uint props = r.ReadUInt32();
                if (props > 65535) return false;
                for (uint j = 0; j < props; j++)
                {
                    Str(); r.ReadByte(); r.ReadUInt32();
                    int size = r.ReadUInt16();
                    r.BaseStream.Position += size;
                    if (r.BaseStream.Position > end) return false;
                }
                if (r.BaseStream.Position != end) return false;
                if (type == "GameStartPoint") spawns++;
            }
            return true;
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
