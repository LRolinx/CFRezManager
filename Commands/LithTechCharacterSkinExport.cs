using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace CFRezManager;

internal static partial class LithTechObjExportCommand
{
    // Export the preview's character skin plans without duplicating model geometry.
    internal static int RunCharacterSkins(string root, string manifest, string output)
    {
        try
        {
            Directory.CreateDirectory(output);
            string textures = Path.Combine(output, "textures");
            Directory.CreateDirectory(textures);
            var session = new BatchSession(root, manifest);
            var resolve = LithTechModelTextureConfigIndex.CreatePreviewSlotResolver(session.Root);
            using var writer = new StreamWriter(Path.Combine(output, "plans.jsonl"), false, new UTF8Encoding(false))
                { AutoFlush = true };
            var saved = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            string? SaveTexture(string reference)
            {
                if (saved.TryGetValue(reference, out var previous)) return previous;
                if (session.Textures?.Resolve(reference) is not BitmapSource bitmap)
                    return saved[reference] = null;
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var data = new MemoryStream();
                encoder.Save(data);
                byte[] bytes = data.ToArray();
                string digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..32];
                string path = Path.Combine(textures, digest + ".png");
                if (!File.Exists(path)) File.WriteAllBytes(path, bytes);
                return saved[reference] = digest;
            }
            int failures = 0, count = 0;
            foreach (string line in File.ReadLines(manifest).Skip(1))
            {
                string[] fields = line.Split('\t');
                if (fields.Length != 3 || fields[0].Length == 0) continue;
                var (id, model, physical) = (fields[0], fields[1], fields[2]);
                try
                {
                    var item = session.Find(physical.Length > 0 ? physical : model).Single();
                    if (!TryLoadModelDocument(item, out var document, out var error, true) || document is null)
                        throw new InvalidDataException(error ?? "Model decoding failed.");
                    int[] slots = document.Meshes.SelectMany(m => m.TextureSlotIndices ?? []).Distinct().Order().ToArray();
                    string logical = item.ArchiveFile?.FullPath.Replace('\\', '/') ?? model;
                    var plan = resolve(logical, slots, document);
                    object[] ConvertSkins(PreviewSkin[] skins) => skins.Select(s => (object)new
                    {
                        s.Label,
                        paths = s.Paths.ToDictionary(p => p.Key, p => new { source = p.Value, texture = SaveTexture(p.Value) })
                    }).ToArray();
                    var record = new
                    {
                        id, model, plan.IsPalette, plan.NamedArmsOnly, plan.VerifiedForearmSlot,
                        basePaths = plan.Base.ToDictionary(p => p.Key, p => new { source = p.Value, texture = SaveTexture(p.Value) }),
                        skins = ConvertSkins(plan.Skins), arms = ConvertSkins(plan.Arms),
                        meshSlots = document.Meshes.Select(m => new { m.Name, slots = m.TextureSlotIndices }).ToArray(),
                        overrides = plan.MeshSlots
                    };
                    writer.WriteLine(JsonSerializer.Serialize(record));
                    count++;
                }
                catch (Exception ex)
                {
                    writer.WriteLine(JsonSerializer.Serialize(new { id, model, error = ex.Message }));
                    failures++;
                }
                if ((count + failures) % 64 == 0)
                {
                    Console.WriteLine($"Character skins: {count} decoded, {failures} failed");
                    session.ClearTextureCaches();
                }
            }
            Console.WriteLine($"Character skins: {count} decoded, {failures} failed");
            return failures == 0 ? 0 : 1;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}
