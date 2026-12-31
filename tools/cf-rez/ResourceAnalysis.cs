using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace CFRezManager;

internal static class ResourceAnalysis
{
    private static CrossFireCftTable Table(byte[] data)
    {
        if (!CrossFireCftTableDecoder.TryDecodeWithDiagnostics(data, out var table, out _, out _, out string? error)
            || table is null)
            throw new InvalidDataException(error ?? "Invalid CFT table.");
        return table;
    }

    private static string? Short(string? text) => text is { Length: > 512 } ? text[..512] + "…" : text;

    internal static object Query(byte[] data, string query, string? column, int offset, int limit)
    {
        if (query is null || query.Length > 512) throw new ArgumentException("Use up to 512 characters of query text.");
        var table = Table(data);
        bool all = string.IsNullOrWhiteSpace(column);
        bool recordId = string.Equals(column, "RecordId", StringComparison.OrdinalIgnoreCase);
        var fields = Enumerable.Range(0, table.Columns.Count)
            .Where(i => all || !recordId && string.Equals(column, table.Columns[i], StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (!all && !recordId && fields.Length == 0)
            throw new ArgumentException("Unknown column. Omit column to list the schema or use RecordId.");

        bool Matches(object? value) => value != null && Convert.ToString(value, CultureInfo.InvariantCulture)!
            .Contains(query, StringComparison.OrdinalIgnoreCase);
        var rows = new List<object>();
        int total = 0, remaining = 65536;
        bool clipped = false;
        for (int i = 0; i < table.Rows.Count; i++)
        {
            var row = table.Rows[i];
            if (query.Length > 0 && !((all || recordId) && Matches(row.RecordId)) &&
                !fields.Any(j => Matches(row.ColumnValues[j]))) continue;
            if (total++ < offset || rows.Count >= limit || remaining <= 0) continue;

            // Preserve column order, including unnamed fields and duplicate column names.
            var values = new object?[row.ColumnValues.Count];
            for (int j = 0; j < values.Length; j++)
            {
                object? value = row.ColumnValues[j];
                if (value is string text)
                {
                    clipped |= text.Length > 512;
                    remaining -= Math.Min(text.Length, 512);
                    value = Short(text);
                }
                else if (value is float f && !float.IsFinite(f)) value = f.ToString(CultureInfo.InvariantCulture);
                values[j] = value;
            }
            rows.Add(new { index = i, row.RecordId, values });
        }
        return new
        {
            table.Columns, table.ColumnTypes, rowCount = table.Rows.Count, total, offset,
            nextOffset = total - offset > rows.Count ? (int?)(offset + rows.Count) : null,
            clipped, rows
        };
    }

    private static readonly ConditionalWeakTable<ResourceIndex, ILookup<string, int>> Paths = new();
    private static readonly Regex Tokens = new(""" "[^"\r\n]*" | [^\s"(),;=]+ """,
        RegexOptions.IgnorePatternWhitespace | RegexOptions.NonBacktracking);
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ltb", ".lta", ".ltc", ".dtx", ".dds", ".tga", ".bmp", ".png", ".jpg", ".jpeg",
        ".bin", ".spr", ".dat", ".lto", ".cft", ".cfg", ".fxf", ".wav", ".ogg", ".mp3", ".bank"
    };

