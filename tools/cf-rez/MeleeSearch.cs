using System.IO;
using System.Text.RegularExpressions;

namespace CFRezManager;

// Naming hints are search aids. They never decide which textures or animations to bind.
internal sealed class MeleeSearch
{
    internal sealed record Hint(string Prefix, string Item, string Role, bool BaseCandidate);
    private static readonly Regex Name = new(
        @"^(?:(?<view>PV|QV)[-_])?(?<mi>MI[-_])?(?<item>[A-Z0-9]+)(?<suffix>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex BaseSuffix = new(
        @"^(?:[-_](?:WOMAN|MAN))?(?:[-_](?:GR|BL))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Category = new(
        @"^(?:(?:早期|老版|原版|原皮|无皮肤)的?)*(?:近战武器|近战道具|近战|刀具|刀道具|刀|冷兵器)?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Dictionary<string, string[]> Items = new(StringComparer.OrdinalIgnoreCase)
    {
        ["尼泊尔"] = ["KUCRI", "KUKRI"], ["尼泊尔军刀"] = ["KUCRI", "KUKRI"],
        ["军刀"] = ["KUCRI", "KUKRI", "KNIFE"], ["小刀"] = ["KNIFE"],
        ["武士刀"] = ["KATANA"], ["马来剑"] = ["KERIS"], ["警棍"] = ["POLICEBATON"],
        ["扳手"] = ["SPANNER"], ["铁锤"] = ["HAMMER"], ["斧头"] = ["AXE"],
        ["军用铁锹"] = ["FIELDSHOVEL", "SHOVEL"], ["铁锹"] = ["FIELDSHOVEL", "SHOVEL"],
        ["砍刀"] = ["MACHETE"], ["棒球棒"] = ["POWERBAT"], ["钩子"] = ["CHAOSHOOK"]
    };
    private static readonly HashSet<string> Known = new(Items.Values.SelectMany(x => x), StringComparer.OrdinalIgnoreCase);

    private readonly List<string> terms = [];
    private readonly List<string[]> itemFilters = [];
    private readonly bool onlyMi, onlyBase;
    internal bool Enabled { get; }

    internal MeleeSearch(string[] words, bool literal)
    {
        foreach (string word in words)
        {
            if (literal) { terms.Add(word); continue; }
            string key = word.ToUpperInvariant();
            if (key is "MI" or "MI_" or "MI-")
            {
                Enabled = onlyMi = true;
            }
            else if (key is "MELEE" or "UNSKINNED" || Category.IsMatch(key))
            {
                Enabled = true;
                onlyBase |= key is "UNSKINNED" || key.Contains("无皮肤") || key.Contains("原皮") || key.Contains("原版");
                onlyMi |= key.Contains("早期") || key.Contains("老版");
            }
            else if (Items.TryGetValue(key, out var items) || key is "KUKRI" or "KUCRI")
            {
                Enabled = true;
                itemFilters.Add(items ?? Items["尼泊尔"]);
            }
            else terms.Add(word);
        }
    }

    internal bool Matches(ResourceEntry entry, out Hint? hint)
    {
        hint = null;
        foreach (string term in terms)
            if (!entry.Path.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                entry.Archive?.Contains(term, StringComparison.OrdinalIgnoreCase) != true)
                return false;

        if (!Enabled) return true;
        hint = Describe(entry.Path);
        if (hint == null || (onlyMi && hint.Prefix != "MI") || (onlyBase && !hint.BaseCandidate)) return false;
        foreach (var allowed in itemFilters)
            if (!allowed.Contains(hint.Item, StringComparer.OrdinalIgnoreCase)) return false;
        return true;
    }

    internal static Hint? Describe(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        bool model = extension is ".ltb" or ".lta" or ".ltc";
        if (!model && extension is not (".dtx" or ".dds" or ".tga" or ".png")) return null;
        var match = Name.Match(Path.GetFileNameWithoutExtension(path));
        if (!match.Success) return null;
        string item = match.Groups["item"].Value;
        string view = match.Groups["view"].Value.ToUpperInvariant();
        bool mi = match.Groups["mi"].Success;
        if (!mi && (view == "" || !Known.Contains(item))) return null;
        string suffix = match.Groups["suffix"].Value;
        string role = !model ? "texture" : view switch
        {
            "PV" when suffix.Length == 0 => "pvMotionCandidate",
            "PV" => "pvModel",
            "QV" => "qvModel",
            _ => "model"
        };
        return new(mi ? "MI" : view, item, role, BaseSuffix.IsMatch(suffix));
    }

    internal static string? PlayerViewBaseName(string modelKey)
    {
        string stem = Path.GetFileName(modelKey);
        var match = Name.Match(stem);
        if (!match.Groups["mi"].Success || !match.Groups["view"].Value.Equals("PV", StringComparison.OrdinalIgnoreCase)
            || !BaseSuffix.IsMatch(match.Groups["suffix"].Value)) return null;
        return stem[..match.Groups["suffix"].Index];
    }
}
