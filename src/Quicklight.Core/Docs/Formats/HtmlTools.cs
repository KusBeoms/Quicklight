using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Dom.Events;
using AngleSharp.Html.Parser;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs.Formats.Code;
using static Quicklight.Core.Docs.Formats.FormatKit;

namespace Quicklight.Core.Docs.Formats;

/// <summary>
/// HTML: the line tools plus html_query, html_set, html_set_attr and html_check (in process: nothing is started, loaded or run).
/// AngleSharp answers the selectors and says where each start tag is; <see cref="HtmlSource"/> gives the positions of tags and
/// attributes. A write splices only the element (or attribute) into the source text, never prints the document, and is dropped
/// unless parsing the result gives the same tree as making the change in the parsed original — so a wrongly found end, a tag
/// the parser would move and an unpaired fragment are refusals, not damage. Elements the parser made up (no source) are refused.
/// </summary>
public sealed partial class HtmlTools : CodeTools
{
    // ponytail: the caps bound the parser and selector matching (both can go quadratic or worse on hostile input); raise them if real pages hit them.
    // Nesting needs no cap of its own: AngleSharp stops nesting at 511 levels, so walking the tree by recursion is safe.
    const int MaxTags = 50_000, MaxSelector = 300;
    const int MaxMatches = 20, MaxSnippet = 800, MaxShown = 4500, MaxReported = 50;

    const string NoSource = "이 요소는 원문에 없는 요소라 직접 바꿀 수 없습니다(파서가 만든 html·head·body·tbody 등). "
        + "원문에 있는 바깥이나 안쪽 요소를 고르거나(표에 행을 더할 때는 마지막 tr 을 replace), html_replace_lines 를 쓰세요.";
    const string Changed = "바꾸면 요청한 것 말고도 문서 구조가 달라져 바꾸지 않았습니다(그 자리에 올 수 없는 요소이거나, 원문의 태그가 어긋나 요소의 끝을 확실히 알 수 없음). "
        + "바깥 요소를 replace 하거나 html_replace_lines 를 쓰세요.";

    /// <summary>No loader, no requester, no scripting: parsing can reach neither the network nor the disk.</summary>
    internal static readonly IBrowsingContext Context = BrowsingContext.New(Configuration.Default);

    static readonly DocFormat[] Html = [DocFormat.Html];

    public HtmlTools() : base(null, null, null) { }

    protected override string Prefix => "html";

    public override IReadOnlyList<DocFormat> Formats => Html;

    protected override bool CheckStartsProgram => false;

    protected override bool HasRun => false;

    protected override string CheckDescription => "Checks an HTML file: parser errors with line and column, duplicate ids, img without alt, and relative src/href whose file does not exist.";

    static JsonObject PathProp(bool write) => Prop("string", write ? "File path relative to the edit-mode folder" : "File path (relative to the edit-mode folder; absolute outside edit mode)");
    static JsonObject SelectorProp => Prop("string", "CSS selector, e.g. #title, ul.menu > li");
    static JsonObject IndexProp => Prop("integer", "Which match (0-based, as html_query numbers them); needed when several match");

    protected override IEnumerable<AgentTool> MoreTools =>
    [
        new("html_query", "Shows the source of the elements a CSS selector matches in an HTML file (the first 20), numbered with their line.",
            Schema(new() { ["path"] = PathProp(false), ["selector"] = SelectorProp }, "path", "selector"), ToolRisk.Read),
        new("html_set", "Changes the one element a CSS selector matches: replace (the whole element), inner (its content), append or prepend (inside it) or remove. html is written as is and its tags must pair up. The rest of the file is not touched. Works on the edit-mode copy.",
            Schema(new()
            {
                ["path"] = PathProp(true), ["selector"] = SelectorProp, ["html"] = Prop("string", "The new HTML (not needed for remove)"),
                ["mode"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("replace", "inner", "append", "prepend", "remove") }, ["index"] = IndexProp,
            }, "path", "selector", "mode"), ToolRisk.Write),
        new("html_set_attr", "Sets an attribute of the one element a CSS selector matches, or removes it when value is left out. The rest of the file is not touched. Works on the edit-mode copy.",
            Schema(new() { ["path"] = PathProp(true), ["selector"] = SelectorProp, ["name"] = Prop("string", "Attribute name, e.g. class"), ["value"] = Prop("string", "New value (plain text; leave out to remove the attribute)"), ["index"] = IndexProp }, "path", "selector", "name"), ToolRisk.Write),
    ];

