using System.Text;

namespace Quicklight.Core.Docs.Formats;

/// <summary>A declaration and where it is: <paramref name="Start"/> at the name, the value [ValueStart, ValueEnd), End after ';' if there is one.</summary>
internal sealed record CssDecl(string Name, string Value, int Start, int ValueStart, int ValueEnd, int End);

/// <summary>A rule with declarations. Context is the chain of @media … (and outer rules) it sits in, "" at the top; Open and Close are its braces.</summary>
internal sealed class CssRule(string context, string selector, int start, int open)
{
    public string Context { get; } = context;
    public string Selector { get; } = selector;
    public int Start { get; } = start;
    public int Open { get; } = open;
    public int Close { get; set; } = -1; // -1: never closed
    public List<CssDecl> Decls { get; } = [];
}

/// <summary>
/// Where rules and declarations are in CSS source text (AngleSharp.Css keeps no positions and rewrites values): comments, strings,
/// url(), brackets and nesting are stepped over the way CSS syntax does. Values are the source text.
/// </summary>
internal sealed class CssSource
{
    const int MaxDepth = 32; // a block nested deeper is skipped whole, so recursion stays shallow

    /// <summary>At-rules whose block holds rules.</summary>
    static readonly HashSet<string> Groups = ["media", "supports", "layer", "container", "document", "-moz-document", "scope", "starting-style", "keyframes", "-webkit-keyframes"];

    static readonly HashSet<string> Known = [.. Groups, "import", "charset", "namespace", "font-face", "page", "property", "counter-style", "font-feature-values", "font-palette-values", "viewport"];

    readonly string _s;

    public List<CssRule> Rules { get; } = [];
    public List<(int At, string Message)> Problems { get; } = [];

    CssSource(string s) => _s = s;

    public static CssSource Parse(string text)
    {
        var sheet = new CssSource(text);
        sheet.ParseRules(0, "", 0, false);
        return sheet;
    }

