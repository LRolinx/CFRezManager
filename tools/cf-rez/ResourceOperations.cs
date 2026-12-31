using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CFRezManager;

internal sealed partial class ResourceTools
{
    private ResourceComparison? comparison;

    [McpServerTool(Name = "resource_preview", ReadOnly = true, OpenWorld = false)]
    [Description("Return an inline PNG of an image or model with optional textures. Size 64-1024 px, yaw and pitch in degrees. Does not write files.")]
    public CallToolResult Preview(string snapshot, int id, int size = 512, double yaw = -25, double pitch = 25,
        bool textures = true) =>
        Run(() =>
        {
            var entry = Lookup(snapshot, id);
            if (size is < 64 or > 1024 || !double.IsFinite(yaw) || !double.IsFinite(pitch))
                throw new ArgumentException("Use size 64-1024 and finite angles in degrees.");
            var (png, bindings) = PreviewTools.Render(index!, entry, index!.Read(id, ModelLimit), size, yaw, pitch, textures);
            var info = new
            {
                entry.Path, mimeType = "image/png", bytes = png.Length, textureBindings = bindings.Take(20),
                width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)),
                height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20))
            };
            return Result(info, false, png);
        });

    [McpServerTool(Name = "table_query", ReadOnly = true, OpenWorld = false)]
    [Description("Read a CFT table. Filter rows by optional case-insensitive text and optionally restrict to one column. Limit 1-100.")]
    public CallToolResult Query(string snapshot, int id, string query = "", string? column = null, int offset = 0, int limit = 20) =>
        Run(() =>
        {
            ValidatePage(offset, limit);
            var entry = Lookup(snapshot, id);
            if (!entry.Path.EndsWith(".cft", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Select a CFT table.");
            if (query is null || query.Length > 512 || column?.Length > 512)
                throw new ArgumentException("Use at most 512 characters per filter.");
            return ResourceAnalysis.Query(index!.Read(id, ModelLimit), query, column, offset, limit);
        });

    [McpServerTool(Name = "resource_dependencies", ReadOnly = true, OpenWorld = false)]
    [Description("List direct model, texture and table references in LTB/LTA/LTC/CFT. Follow candidate ids in the current snapshot. Limit 1-100.")]
    public CallToolResult Dependencies(string snapshot, int id, int offset = 0, int limit = 20) =>
        Run(() =>
        {
            ValidatePage(offset, limit);
            var entry = Lookup(snapshot, id);
            return ResourceAnalysis.Dependencies(index!, entry, index!.Read(id, ModelLimit), offset, limit);
        });

    [McpServerTool(Name = "resource_compare", ReadOnly = true, OpenWorld = false)]
    [Description("Compare two current files by content with id and otherId. Omit both to compare against CFREZ_BASELINE by logical path. Optional path substring query, status: differences, all, added, removed, changed, moved, unchanged or unknown. Limit 1-100.")]
    public CallToolResult Compare(string snapshot, int? id = null, int? otherId = null,
        string query = "", string status = "differences", int offset = 0, int limit = 20) => Run(() =>
    {
        ValidatePage(offset, limit);
        if (index is null || snapshot != this.snapshot)
            throw new ArgumentException("Run rez_search or rez_list for a current snapshot.");
        if (id.HasValue || otherId.HasValue)
        {
            if (id == null || otherId == null)
                throw new ArgumentException("Supply both id and otherId or omit both.");
            return ResourceComparison.Pair(index, Lookup(snapshot, id.Value), Lookup(snapshot, otherId.Value));
        }
        if (query is null || query.Length > 512)
            throw new ArgumentException("Use at most 512 characters for query.");
        comparison ??= new ResourceComparison(index, Settings.Baseline());
        return comparison.Page(query.Replace('\\', '/'), status, offset, limit);
    });

    [McpServerTool(Name = "model_export", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Export OBJ/MTL, textures and rig data. Automatically attach compatible declared external animation libraries unless externalMotions=false. Requires CFREZ_EXPORT and confirm=true.")]
    public CallToolResult Export(string snapshot, int id, bool textures = true, bool confirm = false, bool externalMotions = true) =>
        Run(() =>
        {
            var entry = Lookup(snapshot, id);
            if (!confirm) throw new ArgumentException("Set confirm=true to export this model.");
            string root = Settings.ExportDirectory();
            byte[] data = index!.Read(id, ModelLimit);
            string directory = Path.Combine(root, $"model-{id}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            RezArchiveDirectoryCache.RejectLinks(directory);
            try
            {
                return ModelExport.Export(index, entry, data, directory, textures, externalMotions);
            }
            catch
            {
                RezArchiveDirectoryCache.RejectLinks(directory);
                Directory.Delete(directory, recursive: true);
                throw;
            }
        });

    [McpServerTool(Name = "format_convert", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Convert LTC <-> CSV/LTA, LTA <-> LTB, CFT -> XLSX, DTX/DDS/TGA/BIN -> PNG. Specify target extension and optional LTC storage auto/crossfire/standard. Requires CFREZ_EXPORT and confirm=true.")]
    public CallToolResult ConvertFormat(string snapshot, int id, string target, string storage = "auto", bool confirm = false) =>
        Run(() =>
        {
            var entry = Lookup(snapshot, id);
            if (!confirm) throw new ArgumentException("Set confirm=true to convert this resource.");
            string directory = Settings.ExportDirectory();
            var source = new ConversionSource(entry.Path, $"{snapshot}-{id}-{Path.GetFileName(entry.Path)}",
                () => index!.Read(id, ConversionSource.MaxBytes));
            string? extension = target?.Trim().TrimStart('.').ToLowerInvariant();
            var format = FormatConversion.Formats.SingleOrDefault(f => f.From == source.Extension && f.To == extension)
                ?? throw new ArgumentException("Unsupported input and target combination.");
            var mode = storage?.ToLowerInvariant() switch
            {
                "auto" => LtcStorage.Auto,
                "crossfire" when extension == "ltc" => LtcStorage.CrossFire,
                "standard" when extension == "ltc" => LtcStorage.Standard,
                _ => throw new ArgumentException("Use auto, or for LTC output select crossfire or standard.")
            };
            string output = format.Run(source, directory, mode, keepFolders: false);
            return new { output, size = new FileInfo(output).Length, format.From, format.To };
        });
}
