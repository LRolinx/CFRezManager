using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CFRezManager;

internal static class DecodedImageExporter
{
    public static bool TryWritePng(byte[] data, string extension, string outputPath)
    {
        byte[]? pngData = TryEncodePng(data, extension);
        if (pngData is null) return false;
        string? outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        File.WriteAllBytes(outputPath, pngData);
        return true;
    }

    internal static byte[]? TryEncodePng(byte[] data, string extension)
    {
        BitmapSource? bitmap = TryDecode(data, ResourceExportOptions.NormalizeExtension(extension));
        if (bitmap is null)
        {
            return null;
        }

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? TryDecode(byte[] data, string extension)
    {
        try
        {
            ImageSource? image = extension switch
            {
                "bin" => CrossFireImageBinDecoder.TryDecodePreviewFrames(data, out _)
                    .FirstOrDefault()?.Source,
                "dtx" => DtxThumbnailDecoder.TryDecodeOriginal(data),
                "tga" => TgaThumbnailDecoder.TryDecodePreviewFrames(data)
                    .FirstOrDefault()?.Source,
                "dds" => DdsThumbnailDecoder.TryDecodeOriginal(data),
                _ => null
            };
            return image as BitmapSource;
        }
        catch
        {
            return null;
        }
    }
}
