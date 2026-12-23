using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CFRezManager;

internal static partial class LithTechObjExportCommand
{
    internal static int RunCharacterGeometryAudit(string root, string manifest, string output)
    {
        try
        {
            var session = new BatchSession(root, manifest, loadTextures: false);
            using var outputFile = new StreamWriter(output, false, new UTF8Encoding(false));
            foreach (string line in File.ReadLines(manifest).Skip(1))
            {
                var fields = line.Split('\t');
                if (fields.Length != 3) continue;
                var (id, model, physical) = (fields[0], fields[1], fields[2]);
                try
                {
                    if (!model.Replace('\\', '/').StartsWith("Models/Character/", StringComparison.OrdinalIgnoreCase) &&
                        !model.Replace('\\', '/').StartsWith("Models/PlayerView/ArmModel/", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Only character geometry is accepted.");
                    var item = session.Find(physical.Length > 0 ? physical : model).Single();
                    if (!TryLoadModelDocument(item, out var doc, out var error, true) || doc is null)
                        throw new InvalidDataException(error ?? "Decode failed.");
                    string Fingerprint(bool includePositions)
                    {
                        using var bytes = new MemoryStream();
                        using var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true);
                        void Number(double value) => writer.Write(value == 0 ? 0d : value);
                        writer.Write(doc.Meshes.Count);
                        foreach (var mesh in doc.Meshes)
                        {
                            writer.Write(mesh.Vertices.Count);
                            if (includePositions)
                                foreach (var v in mesh.Vertices) { Number(v.X); Number(v.Y); Number(v.Z); }
                            writer.Write(mesh.TriangleIndices.Count);
                            foreach (int i in mesh.TriangleIndices) writer.Write(i);
                            for (int set = 0; set < 4; set++)
                            {
                                writer.Write(mesh.GetTextureCoordinateSourceStreamIndex(set) ?? -1);
                                var uv = mesh.GetTextureCoordinateSet(set);
                                writer.Write(uv?.Count ?? -1);
                                if (uv is not null) foreach (var v in uv) { Number(v.X); Number(v.Y); }
                            }
                            var slots = mesh.TextureSlotIndices;
                            writer.Write(slots?.Count ?? -1);
                            if (slots is not null) foreach (int slot in slots) writer.Write(slot);
                        }
                        writer.Flush();
                        return Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length))))
                            .ToLowerInvariant();
                    }
                    string hash = Fingerprint(true);
                    string topologyHash = Fingerprint(false);
                    outputFile.WriteLine(JsonSerializer.Serialize(new { id, hash, topologyHash,
                        meshes = doc.Meshes.Select(m => new { m.Name, slots = m.TextureSlotIndices }) }));
                }
                catch (Exception ex) { outputFile.WriteLine(JsonSerializer.Serialize(new { id, error = ex.Message })); }
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}
