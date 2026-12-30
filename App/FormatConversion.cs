using System.IO;

namespace CFRezManager;

internal sealed record ConversionSource(string Id, string RelativePath, Func<byte[]> Read)
{
    public const int MaxBytes = 128 * 1024 * 1024;
    public string Extension => ResourceExportOptions.NormalizeExtension(Path.GetExtension(RelativePath));

    public static IEnumerable<ConversionSource> FromPaths(IEnumerable<string> paths, CancellationToken token)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true
        };
        foreach (string input in paths)
        {
            string root = Path.GetFullPath(input);
            bool directory = Directory.Exists(root);
            IEnumerable<string> files = directory ? Directory.EnumerateFiles(root, "*", options) : [root];
            foreach (string file in files)
            {
                token.ThrowIfCancellationRequested();
                if (!FormatConversion.Supports(Path.GetExtension(file))) continue;
                string relative = directory ? Path.GetRelativePath(root, file) : Path.GetFileName(file);
                yield return new(file, relative, () =>
                {
                    using var stream = File.OpenRead(file);
                    if (stream.Length > MaxBytes)
                        throw new InvalidDataException(LocalizedText.Format("PreviewFileTooLarge", file));
                    var data = new byte[stream.Length];
                    stream.ReadExactly(data);
                    return data;
                });
            }
        }
    }
}

internal sealed record FormatConversion(string From, string To)
{
    public static readonly FormatConversion[] Formats =
    [
        new("ltc", "csv"), new("csv", "ltc"), new("ltb", "lta"),
        new("ltc", "lta"), new("lta", "ltc"), new("lta", "ltb"), new("cft", "xlsx"),
        new("dtx", "png"), new("dds", "png"), new("tga", "png"), new("bin", "png")
    ];

    public static bool Supports(string extension)
    {
        string normalized = ResourceExportOptions.NormalizeExtension(extension);
        return Formats.Any(f => f.From == normalized);
    }

    public override string ToString() => $"{From.ToUpperInvariant()} → {To.ToUpperInvariant()}";

    public string Run(ConversionSource source, string folder, LtcStorage storage, bool keepFolders)
    {
        if (From != source.Extension) throw new InvalidDataException("Incompatible source format.");
        string relative = keepFolders ? source.RelativePath : Path.GetFileName(source.RelativePath);
        string path = Path.GetFullPath(Path.ChangeExtension(relative, To), folder);
        string prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        if (Path.IsPathRooted(relative) || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid output path.");

        byte[] data = source.Read();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        FileStream stream = CreateOutput(path);
        try
        {
            using var outputFile = stream;
            if (From == "cft")
            {
                if (!CrossFireCftTableDecoder.TryDecodeWithDiagnostics(data, out var table, out _, out _, out string? error) || table is null)
                    throw new InvalidDataException(error ?? "Invalid CFT.");
                CftSpreadsheetExporter.WriteWorkbook(table, outputFile);
            }
            else
            {
                byte[] output = From switch
                {
                    "ltc" => LtcTextConverter.Decode(data, To == "csv"),
                    "lta" when To == "ltb" => LithTechLtbWriter.Convert(data, Path.GetFileName(source.RelativePath)),
                    "csv" or "lta" => LtcTextConverter.Encode(data, From == "csv", storage),
                    "ltb" => LithTechLtaWriter.Convert(data, Path.GetFileName(source.RelativePath)),
                    _ => DecodedImageExporter.TryEncodePng(data, From) ?? throw new InvalidDataException("Invalid image.")
                };
                outputFile.Write(output);
            }
            return stream.Name;
        }
        catch
        {
            File.Delete(stream.Name);
            throw;
        }
    }

    private static FileStream CreateOutput(string path)
    {
        string candidate = path;
        for (int i = 2; ; i++)
        {
            try { return new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException) when (File.Exists(candidate))
            {
                candidate = Path.Combine(Path.GetDirectoryName(path)!,
                    $"{Path.GetFileNameWithoutExtension(path)} ({i}){Path.GetExtension(path)}");
            }
        }
    }
}
