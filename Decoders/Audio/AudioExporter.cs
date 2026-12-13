using System.IO;

namespace CFRezManager;

internal static class AudioExporter
{
    public static bool TryWrite(byte[] data, string name, string destination, ResourceExportMode mode)
    {
        if (mode == ResourceExportMode.UnwrapAudio)
        {
            byte[]? audio = LzmaAloneDecoder.TryPrepareData(data, AudioPreviewDocumentFactory.MaxAudioPreviewBytes);
            if (audio is null || !AudioMetadataDecoder.TryRead(audio, string.Empty, out _))
            {
                return false;
            }

            File.WriteAllBytes(destination, audio);
            return true;
        }

        if (!FmodBankAudioPreviewDocumentFactory.TryCreateSource(name, data, out var source, out _) ||
            source is null || source.StreamCount == 0)
        {
            return false;
        }

        bool complete = true;
        char[] invalid = Path.GetInvalidFileNameChars();
        var names = source.GetStreamNames();
        for (int index = 0; index < names.Count; index++)
        {
            string label = string.Concat(names[index].Take(100).Select(c =>
                invalid.Contains(c) ? '_' : c));
            string path = Path.Combine(destination, $"{index + 1:D4} - {label}");
            if (!FmodBankAudioPreviewDocumentFactory.TryCreate(source, index, out var track, out _) ||
                track is null)
            {
                complete = false;
                continue;
            }

            try
            {
                Directory.CreateDirectory(destination);
                File.Copy(track.AudioPath, path + Path.GetExtension(track.AudioPath), overwrite: true);
            }
            finally
            {
                foreach (string temporary in track.TemporaryPaths)
                {
                    AudioPreviewDocumentFactory.TryDeleteFile(temporary);
                }
            }
        }

        return complete;
    }
}