    /// <summary>A selector or at-rule prelude with comments gone and spaces made uniform, for comparing.</summary>
    public static string Normalize(string prelude)
    {
        var at = prelude.TrimStart().StartsWith('@');
        var glue = at ? ",:" : ",>+~";
        var sb = new StringBuilder();
        bool space = false;
        for (int i = 0; i < prelude.Length; i++)
        {
            char c = prelude[i];
            if (c == '/' && i + 1 < prelude.Length && prelude[i + 1] == '*')
            {
                int end = prelude.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) break;
                i = end + 1;
                space = true;
                continue;
            }
            if (char.IsWhiteSpace(c)) { space = true; continue; }
            if (space && sb.Length > 0 && !glue.Contains(c) && c != ')' && !glue.Contains(sb[^1]) && sb[^1] != '(') sb.Append(' ');
            space = false;
            sb.Append(c);
            if (c == '\\' && i + 1 < prelude.Length) sb.Append(prelude[++i]);
            else if (c is '"' or '\'')
                while (++i < prelude.Length)
                {
                    sb.Append(prelude[i]);
                    if (prelude[i] == '\\' && i + 1 < prelude.Length) sb.Append(prelude[++i]);
                    else if (prelude[i] == c) break;
                }
        }
        return sb.ToString();
    }

    public static string Join(string context, string part) => context.Length == 0 ? part : context + " › " + part;

    /// <summary>Past spaces and comments.</summary>
    int Skip(int i)
    {
        while (i < _s.Length)
        {
            if (char.IsWhiteSpace(_s[i])) i++;
            else if (IsComment(i)) i = Comment(i);
            else break;
        }
        return i;
    }

    bool IsComment(int i) => _s[i] == '/' && i + 1 < _s.Length && _s[i + 1] == '*';

    int Comment(int i)
    {
        int end = _s.IndexOf("*/", i + 2, StringComparison.Ordinal);
        if (end >= 0) return end + 2;
        Problems.Add((i, "닫히지 않은 주석"));
        return _s.Length;
    }

    int Quoted(int i)
    {
        for (int j = i + 1; j < _s.Length; j++)
        {
            if (_s[j] == '\\') j++;
            else if (_s[j] == _s[i]) return j + 1;
            else if (_s[j] == '\n') { Problems.Add((i, "닫히지 않은 따옴표")); return j; }
        }
        Problems.Add((i, "닫히지 않은 따옴표"));
        return _s.Length;
    }

    /// <summary>url(…) without quotes may hold ';', braces and "/*": returns the index after ')', or -1 when this is not one.</summary>
    int Url(int i)
    {
        if (i + 4 > _s.Length || !_s.AsSpan(i, 4).Equals("url(", StringComparison.OrdinalIgnoreCase) || i > 0 && (char.IsLetterOrDigit(_s[i - 1]) || _s[i - 1] is '-' or '_')) return -1;
        int j = i + 4;
        while (j < _s.Length && char.IsWhiteSpace(_s[j])) j++;
        if (j >= _s.Length || _s[j] is '"' or '\'') return -1;
        for (; j < _s.Length; j++)
        {
            if (_s[j] == '\\') j++;
            else if (_s[j] == ')') return j + 1;
        }
        Problems.Add((i, "닫히지 않은 url("));
        return _s.Length;
    }

    /// <summary>The first ';', '{' or '}' from <paramref name="i"/> on outside brackets ('{' counts as a bracket when <paramref name="braces"/>), or the length.</summary>
    int Find(int i, bool braces)
    {
        var closers = new Stack<char>();
        int opened = i;
        while (i < _s.Length)
        {
            char c = _s[i];
            if (IsComment(i)) i = Comment(i);
            else if (c is '"' or '\'') i = Quoted(i);
            else if (c == '\\') i += 2;
            else if (c is 'u' or 'U' && Url(i) is var end && end >= 0) i = end;
            else
            {
                if (c is '(' or '[' || c == '{' && (braces || closers.Count > 0))
                {
                    if (closers.Count == 0) opened = i;
                    closers.Push(c == '(' ? ')' : c == '[' ? ']' : '}');
                }
                else if (closers.Count > 0) { if (c == closers.Peek()) closers.Pop(); }
                else if (c is ';' or '{' or '}') return i;
                else if (c is ')' or ']') Problems.Add((i, "짝이 없는 괄호"));
                i++;
            }
        }
        if (closers.Count > 0) Problems.Add((opened, "닫히지 않은 괄호"));
        return _s.Length;
    }

    /// <summary>Rules from <paramref name="i"/> on; returns where the closing brace of the enclosing block is (the length when there is none).</summary>
    int ParseRules(int i, string context, int depth, bool inBlock)
    {
        while ((i = Skip(i)) < _s.Length)
        {
            if (_s[i] == '}')
            {
                if (inBlock) return i;
                Problems.Add((i++, "짝이 없는 '}'"));
                continue;
            }
            int start = i, stop = Find(i, false);
            bool at = _s[start] == '@';
            int word = start + 1;
            while (word < _s.Length && (char.IsLetterOrDigit(_s[word]) || _s[word] == '-')) word++;
            var name = at ? _s[(start + 1)..word].ToLowerInvariant() : "";
            if (at && !Known.Contains(name)) Problems.Add((start, "알 수 없는 @규칙 @" + name));
            if (stop >= _s.Length)
            {
                Problems.Add((start, "'{' 나 ';' 없이 끝남"));
                break;
            }
            if (_s[stop] != '{')
            {
                if (!at || _s[stop] == '}') Problems.Add((start, "'{' 가 없는 규칙"));
                if (_s[stop] == '}' && inBlock) return stop;
                i = stop + 1;
                continue;
            }
            var prelude = Normalize(_s[start..stop]);
            int close;
            if (depth >= MaxDepth) close = SkipBlock(stop + 1);
            else if (Groups.Contains(name)) close = ParseRules(stop + 1, Join(context, prelude), depth + 1, true);
            else close = ParseBlock(new CssRule(context, prelude, start, stop), depth);
            if (close >= _s.Length) Problems.Add((stop, "닫히지 않은 '{'"));
            i = close + 1;
        }
        return _s.Length;
    }

    int SkipBlock(int i)
    {
        int at = Find(i, true);
        while (at < _s.Length && _s[at] != '}') at = Find(at + 1, true);
        return at;
    }

    /// <summary>The declarations (and nested rules) of a rule; returns its closing brace, or the length.</summary>
    int ParseBlock(CssRule rule, int depth)
    {
        Rules.Add(rule);
        int i = rule.Open + 1;
        while ((i = Skip(i)) < _s.Length)
        {
            if (_s[i] == '}') return rule.Close = i;
            if (_s[i] == ';') { i++; continue; }
            int start = i;
            int stop = Find(i, string.CompareOrdinal(_s, i, "--", 0, 2) == 0); // a custom property's value may hold braces
            if (stop < _s.Length && _s[stop] == '{')
            {
                var child = new CssRule(Join(rule.Context, rule.Selector), Normalize(_s[start..stop]), start, stop);
                int close = depth >= MaxDepth ? SkipBlock(stop + 1) : ParseBlock(child, depth + 1);
                if (close >= _s.Length) Problems.Add((stop, "닫히지 않은 '{'"));
                i = close + 1;
                continue;
            }
            i = stop < _s.Length && _s[stop] == ';' ? stop + 1 : stop;
            int nameEnd = start;
            while (nameEnd < stop && !char.IsWhiteSpace(_s[nameEnd]) && _s[nameEnd] != ':' && !IsComment(nameEnd)) nameEnd++;
            int colon = Skip(nameEnd);
            if (colon >= stop || _s[colon] != ':') { Problems.Add((start, "':' 가 없는 선언")); continue; }
            int from = Math.Min(Skip(colon + 1), stop), to = TrimEnd(from, stop);
            if (to == from) Problems.Add((start, "값이 없는 선언"));
            rule.Decls.Add(new(_s[start..nameEnd], _s[from..to], start, from, to, stop < _s.Length && _s[stop] == ';' ? stop + 1 : to));
        }
        return _s.Length;
    }

    /// <summary>[from, to) without the spaces and comments at its end.</summary>
    int TrimEnd(int from, int to)
    {
        while (to > from)
        {
            if (char.IsWhiteSpace(_s[to - 1])) { to--; continue; }
            if (to - from >= 4 && _s[to - 1] == '/' && _s[to - 2] == '*' && _s.LastIndexOf("/*", to - 3, to - 2 - from, StringComparison.Ordinal) is var open && open >= 0) { to = open; continue; }
            break;
        }
        return to;
    }
}