    protected override string? DescribeMore(string name, JsonObject args)
    {
        string S(string key) => AgentDesktopTools.Clean(Opt(args, key) ?? "", 60);
        return name switch
        {
            "html_query" => $"HTML 요소 찾기: {S("path")} {S("selector")}",
            "html_set" => $"HTML 요소 바꾸기: {S("path")} {S("selector")} ({S("mode")})",
            "html_set_attr" => $"HTML 속성 {(args["value"] is null ? "지우기" : "바꾸기")}: {S("path")} {S("selector")} {S("name")}",
            _ => null,
        };
    }

    protected override Task<string>? CallMore(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct) => name switch
    {
        "html_query" => Task.FromResult(Query(args, ws)),
        "html_set" => Task.FromResult(Set(args, ws)),
        "html_set_attr" => Task.FromResult(SetAttribute(args, ws)),
        _ => null,
    };

    // ---------- the page ----------

    /// <summary>A parsed file and where its elements start. Elements includes what is inside templates; TagOf has those found in the source.</summary>
    sealed record Page(string Text, IHtmlDocument Doc, List<HtmlSource.Tag> Tags, List<IElement> Elements,
        Dictionary<IElement, int> TagOf, Dictionary<int, IElement> AtOffset, Dictionary<INode, IElement> Templates)
    {
        public INode? Up(INode node) => Templates.TryGetValue(node, out var template) ? template : node.Parent;
    }

    static HtmlParser Parser() => new(new HtmlParserOptions { IsKeepingSourceReferences = true, IsScripting = false }, Context);

    static INode Content(INode node) => node is IHtmlTemplateElement template ? template.Content : node;

    static Page Open(string text, Action<HtmlErrorEvent>? error = null)
    {
        var tags = HtmlSource.Scan(text).Tags;
        if (tags.Count > MaxTags) throw new InvalidDataException($"태그가 너무 많아 다룰 수 없습니다 (최대 {MaxTags}개). 줄 도구를 쓰세요.");
        var parser = Parser();
        if (error is not null) parser.Error += (_, e) => { if (e is HtmlErrorEvent x) error(x); };
        var doc = parser.ParseDocument(text);

        var elements = doc.All.ToList();
        var templates = new Dictionary<INode, IElement>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < elements.Count; i++)
            if (elements[i] is IHtmlTemplateElement t)
            {
                templates[t.Content] = t;
                elements.AddRange(t.Content.QuerySelectorAll("*"));
            }

