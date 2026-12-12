namespace Quicklight.Core.Docs.Formats;

/// <summary>
/// Where the tags and attributes are in HTML source text: AngleSharp says where a start tag begins, not where it, its attributes
/// or the element end. This is not a parser — it only walks tags, comments and raw text elements; what an element is and holds
/// comes from AngleSharp, and every patch made with these positions is checked against a fresh parse (<see cref="HtmlTools"/>).
/// </summary>
internal static class HtmlSource
{
    /// <summary><paramref name="Start"/> includes the space before the name. ValueStart is -1 without a value; Quote '\0' when unquoted.</summary>
    public sealed record Attr(string Name, int Start, int NameStart, int NameEnd, int ValueStart, int ValueEnd, int End, char Quote);

    /// <summary>A start or end tag, <paramref name="Start"/> at '&lt;' and <paramref name="End"/> after '&gt;'. Name is lower case. Foreign: svg or math content.</summary>
    public sealed record Tag(bool IsEnd, string Name, int Start, int End, bool SelfClosing, bool Foreign, List<Attr> Attrs);

    public static readonly HashSet<string> Void = ["area", "base", "basefont", "bgsound", "br", "col", "embed", "frame", "hr", "img", "input", "keygen", "link", "meta", "param", "source", "track", "wbr"];

    /// <summary>Elements whose content is text, not markup (noscript is markup: scripting is off).</summary>
    public static readonly HashSet<string> RawText = ["script", "style", "textarea", "title", "xmp", "iframe", "noembed", "noframes", "plaintext"];

    static readonly HashSet<string> OptionalEnd = ["p", "li", "dt", "dd", "tr", "td", "th", "thead", "tbody", "tfoot", "option", "optgroup", "rp", "rt", "colgroup", "caption"];

    public static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    /// <summary>Offset → 1-based line number, for many offsets in one text (CSS uses it too).</summary>
    public static Func<int, int> LineNumbers(string text)
    {
        var breaks = new List<int>();
        for (int i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1)) breaks.Add(i);
        return at => breaks.BinarySearch(at) is var found && found < 0 ? ~found + 1 : found + 1;
    }

    /// <summary>The tags in order. Complete is false when the text ends inside a tag, comment or raw text element.</summary>
    public static (List<Tag> Tags, bool Complete) Scan(string s, bool foreign = false)
    {
        var tags = new List<Tag>();
        int depth = foreign ? 1 : 0, len = s.Length, i = 0;
        bool complete = true;

        int After(string end, int from)
        {
            int at = s.IndexOf(end, from, StringComparison.Ordinal);
            if (at >= 0) return at + end.Length;
            complete = false;
            return len;
        }
        int Spaces(int p) { while (p < len && IsSpace(s[p])) p++; return p; }

        while (i < len && (i = s.IndexOf('<', i)) >= 0 && i + 1 < len)
        {
            var rest = s.AsSpan(i);
            char c = s[i + 1];
            if (c == '!')
            {
                if (rest.StartsWith("<!--")) i = rest[4..].StartsWith(">") ? i + 5 : rest[4..].StartsWith("->") ? i + 6 : After("-->", i + 4);
                else if (depth > 0 && rest.StartsWith("<![CDATA[")) i = After("]]>", i + 9);
                else i = After(">", i + 2);
                continue;
            }
            if (c == '?') { i = After(">", i + 2); continue; }
            bool isEnd = c == '/';
            int n = i + (isEnd ? 2 : 1);
            if (n >= len || !char.IsAsciiLetter(s[n])) { i = isEnd ? After(">", i + 2) : i + 1; continue; }

            int p = n;
            while (p < len && !IsSpace(s[p]) && s[p] is not ('/' or '>')) p++;
            var name = s[n..p].ToLowerInvariant();
            var attrs = new List<Attr>();
            bool selfClosing = false, closed = false;
            while (p < len)
            {
                int lead = p;
                while (p < len && (IsSpace(s[p]) || s[p] == '/'))
                {
                    if (s[p] == '/' && p + 1 < len && s[p + 1] == '>') selfClosing = true;
                    p++;
                }
                if (p >= len) break;
                if (s[p] == '>') { p++; closed = true; break; }
                int nameStart = p++;
                while (p < len && !IsSpace(s[p]) && s[p] is not ('/' or '>' or '=')) p++;
                int nameEnd = p, valueStart = -1, valueEnd = -1, q = Spaces(p);
                char quote = '\0';
                if (q < len && s[q] == '=')
                {
                    q = Spaces(q + 1);
                    if (q < len && s[q] is '"' or '\'')
                    {
                        quote = s[q];
                        valueStart = q + 1;
                        valueEnd = s.IndexOf(quote, valueStart);
                        if (valueEnd < 0) { p = len; break; }
                        p = valueEnd + 1;
                    }
                    else
                    {
                        valueStart = q;
                        while (q < len && !IsSpace(s[q]) && s[q] != '>') q++;
                        valueEnd = p = q;
                    }
                }
                attrs.Add(new(s[nameStart..nameEnd].ToLowerInvariant(), lead, nameStart, nameEnd, valueStart, valueEnd, p, quote));
            }
            if (!closed) { complete = false; break; } // the parser drops an unterminated tag

            bool root = name is "svg" or "math";
            tags.Add(new(isEnd, name, i, p, selfClosing, depth > 0 || root, attrs));
            i = p;
            if (isEnd) { if (root && depth > 0) depth--; }
            else if (root) { if (!selfClosing) depth++; }
            else if (depth == 0 && RawText.Contains(name))
            {
                int close = name == "plaintext" ? -1 : EndTag(s, name, p);
                if (close < 0) { complete &= name == "plaintext"; i = len; }
                else i = close;
            }
        }
        return (tags, complete);
    }

    /// <summary>Where "&lt;/name" followed by a space, '/' or '&gt;' is, from <paramref name="from"/> on; -1 if nowhere.</summary>
    public static int EndTag(string s, string name, int from)
    {
        for (int i = from; (i = s.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase)) >= 0; i += 2)
        {
            int after = i + 2 + name.Length;
            if (after < s.Length && (IsSpace(s[after]) || s[after] is '/' or '>')) return i;
        }
        return -1;
    }

    /// <summary>
    /// Whether the tags of a fragment pair up: every end tag closes an open element, everything left open (or closed over) may
    /// omit its end tag, and nothing is cut off. A parser would accept anything; an unpaired tag written into a file would not stay put.
    /// </summary>
    public static bool Balanced(string fragment, bool foreign)
    {
        var (tags, complete) = Scan(fragment, foreign);
        if (!complete) return false;
        var open = new List<string>();
        foreach (var t in tags)
        {
            if (!t.IsEnd)
            {
                if (!(t.Foreign ? t.SelfClosing : Void.Contains(t.Name))) open.Add(t.Name);
                continue;
            }
            int at = open.LastIndexOf(t.Name);
            if (at < 0 || open.Skip(at + 1).Any(n => !OptionalEnd.Contains(n))) return false;
            open.RemoveRange(at, open.Count - at);
        }
        return open.All(OptionalEnd.Contains);
    }
}
