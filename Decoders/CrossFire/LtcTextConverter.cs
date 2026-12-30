using System.IO;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace CFRezManager;

internal enum LtcStorage { Auto, CrossFire, Standard }

internal static class LtcTextConverter
{
    private const string Header = "Key,Value,Prefix,Separator,Suffix,EOL,Encoding,Storage";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    static LtcTextConverter() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static byte[] Decode(byte[] data, bool csv)
    {
        bool crossFire = CrossFireLtcDecoder.TryUnlockCrossFirePayload(data, out byte[] payload);
        byte[] raw;
        if (crossFire || payload.AsSpan().StartsWith(new byte[4]))
        {
            if (!LithTechLtcNativeDecoder.TryDecode(payload, out raw, out string? error))
                throw new InvalidDataException(error);
        }
        else
        {
            raw = LzmaAloneDecoder.TryPrepareData(data) ?? throw new InvalidDataException(LocalizedText.T("LtcNotRecognized"));
            if (!TextPreviewDecoder.TryDecode(raw, false, out string preview, out _) ||
                preview.IndexOfAny(['(', '[', '=', ',', '\n', '{']) < 0)
                throw new InvalidDataException(LocalizedText.T("LtcNotRecognized"));
        }
        if (!csv) return raw;

        (string text, string encoding) = ReadText(raw);
        if (IsTable(text)) return raw;
        using var stream = new MemoryStream();
        using var writer = new StreamWriter(stream, new UTF8Encoding(true), 4096, leaveOpen: true);
        writer.WriteLine(Header);
        string storage = crossFire ? "CrossFire" : "Standard";
        for (int start = 0; start < text.Length;)
        {
            int count = text.AsSpan(start).IndexOfAny('\r', '\n');
            int end = count < 0 ? text.Length : start + count;
            string eol = end == text.Length ? "EOF" : text[end] == '\n' ? "LF" :
                end + 1 < text.Length && text[end + 1] == '\n' ? "CRLF" : "CR";
            WriteLine(writer, text[start..end], eol, encoding, storage);
            encoding = storage = "";
            start = end + (eol == "CRLF" ? 2 : 1);
            if (stream.Length > ConversionSource.MaxBytes)
                throw new InvalidDataException("CSV exceeds 128 MiB.");
        }
        writer.Flush();
        if (stream.Length > ConversionSource.MaxBytes) throw new InvalidDataException("CSV exceeds 128 MiB.");
        return stream.ToArray();
    }

    public static byte[] Encode(byte[] data, bool csv, LtcStorage storage)
    {
        if (csv)
        {
            (string text, _) = ReadText(data);
            int end = text.AsSpan().IndexOfAny('\r', '\n');
            string first = (end < 0 ? text : text[..end]).Replace("\"", "");
            if (first.StartsWith("Key,Value,Prefix", StringComparison.OrdinalIgnoreCase) ||
                first.EndsWith(",EOL,Encoding,Storage", StringComparison.OrdinalIgnoreCase))
                data = ReadRows(text, ref storage);
            else if (!IsTable(text))
                throw new InvalidDataException("Expected a comma-separated table or LTC CSV.");
        }
        else if (data.Length == 0 || !TextPreviewDecoder.TryDecode(data, false, out _, out _))
            throw new InvalidDataException("Invalid LTA text.");
        return LithTechLtcEncoder.Encode(data, storage != LtcStorage.Standard);
    }

    private static bool IsTable(string text)
    {
        ReadOnlySpan<char> first = text.AsSpan().TrimStart();
        int end = first.IndexOfAny('\r', '\n');
        if (end >= 0) first = first[..end];
        return first.Contains(',') && first[0] is not ('(' or '[' or '/' or ';' or '{');
    }

    private static (string Text, string Name) ReadText(byte[] data)
    {
        if (data.Length == 0) throw new InvalidDataException("Empty input.");
        foreach (string name in new[] { "UTF-8-BOM", "UTF-16LE", "UTF-16BE", "UTF-8", "CP949", "GB18030" })
        {
            Encoding encoding = GetEncoding(name);
            if (!data.AsSpan().StartsWith(encoding.Preamble)) continue;
            try
            {
                var content = data.AsSpan(encoding.Preamble.Length);
                string text = encoding.GetString(content);
                if (text.Length > 0 && !text.Contains('\0') && content.SequenceEqual(encoding.GetBytes(text)))
                    return (text, name);
            }
            catch (DecoderFallbackException) { }
        }
        throw new InvalidDataException("Unsupported text encoding or binary data.");
    }

