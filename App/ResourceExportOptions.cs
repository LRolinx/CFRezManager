namespace CFRezManager;

internal enum ResourceExportMode
{
    SourceFile,
    DecodedPng,
    UnwrapAudio,
    BankTracks
}

internal sealed record ResourceExportFormatDefinition(
    string Extension,
    string ChineseName,
    string EnglishName,
    string ChineseDescription,
    string EnglishDescription,
    ResourceExportMode DefaultMode,
    ResourceExportMode DecodedMode = ResourceExportMode.DecodedPng);

internal sealed class ResourceExportOptions
{
    public static readonly IReadOnlyList<ResourceExportFormatDefinition> KnownFormats =
    [
        new(
            "bin",
            "CrossFire 图片 BIN (.bin)",
            "CrossFire image BIN (.bin)",
            "CF10/XOR、LZMA 外壳、Zstandard BGRA32，以及内嵌 DDS / DTX / TGA / PNG / JPG / BMP",
            "CF10/XOR, LZMA wrappers, Zstandard BGRA32, and embedded DDS / DTX / TGA / PNG / JPG / BMP",
            ResourceExportMode.DecodedPng),
        new(
            "dtx",
            "LithTech 纹理 (.dtx)",
            "LithTech texture (.dtx)",
            "普通或 LZMA 外壳，支持 BGRA / RGBA、调色板和 DXT1 / DXT3 / DXT5",
            "Raw or LZMA-wrapped, including BGRA / RGBA, palettes, and DXT1 / DXT3 / DXT5",
            ResourceExportMode.SourceFile),
        new(
            "tga",
            "TGA 图片 (.tga)",
            "TGA image (.tga)",
            "普通、RLE、LZMA 外壳，以及已知的拼接头和原始像素修复布局",
            "Raw, RLE, LZMA-wrapped, and known inserted-header or raw-pixel repair layouts",
            ResourceExportMode.SourceFile),
        new(
            "dds",
            "DDS 纹理 (.dds)",
            "DDS texture (.dds)",
            "未压缩 DDS，以及 DXT1 / DXT3 / DXT5 块压缩纹理",
            "Uncompressed DDS and DXT1 / DXT3 / DXT5 block-compressed textures",
            ResourceExportMode.SourceFile),
        new("audio", "音频", "Audio",
            "WAV / WAVE、MP3、OGG，支持 LZMA 压缩",
            "WAV / WAVE, MP3 and OGG, including LZMA wrappers",
            ResourceExportMode.UnwrapAudio, ResourceExportMode.UnwrapAudio),
        new("bank", "FMOD BANK (.bank)", "FMOD BANK (.bank)",
            "提取 FSB5 音轨，支持 LZMA 压缩",
            "Extract FSB5 tracks, including LZMA-wrapped banks",
            ResourceExportMode.BankTracks, ResourceExportMode.BankTracks)
    ];

    private readonly IReadOnlyDictionary<string, ResourceExportMode> _modeByExtension;

    public ResourceExportOptions(IReadOnlyDictionary<string, ResourceExportMode> modeByExtension)
    {
        _modeByExtension = new Dictionary<string, ResourceExportMode>(modeByExtension, StringComparer.OrdinalIgnoreCase);
    }

    public ResourceExportMode GetMode(string? extension)
    {
        string key = NormalizeExtension(extension);
        if (AudioMetadataDecoder.IsSupportedExtension(key))
        {
            return _modeByExtension.GetValueOrDefault("audio");
        }

        return key == "audio" ? ResourceExportMode.SourceFile : _modeByExtension.GetValueOrDefault(key);
    }

    public static ResourceExportOptions FromSettings(IReadOnlyDictionary<string, string>? savedModes)
    {
        var modes = new Dictionary<string, ResourceExportMode>(StringComparer.OrdinalIgnoreCase);
        foreach (ResourceExportFormatDefinition definition in KnownFormats)
        {
            modes[definition.Extension] = ResolveSavedMode(savedModes, definition);
        }

        return new ResourceExportOptions(modes);
    }

    public IReadOnlyDictionary<string, string> ToSettingsDictionary()
    {
        return _modeByExtension.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.ToString(),
            StringComparer.OrdinalIgnoreCase);
    }

    public static ResourceExportMode ResolveSavedMode(
        IReadOnlyDictionary<string, string>? savedModes,
        ResourceExportFormatDefinition definition)
    {
        if (savedModes is not null)
        {
            string? value = savedModes
                .FirstOrDefault(pair => string.Equals(
                    NormalizeExtension(pair.Key),
                    definition.Extension,
                    StringComparison.OrdinalIgnoreCase))
                .Value;
            if (Enum.TryParse(value, ignoreCase: true, out ResourceExportMode savedMode) &&
                (savedMode == ResourceExportMode.SourceFile || savedMode == definition.DecodedMode))
            {
                return savedMode;
            }
        }

        return definition.DefaultMode;
    }

    public static string NormalizeExtension(string? extension)
    {
        return (extension ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
    }
}