        var starts = Enumerable.Range(0, tags.Count).Where(i => !tags[i].IsEnd).ToDictionary(i => tags[i].Start);
        var tagOf = new Dictionary<IElement, int>(ReferenceEqualityComparer.Instance);
        foreach (var e in elements)
            if (starts.TryGetValue(e.SourceReference?.Position.Index ?? -1, out var i) && tags[i].Name.Equals(e.LocalName, StringComparison.OrdinalIgnoreCase))
                tagOf[e] = i;
        foreach (var name in (string[])["svg", "math"]) // AngleSharp gives the outermost one no position: pair them by order
        {
            var roots = elements.Where(e => e.LocalName == name).ToList();
            var opened = starts.Values.Where(i => tags[i].Name == name).Order().ToList();
            if (roots.Count == opened.Count)
                for (int i = 0; i < roots.Count; i++) tagOf.TryAdd(roots[i], opened[i]);
        }
        var atOffset = new Dictionary<int, IElement>();
        foreach (var (e, i) in tagOf) atOffset[tags[i].Start] = e;
        return new(text, doc, tags, elements, tagOf, atOffset, templates);
    }

    static string Selector(JsonObject args)
    {
        var selector = Str(args, "selector");
        return selector.Length <= MaxSelector ? selector : throw new ArgumentException($"선택자가 너무 깁니다 (최대 {MaxSelector}자).");
    }

    /// <summary>The matching elements, those inside templates after the others.</summary>
    static List<IElement> Select(Page page, string selector)
    {
        try
        {
            var found = page.Doc.QuerySelectorAll(selector).ToList();
            foreach (var t in page.Elements.OfType<IHtmlTemplateElement>()) found.AddRange(t.Content.QuerySelectorAll(selector));
            return found;
        }
        catch (DomException) { throw new ArgumentException("선택자가 올바르지 않습니다: " + AgentDesktopTools.Clean(selector, 100)); }
    }

    static IElement Pick(Page page, string selector, int? index)
    {
        var found = Select(page, selector);
        var shown = AgentDesktopTools.Clean(selector, 100);
        if (found.Count == 0) throw new ArgumentException($"'{shown}' 에 맞는 요소가 없습니다.");
        if (index is null && found.Count > 1) throw new ArgumentException($"'{shown}' 에 맞는 요소가 {found.Count}개입니다. index(0~{found.Count - 1}) 로 하나를 고르세요 (번호는 html_query 가 보여 줍니다).");
        int at = index ?? 0;
        return at >= 0 && at < found.Count ? found[at] : throw new ArgumentException($"index {at} 가 범위를 벗어났습니다 (0~{found.Count - 1}).");
    }

    // ---------- where an element is ----------

    /// <summary>The parser rearranges elements when one of these ends out of order, so an element holding such an end tag has no certain end.</summary>
    static readonly HashSet<string> Formatting = ["a", "b", "big", "code", "em", "font", "i", "nobr", "s", "small", "strike", "strong", "tt", "u", "form"];

    /// <summary>[Start, End) is the whole element, [ContentStart, ContentEnd) what is inside (-1: an element that holds nothing).</summary>
    sealed record Span(int Start, int ContentStart, int ContentEnd, int End);

    /// <summary>
    /// The element's end is its own end tag or, when that is left out, what closes it: the start of an element that is not inside
    /// it, the end tag of one around it, or the end of the file (spaces before that stay outside). Null without a source start tag,
    /// or when the end is not certain (mis-nested tags).
    /// </summary>
    static Span? SpanOf(Page page, IElement e)
    {
        if (!page.TagOf.TryGetValue(e, out var first)) return null;
        var tag = page.Tags[first];
        if (e.NamespaceUri == NamespaceNames.HtmlUri ? HtmlSource.Void.Contains(e.LocalName) : tag.SelfClosing) return new(tag.Start, -1, -1, tag.End);

        var around = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var n = page.Up(e); n is not null; n = page.Up(n))
            if (n is IElement outer) around.Add(outer.LocalName);

        bool Inside(IElement other)
        {
            for (var n = page.Up(other); n is not null; n = page.Up(n))
                if (ReferenceEquals(n, e)) return true;
            return false;
        }
        Span Implied(int stop)
        {
            while (stop > tag.End && HtmlSource.IsSpace(page.Text[stop - 1])) stop--;
            return new(tag.Start, tag.End, stop, stop);
        }

        var open = new List<string>();
        for (int i = first + 1; i < page.Tags.Count; i++)
        {
            var t = page.Tags[i];
            if (!t.IsEnd)
            {
                if (page.AtOffset.TryGetValue(t.Start, out var other) && !Inside(other)) return Implied(t.Start);
                if (!(t.Foreign ? t.SelfClosing : HtmlSource.Void.Contains(t.Name))) open.Add(t.Name);
                continue;
            }
            int at = open.LastIndexOf(t.Name);
            if (at >= 0) open.RemoveRange(at, open.Count - at);
            else if (t.Name == tag.Name) return new(tag.Start, tag.End, t.Start, t.End);
            else if (around.Contains(t.Name)) return Implied(t.Start);
            else if (Formatting.Contains(t.Name)) return null;
        }
        return Implied(page.Text.Length);
    }

    /// <summary>The tree as text, spaces aside: two parses with the same result hold the same elements, attributes, text and comments.</summary>
    static string Shape(INode root)
    {
        var sb = new StringBuilder();
        void Solid(string text) { foreach (var c in text) if (!HtmlSource.IsSpace(c)) sb.Append(c); }
        void Walk(INode node)
        {
            foreach (var child in Content(node).ChildNodes)
                switch (child)
                {
                    case IText text: Solid(text.Data); break;
                    case IComment comment: sb.Append('\u0005'); Solid(comment.Data); sb.Append('\u0005'); break;
                    case IElement e:
                        sb.Append('\u0001').Append(e.LocalName.ToLowerInvariant());
                        foreach (var a in e.Attributes) sb.Append('\u0002').Append(a.Name.ToLowerInvariant()).Append('=').Append(a.Value);
                        sb.Append('\u0003');
                        Walk(e);
                        sb.Append('\u0004');
                        break;
                    case IDocumentType type: sb.Append('\u0006').Append(type.Name); break;
                }
        }
        Walk(root);
        return sb.ToString();
    }

    /// <summary>The last word on every write: the new text must parse to exactly the tree the change was meant to make.</summary>
    static void Verify(Page changed, string text)
    {
        if (Shape(changed.Doc) != Shape(Open(text).Doc)) throw new InvalidOperationException(Changed);
    }

    // ---------- tools ----------

    static string Query(JsonObject args, EditWorkspace? ws)
    {
        var selector = Selector(args);
        var page = Open(TextFile.Load(Locate(ws, Str(args, "path")).Physical).Text);
        var found = Select(page, selector);
        if (found.Count == 0) return $"'{AgentDesktopTools.Clean(selector, 100)}' 에 맞는 요소가 없습니다.";
        var line = HtmlSource.LineNumbers(page.Text);
        var sb = new StringBuilder($"맞는 요소 {found.Count}개");
        int shown = 0;
        for (; shown < found.Count && shown < MaxMatches; shown++)
        {
            var span = SpanOf(page, found[shown]);
            var source = span is null ? found[shown].OuterHtml : page.Text[span.Start..span.End];
            if (source.Length > MaxSnippet) source = source[..MaxSnippet] + "…(잘림)";
            var row = $"\n[{shown}] {(span is not null ? $"줄 {line(span.Start)}" : page.TagOf.ContainsKey(found[shown]) ? "원문에서 끝이 확실하지 않음" : "원문에 없는 요소 (파서가 만듦)")}\n{source}";
            if (sb.Length + row.Length > MaxShown) break;
            sb.Append(row);
        }
        if (shown < found.Count) sb.Append($"\n… 외 {found.Count - shown}개 (더 좁은 선택자를 쓰거나 index 로 고르세요)");
        return sb.ToString();
    }

    static string Set(JsonObject args, EditWorkspace? ws)
    {
        var mode = Str(args, "mode");
        if (mode is not ("replace" or "inner" or "append" or "prepend" or "remove")) throw new ArgumentException("mode 는 replace, inner, append, prepend, remove 중 하나여야 합니다.");
        var selector = Selector(args);
        var html = mode == "remove" ? "" : Text(args, "html").Replace("\r\n", "\n").Replace('\r', '\n');
        var index = Int(args, "index");

        return EditText(ws, Opt(args, "path"), f =>
        {
            var s = f.Text;
            var page = Open(s);
            var e = Pick(page, selector, index);
            var span = SpanOf(page, e) ?? throw new InvalidOperationException(page.TagOf.ContainsKey(e) ? Changed : NoSource);
            bool whole = mode is "replace" or "remove";
            var parent = whole ? e.Parent! : Content(e);
            var context = !whole ? e : e.ParentElement ?? (page.Templates.TryGetValue(parent, out var template) ? template : throw new InvalidOperationException("최상위 <html> 요소는 바꾸거나 지울 수 없습니다."));
            if (!whole && span.ContentStart < 0) throw new InvalidOperationException($"<{e.LocalName}> 은(는) 빈 요소라 안에 내용을 넣을 수 없습니다. replace 를 쓰세요.");
            var nodes = mode == "remove" ? [] : Fragment(html, context, raw: !whole && e.NamespaceUri == NamespaceNames.HtmlUri && HtmlSource.RawText.Contains(e.LocalName));

            string result;
            switch (mode)
            {
                case "replace" or "remove":
                    foreach (var node in nodes) parent.InsertBefore(node, e);
                    parent.RemoveChild(e);
                    result = s[..span.Start] + html + s[span.End..];
                    break;
                case "inner":
                    while (parent.FirstChild is { } old) parent.RemoveChild(old);
                    foreach (var node in nodes) parent.AppendChild(node);
                    result = s[..span.ContentStart] + html + s[span.ContentEnd..];
                    break;
                case "append":
                    foreach (var node in nodes) parent.AppendChild(node);
                    result = s.Insert(span.ContentEnd, html);
                    break;
                default:
                    var first = parent.FirstChild;
                    foreach (var node in nodes) parent.InsertBefore(node, first!);
                    int at = span.ContentStart; // the parser drops a line break right after <pre> and <textarea>: stay behind it
                    if (e.LocalName is "pre" or "textarea" or "listing" && at < s.Length && s[at] == '\n') at++;
                    result = s.Insert(at, html);
                    break;
            }
            Verify(page, result);
            var done = mode switch { "replace" => "요소를 바꿨습니다", "inner" => "안의 내용을 바꿨습니다", "append" => "안의 끝에 넣었습니다", "prepend" => "안의 처음에 넣었습니다", _ => "요소를 지웠습니다" };
            return (result, $"{done}: 줄 {HtmlSource.LineNumbers(s)(span.Start)} <{e.LocalName}>");
        });
    }

    /// <summary>The nodes <paramref name="html"/> makes inside <paramref name="context"/>; refused when its tags do not pair up or the parser would drop one there.</summary>
    static List<INode> Fragment(string html, IElement context, bool raw)
    {
        bool foreign = context.NamespaceUri != NamespaceNames.HtmlUri;
        if (raw)
        {
            if (html.Contains("</" + context.LocalName, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"<{context.LocalName}> 안에는 '</{context.LocalName}' 를 쓸 수 없습니다.");
        }
        else if (!HtmlSource.Balanced(html, foreign))
            throw new ArgumentException("html 의 태그 짝이 맞지 않아 바꾸지 않았습니다. 여는 태그와 닫는 태그, 끝나지 않은 태그·따옴표·주석을 확인하세요.");
        var tags = HtmlSource.Scan(html, foreign).Tags;
        if (tags.Count > MaxTags) throw new ArgumentException("html 이 너무 큽니다.");
        var nodes = Parser().ParseFragment(html, context).ToList();
        if (raw) return nodes;

        var made = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var walk = new Stack<INode>(nodes);
        while (walk.TryPop(out var node))
        {
            if (node is IElement element) made[element.LocalName] = made.GetValueOrDefault(element.LocalName) + 1;
            foreach (var child in Content(node).ChildNodes) walk.Push(child);
        }
        foreach (var group in tags.Where(t => !t.IsEnd).GroupBy(t => t.Name))
            if (made.GetValueOrDefault(group.Key) < group.Count())
                throw new ArgumentException($"<{group.Key}> 은(는) <{context.LocalName}> 안의 그 자리에 올 수 없어 바꾸지 않았습니다.");
        return nodes;
    }

    [GeneratedRegex(@"^[A-Za-z_:][A-Za-z0-9_.:\-]*$")]
    private static partial Regex AttributeName();

    static string SetAttribute(JsonObject args, EditWorkspace? ws)
    {
        var name = Str(args, "name");
        if (!AttributeName().IsMatch(name)) throw new ArgumentException("속성 이름이 올바르지 않습니다 (글자, 숫자, - _ : . 만): " + AgentDesktopTools.Clean(name, 60));
        var value = args["value"] is JsonValue v ? v.ToString().Replace("\r\n", "\n").Replace('\r', '\n') : null;
        var selector = Selector(args);
        var index = Int(args, "index");

        return EditText(ws, Opt(args, "path"), f =>
        {
            var s = f.Text;
            var page = Open(s);
            var e = Pick(page, selector, index);
            if (!page.TagOf.TryGetValue(e, out var i)) throw new InvalidOperationException(NoSource);
            var tag = page.Tags[i];
            var hits = tag.Attrs.Where(a => a.Name == name.ToLowerInvariant()).ToList();
            var known = e.Attributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Name; // svg names keep their case
            var where = $"줄 {HtmlSource.LineNumbers(s)(tag.Start)} <{e.LocalName}>";
            var result = s;

            if (value is null)
            {
                if (hits.Count == 0) return (null, $"{where} 에 {name} 속성이 없어 바꾸지 않았습니다.");
                foreach (var a in Enumerable.Reverse(hits))
                {
                    var glued = a.End < s.Length && !HtmlSource.IsSpace(s[a.End]) && s[a.End] is not ('/' or '>'); // x="1"y="2"
                    result = result[..a.Start] + (glued ? " " : "") + result[a.End..];
                }
                e.RemoveAttribute(known ?? name);
            }
            else
            {
                string Escape(char quote) => quote == '\'' ? value.Replace("&", "&amp;").Replace("'", "&#39;") : value.Replace("&", "&amp;").Replace("\"", "&quot;");
                if (hits.Count == 0)
                {
                    int at = tag.Attrs.Count > 0 ? tag.Attrs[^1].End : tag.Start + 1 + tag.Name.Length;
                    result = s.Insert(at, $" {name}=\"{Escape('"')}\"");
                }
                else if (hits[0] is { Quote: not '\0' } quoted) // the parser uses the first of two
                    result = s[..quoted.ValueStart] + Escape(quoted.Quote) + s[quoted.ValueEnd..];
                else
                    result = s[..hits[0].NameStart] + $"{s[hits[0].NameStart..hits[0].NameEnd]}=\"{Escape('"')}\"" + s[hits[0].End..];
                e.SetAttribute(known ?? name, value);
            }
            Verify(page, result);
            return (result, value is null ? $"{where} 의 {name} 속성을 지웠습니다." : $"{where} 의 {name} 속성을 정했습니다.");
        });
    }

    // ---------- html_check ----------

    protected override Task<string> CheckFileAsync(Located at, EditWorkspace? ws, CancellationToken ct)
    {
        var problems = new List<string>();
        int count = 0;
        void Add(string text) { if (++count <= MaxReported) problems.Add(text); }

        var errors = new List<HtmlErrorEvent>();
        var page = Open(TextFile.Load(at.Physical).Text, e => { if (errors.Count < 1000) errors.Add(e); });
        foreach (var e in errors.OrderBy(e => e.Position.Line).ThenBy(e => e.Position.Column))
            Add($"줄 {e.Position.Line}, 열 {e.Position.Column}: 파서 오류: {e.Message}");

        var line = HtmlSource.LineNumbers(page.Text);
        string Where(IElement e) => page.TagOf.TryGetValue(e, out var i) ? $"줄 {line(page.Tags[i].Start)}: " : "";

        foreach (var same in page.Doc.All.Where(e => !string.IsNullOrEmpty(e.Id)).GroupBy(e => e.Id!, StringComparer.Ordinal).Where(g => g.Count() > 1))
            Add($"중복 id \"{AgentDesktopTools.Clean(same.Key, 60)}\" {same.Count()}곳 ({string.Join(", ", same.Take(10).Select(e => Where(e).TrimEnd(':', ' ')).Where(w => w.Length > 0))})");
        foreach (var img in page.Elements.Where(e => e.LocalName == "img" && !e.HasAttribute("alt")))
            Add($"{Where(img)}alt 가 없는 img {AgentDesktopTools.Clean(img.GetAttribute("src") ?? "", 120)}".TrimEnd());

        var note = "";
        if (page.Doc.QuerySelector("base[href]") is not null) note = "\n<base href> 가 있어 상대 경로는 확인하지 않았습니다.";
        else
        {
            var skipped = new List<string>();
            int unchecked_ = 0;
            foreach (var e in page.Elements)
                foreach (var attribute in (string[])["src", "href"])
                {
                    if (RelativeTarget(e.GetAttribute(attribute)?.Trim() ?? "") is not { } target) continue;
                    var state = CheckLink(ws, at.Logical, target);
                    if (state == LinkState.Missing) Add($"{Where(e)}없는 파일 {AgentDesktopTools.Clean(target, 120)}");
                    else if (state == LinkState.Unchecked && ++unchecked_ <= 10) skipped.Add(Where(e).TrimEnd(':', ' '));
                }
            if (unchecked_ > 0) note = $"\n확인하지 않은 링크 {unchecked_}개 (절대·네트워크 경로이거나 작업 폴더 밖): {string.Join(", ", skipped.Where(w => w.Length > 0).Distinct())}";
        }

        if (count == 0) return Task.FromResult("문제가 없습니다 (파서 오류, 중복 id, img alt, 상대 경로)." + note);
        return Task.FromResult($"문제 {count}개:\n" + string.Join('\n', problems) + (count > problems.Count ? $"\n… 외 {count - problems.Count}개" : "") + note);
    }
}
