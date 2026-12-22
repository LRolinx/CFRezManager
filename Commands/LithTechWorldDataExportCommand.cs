using System.Buffers.Binary;
using System.IO;
using System.Windows.Media.Imaging;

namespace CFRezManager;

internal static class LithTechWorldDataExportCommand
{
    public static bool IsInvocation(string[] args) =>
        args.Contains("--export-world-data", StringComparer.OrdinalIgnoreCase) ||
        args.Contains("--export-world-texture", StringComparer.OrdinalIgnoreCase);

    public static int Run(string[] args)
    {
        try
        {
            string Option(string name)
            {
                int index = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (index < 0 || index + 1 >= args.Length || args[index + 1].StartsWith("--"))
                    throw new ArgumentException($"Missing {name}.");
                return args[index + 1];
            }

            string archivePath = Path.GetFullPath(Option("--archive"));
            string resource = Option("--resource").Replace('\\', '/').Trim('/');
            string output = Path.GetFullPath(Option("--output"));
            var archive = new RezArchiveReader().Read(archivePath);
            IEnumerable<RezFileNode> Files(RezDirectoryNode directory) => directory.Children.SelectMany(node => node switch
            {
                RezFileNode file => new[] { file },
                RezDirectoryNode child => Files(child),
                _ => Enumerable.Empty<RezFileNode>()
            });
            var matches = Files(archive.Root).Where(f => f.FullPath.Equals(resource, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) throw new InvalidDataException($"Expected one resource '{resource}', found {matches.Length}.");
            using var source = RezArchiveReader.OpenFileRead(archive, matches[0]);
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            if (args.Contains("--export-world-texture", StringComparer.OrdinalIgnoreCase))
            {
                var image = DtxThumbnailDecoder.TryDecodeOriginal(buffer.ToArray()) as BitmapSource
                    ?? throw new InvalidDataException("DTX decoding failed.");
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var png = File.Create(output);
                encoder.Save(png);
                Console.WriteLine($"{resource} -> {output}");
                return 0;
            }
            byte[] data = LzmaAloneDecoder.TryPrepareData(buffer.ToArray(), 512L * 1024 * 1024)
                ?? throw new InvalidDataException("World data decompression failed.");
            if (data.Length < 60 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 85 ||
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(24)) >= data.Length)
                throw new InvalidDataException("Expected a LithTech v85 world DAT.");
            File.WriteAllBytes(output, data);
            Console.WriteLine($"{resource}: {data.Length} bytes -> {output}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