    internal static object Dependencies(ResourceIndex index, ResourceEntry entry, byte[] data, int offset, int limit)
    {
        LithTechModelDocument? model = null;
        CrossFireCftTable? table = null;
        string? text = null;
        switch (Path.GetExtension(entry.Path).ToLowerInvariant())
        {
            case ".ltb":
                model = ModelTools.Decode(entry.Path, data);
                break;
            case ".cft":
                table = Table(data);
                break;
            case ".lta":
            case ".ltc":
                if (!CrossFireLtcDecoder.TryDecodeNativeText(data, out var doc, out var error) || doc == null)
                    throw new InvalidDataException(error ?? "Unsupported text resource.");
                text = doc.Text;
                if (text.Contains("(shape", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("(lt-model", StringComparison.OrdinalIgnoreCase))
                    LithTechModelDecoder.TryParseLtaText(text, Path.GetFileNameWithoutExtension(entry.Path),
                        doc.StorageDescription, data.Length, doc.DecodedByteCount, out model, out _);
                break;
            default:
                throw new ArgumentException("Choose an LTB, LTA, LTC or CFT resource.");
        }

        var items = new List<object>();
        int total = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var match = model == null ? null : ModelTools.CreateMatcher(model, entry.Path, index.Paths);
        void Add(string kind, string? reference, string source, int? meshIndex = null)
        {
            string path = LithTechResourceHeuristics.NormalizeResourcePath(reference).Replace("//", "/");
            if (path.Length > 0 && !seen.Add(path) && meshIndex == null) return;
            if (total++ < offset || items.Count >= limit) return;

            IReadOnlyDictionary<int, string> matches;
            if (meshIndex is int mesh) matches = match!(mesh);
            else if (kind == "childModel" && path.EndsWith(".ltb", StringComparison.OrdinalIgnoreCase))
                matches = MotionLibraries.Candidates(index, entry, path).ToDictionary(e => e.Id,
                    e => e.Path.Equals(path, StringComparison.OrdinalIgnoreCase) ? "reference" : "declaredSuffix");
            else
            {
                var byPath = Paths.GetValue(index, static root => root.Entries.ToLookup(
                    e => e.Path, e => e.Id, StringComparer.OrdinalIgnoreCase));
                matches = byPath[path].ToDictionary(id => id, _ => "reference");
            }
            items.Add(new
            {
                kind, source, meshIndex, reference = Short(path),
                status = matches.Count switch
                {
                    0 => "unresolved", 1 => matches.First().Value == "reference" ? "exact" : "candidate",
                    _ => "ambiguous"
                },
                candidateCount = matches.Count,
                candidates = matches.Take(8).Select(m => new { id = m.Key, path = Short(index.Paths[m.Key]), match = m.Value })
            });
        }

        if (model != null)
        {
            for (int i = 0; i < model.Meshes.Count; i++)
                Add("texture", model.Meshes[i].TexturePath, Short(model.Meshes[i].Name)!, i);
            foreach (string child in model.NativeChildModels) Add("childModel", child, "LTB");
        }

        // In text and table fields, collect explicit path tokens only. Never open paths from the resource.
        const int maxReferences = 16384;
        bool truncated = false;
        void Scan(string value, string source)
        {
            if (!value.Contains('.')) return;
            // A single CFT cell can contain an unquoted filename with spaces.
            if (table != null && value.Length <= 1024 && value.AsSpan().IndexOfAny("\"(),;=\r\n") < 0 &&
                Extensions.Contains(Path.GetExtension(value.Trim())))
            {
                if (seen.Count >= maxReferences) { truncated = true; return; }
                Add("path", value, source);
                return;
            }
            foreach (var token in Tokens.EnumerateMatches(value))
            {
                if (token.Length > 1024) continue;
                var path = value.AsSpan(token.Index, token.Length).Trim('"').Trim('\'');
                if (!path.Contains('.') || !Extensions.Contains(Path.GetExtension(path).ToString())) continue;
                if (seen.Count >= maxReferences) { truncated = true; return; }
                Add("path", path.ToString(), source);
            }
        }
        if (text != null) Scan(text, "text");
        if (table != null)
            for (int i = 0; i < table.Rows.Count && !truncated; i++)
            {
                var row = table.Rows[i];
                for (int j = 0; j < row.ColumnValues.Count && !truncated; j++)
                    if (row.ColumnValues[j] is string value && value.Contains('.'))
                        Scan(value, $"row:{i} recordId:{row.RecordId} column:{j} {table.Columns[j]}");
            }
        return new
        {
            entry.Path, total, offset, nextOffset = total - offset > items.Count ? (int?)(offset + items.Count) : null,
            truncated, items
        };
    }
}
