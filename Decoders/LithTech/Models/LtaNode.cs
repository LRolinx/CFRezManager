using System.IO;

namespace CFRezManager;

// Animation libraries can contain millions of nested lists. Index only their
// boundaries and materialize strings on demand, without keeping a token tree.
internal sealed class LtaNode
{
    private readonly record struct Entry(int Start, int End, int Next);
    private readonly string text;
    private readonly List<Entry> lists;
    private readonly int index;
    private Entry Range => lists[index];

    private LtaNode(string text, List<Entry> lists, int index)
    {
        this.text = text;
        this.lists = lists;
        this.index = index;
    }

    public static LtaNode Parse(string text)
    {
        // Some exporters write sibling shape, hierarchy, animset and command
        // lists without the usual enclosing lt-model-0 node.
        var lists = new List<Entry> { default };
        var stack = new Stack<int>();
        int pos = 0;
        while (pos < text.Length)
        {
            SkipSpace(text, ref pos);
            if (pos == text.Length) break;
            if (text[pos] == '(')
            {
                if (stack.Count >= 256 || lists.Count >= 16_000_000)
                    throw new InvalidDataException("LTA list limit exceeded.");
                stack.Push(lists.Count);
                lists.Add(new(++pos, 0, 0));
            }
            else if (text[pos] == ')')
            {
                if (!stack.TryPop(out int i)) throw new InvalidDataException($"Unexpected ')' at {pos}.");
                lists[i] = new(lists[i].Start, pos++, lists.Count);
            }
            else
            {
                if (stack.Count == 0) throw new InvalidDataException($"Unexpected LTA token at {pos}.");
                SkipAtom(text, ref pos);
            }
        }
        if (stack.Count != 0 || lists.Count == 1) throw new InvalidDataException("Incomplete LTA document.");
        lists[0] = new(0, text.Length, lists.Count);
        var document = new LtaNode(text, lists, 0);
        if (document.Child("lt-model-0") is { } model)
        {
            if (lists[1].Next != lists.Count) throw new InvalidDataException("Multiple LTA model roots.");
            return model;
        }
        return document;
    }

    public IEnumerable<LtaNode> Children
    {
        get
        {
            int end = Range.Next;
            for (int i = index + 1; i < end; i = lists[i].Next)
                yield return new(text, lists, i);
        }
    }

    public IEnumerable<string> Atoms => Tokens(false);
    public IEnumerable<string> Values() => Tokens(true);
    public string Head => Atoms.FirstOrDefault() ?? "";
    public string Atom(int position) => Atoms.ElementAtOrDefault(position)
        ?? throw new InvalidDataException($"Missing LTA value {position} at {Range.Start}.");

    public LtaNode? Child(string head)
    {
        int end = Range.Next;
        for (int i = index + 1; i < end; i = lists[i].Next)
            if (Matches(lists[i].Start, head)) return new(text, lists, i);
        return null;
    }

    public IEnumerable<LtaNode> Find(string head)
    {
        int end = Range.Next;
        for (int i = index + 1; i < end; i++)
            if (Matches(lists[i].Start, head)) yield return new(text, lists, i);
    }

    private bool Matches(int start, string head)
    {
        SkipSpace(text, ref start);
        int end = start + head.Length;
        return end < text.Length && (char.IsWhiteSpace(text[end]) || text[end] is '(' or ')') &&
            text.AsSpan(start, head.Length).Equals(head, StringComparison.OrdinalIgnoreCase);
    }

    private IEnumerable<string> Tokens(bool recursive)
    {
        int pos = Range.Start, end = Range.End, child = index + 1;
        while (pos < end)
        {
            SkipSpace(text, ref pos);
            if (pos >= end) break;
            if (text[pos] == '(' && !recursive)
            {
                var nested = lists[child];
                pos = nested.End + 1;
                child = nested.Next;
                continue;
            }
            if (text[pos] is '(' or ')') { pos++; continue; }
            int start = pos;
            SkipAtom(text, ref pos);
            yield return text[start] == '"'
                ? text[(start + 1)..(pos - 1)].Replace("\\\"", "\"").Replace("\\\\", "\\")
                : text[start..pos];
        }
    }

    private static void SkipSpace(string text, ref int pos)
    {
        while (pos < text.Length)
        {
            if (char.IsWhiteSpace(text[pos])) { pos++; continue; }
            if (text[pos] != ';' && !(text[pos] == '/' && pos + 1 < text.Length && text[pos + 1] == '/')) break;
            while (pos < text.Length && text[pos] is not ('\r' or '\n')) pos++;
        }
    }

    private static void SkipAtom(string text, ref int pos)
    {
        if (text[pos] == '"')
        {
            pos++;
            while (pos < text.Length)
            {
                char ch = text[pos++];
                if (ch == '"') return;
                if (ch == '\\' && pos < text.Length && text[pos] is '"' or '\\') pos++;
            }
            throw new InvalidDataException("Unterminated LTA string.");
        }
        while (pos < text.Length && text[pos] is not ('(' or ')') && !char.IsWhiteSpace(text[pos])) pos++;
    }
}