    private static Encoding GetEncoding(string name) => name switch
    {
        "UTF-8" => Utf8,
        "UTF-8-BOM" => new UTF8Encoding(true, true),
        "UTF-16LE" => new UnicodeEncoding(false, true, true),
        "UTF-16BE" => new UnicodeEncoding(true, true, true),
        "CP949" or "GB18030" => Encoding.GetEncoding(name == "CP949" ? 949 : 54936,
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
        _ => throw new InvalidDataException($"Invalid encoding: {name}")
    };

    // Keep every physical line, including comments, empty lines and anonymous lists.
    private static void WriteLine(TextWriter writer, string line, string eol, string encoding, string storage)
    {
        int key = 0;
        while (key < line.Length && char.IsWhiteSpace(line[key])) key++;
        if (key < line.Length && line[key] == '(')
        {
            key++;
            while (key < line.Length && char.IsWhiteSpace(line[key])) key++;
        }
        int sep = key;
        while (sep < line.Length && !char.IsWhiteSpace(line[sep]) && !"()=/;\"".Contains(line[sep])) sep++;
        int val = sep;
        while (val < line.Length && (char.IsWhiteSpace(line[val]) || line[val] == '=')) val++;
        int tail = val;
        bool quoted = false;
        for (; tail < line.Length; tail++)
        {
            if (line[tail] == '"') quoted = !quoted;
            if (!quoted && (line[tail] == ')' || line.AsSpan(tail).StartsWith("//"))) break;
        }
        while (tail > val && char.IsWhiteSpace(line[tail - 1])) tail--;
        foreach (string field in new[] { line[key..sep], line[val..tail], line[..key], line[sep..val], line[tail..] })
        {
            writer.Write('"');
            if (NeedsEscape(field)) writer.Write('\'');
            writer.Write(field.Replace("\"", "\"\""));
            writer.Write("\",");
        }
        writer.WriteLine($"{eol},{encoding},{storage}");
    }

    private static bool NeedsEscape(string field) =>
        field.TrimStart() is [ '=' or '+' or '-' or '@' or '\'', .. ] &&
        !double.TryParse(field, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);

    private static byte[] ReadRows(string text, ref LtcStorage storage)
    {
        using var parser = new TextFieldParser(new StringReader(text)) { TrimWhiteSpace = false };
        parser.SetDelimiters(",");
        if (parser.ReadFields() is not { } header || !header.SequenceEqual(Header.Split(',')))
            throw new InvalidDataException("Invalid LTC CSV header.");
        var result = new StringBuilder();
        Encoding? encoding = null;
        while (!parser.EndOfData)
        {
            long line = parser.LineNumber;
            if (parser.ReadFields() is not { Length: 8 } fields)
                throw new InvalidDataException($"Invalid LTC CSV row {line}.");
            if (encoding is null)
            {
                encoding = GetEncoding(fields[6]);
                var original = fields[7] switch
                {
                    "CrossFire" => LtcStorage.CrossFire,
                    "Standard" => LtcStorage.Standard,
                    _ => throw new InvalidDataException("Invalid LTC storage.")
                };
                if (storage == LtcStorage.Auto) storage = original;
            }
            foreach (int index in new[] { 2, 0, 3, 1, 4 })
            {
                string field = fields[index];
                if (field.StartsWith('\'') && NeedsEscape(field[1..])) field = field[1..];
                result.Append(field);
            }
            result.Append(fields[5] switch
            {
                "LF" => "\n", "CRLF" => "\r\n", "CR" => "\r", "EOF" => "",
                _ => throw new InvalidDataException($"Invalid EOL at row {line}.")
            });
        }
        if (encoding is null || result.Length == 0) throw new InvalidDataException("Empty LTC CSV.");
        return [.. encoding.GetPreamble(), .. encoding.GetBytes(result.ToString())];
    }
}
