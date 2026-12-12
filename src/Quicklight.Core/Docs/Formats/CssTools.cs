using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Css.Dom.Events;
using AngleSharp.Css.Parser;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs.Formats.Code;
using static Quicklight.Core.Docs.Formats.FormatKit;

namespace Quicklight.Core.Docs.Formats;

/// <summary>
/// CSS: the line tools plus css_rules, css_set and css_check (in process, nothing is started, nothing is loaded). Positions and
/// values come from <see cref="CssSource"/>, so css_set changes one declaration (or adds one rule at the end) and every other
/// byte stays. A write is parsed again and dropped unless exactly that declaration changed. AngleSharp.Css only adds its parse
/// errors to css_check.
/// </summary>
public sealed partial class CssTools : CodeTools
{
    const int MaxShown = 4000, MaxRow = 600, MaxRules = 100, MaxReported = 50;
    static readonly DocFormat[] Css = [DocFormat.Css];

    /// <summary>CSS services only, no loader: an @import or url() is never fetched.</summary>
    internal static readonly IBrowsingContext Context = BrowsingContext.New(Configuration.Default.WithCss());

    public CssTools() : base(null, null, null) { }

    protected override string Prefix => "css";

    public override IReadOnlyList<DocFormat> Formats => Css;

    protected override bool CheckStartsProgram => false;

    protected override bool HasRun => false;

    protected override string CheckDescription => "Checks a CSS file: parse errors with line and column, unclosed blocks, unknown @rules and empty rules.";

    protected override IEnumerable<AgentTool> MoreTools =>
    [
        new("css_rules", "Lists the rules of a CSS file with line numbers and declarations (rules inside @media show the condition). With selector, only the rules for it, numbered with the index css_set takes.",
            Schema(new() { ["path"] = Prop("string", "File path (relative to the edit-mode folder; absolute outside edit mode)"), ["selector"] = Prop("string", "Only rules with this selector, e.g. .title") }, "path"), ToolRisk.Read),
        new("css_set", "Sets one declaration in the rule whose selector is exactly this: replaces the whole value (write !important if wanted), adds the property, or removes it when value is left out. No such rule: a new one is appended at the end of the file. Several such rules: give index or media. The rest of the file is not touched. Works on the edit-mode copy.",
            Schema(new()
            {
                ["path"] = Prop("string", "File path relative to the edit-mode folder"), ["selector"] = Prop("string", "The rule's selector, e.g. .a > p"),
                ["property"] = Prop("string", "e.g. color"), ["value"] = Prop("string", "The new value, e.g. #333. Leave out to remove the property"),
                ["index"] = Prop("integer", "Which of several matching rules (0-based, see css_rules)"), ["media"] = Prop("string", "Only the rule inside this @media condition, e.g. (max-width: 600px)"),
            }, "path", "selector", "property"), ToolRisk.Write),
    ];

    protected override string? DescribeMore(string name, JsonObject args)
    {
        string S(string key) => AgentDesktopTools.Clean(Opt(args, key) ?? "", 60);
        return name switch
        {
            "css_rules" => $"CSS 규칙 보기: {S("path")} {S("selector")}".TrimEnd(),
            "css_set" => Opt(args, "value") is null ? $"CSS 속성 지우기: {S("path")} {S("selector")} {{ {S("property")} }}" : $"CSS 바꾸기: {S("path")} {S("selector")} {{ {S("property")}: {S("value")} }}",
            _ => null,
        };
    }

    protected override Task<string>? CallMore(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct) => name switch
    {
        "css_rules" => Task.FromResult(Rules(args, ws)),
        "css_set" => Task.FromResult(Set(args, ws)),
        _ => null,
    };

    static string Row(Func<int, int> line, CssRule rule, int index)
    {
        var row = $"{(index < 0 ? "" : $"[{index}] ")}줄 {line(rule.Start)} · {CssSource.Join(rule.Context, rule.Selector)} "
            + (rule.Decls.Count == 0 ? "{ }" : $"{{ {string.Join("; ", rule.Decls.Select(d => $"{d.Name}: {d.Value}"))} }}");
        return AgentDesktopTools.Clean(row, MaxRow);
    }

    static string Rules(JsonObject args, EditWorkspace? ws)
    {
        var text = TextFile.Load(Locate(ws, Str(args, "path")).Physical).Text;
        var all = CssSource.Parse(text).Rules;
        var want = Opt(args, "selector") is { } s ? CssSource.Normalize(s) : null;
        var rows = new List<(CssRule Rule, int Index)>();
        int index = 0;
        foreach (var rule in all)
        {
            if (want is null) rows.Add((rule, -1));
            else if (rule.Selector == want) rows.Add((rule, index++));
            else if (rule.Selector.Split(',').Contains(want)) rows.Add((rule, -1));
        }
        if (rows.Count == 0) return want is null ? "규칙이 없습니다." : $"'{AgentDesktopTools.Clean(want, 100)}' 규칙이 없습니다.";
        var sb = new StringBuilder($"규칙 {rows.Count}개");
        var line = HtmlSource.LineNumbers(text);
        int shown = 0;
        for (; shown < rows.Count && shown < MaxRules; shown++)
        {
            var row = Row(line, rows[shown].Rule, rows[shown].Index);
            if (sb.Length + row.Length >= MaxShown) break;
            sb.Append('\n').Append(row);
        }
        if (shown < rows.Count) sb.Append($"\n… 외 {rows.Count - shown}개 (selector 로 좁히거나 css_read 로 줄을 읽으세요)");
        return sb.ToString();
    }

    // ---------- css_set ----------

    [GeneratedRegex(@"^(--[^\s:;{}()\[\]'""\\/]+|-?[A-Za-z_][A-Za-z0-9_-]*)$")]
    private static partial Regex PropertyName();

    [GeneratedRegex(@"!\s*important$", RegexOptions.IgnoreCase)]
    private static partial Regex Important();

    [GeneratedRegex(@"^([ \t]|/\*[^\n]*?\*/)*$")]
    private static partial Regex OnlyTrivia();

    static string Set(JsonObject args, EditWorkspace? ws)
    {
        var selector = Str(args, "selector").Trim();
        var want = CssSource.Normalize(selector);
        var property = Str(args, "property").Trim();
        if (!PropertyName().IsMatch(property)) throw new ArgumentException("속성 이름이 올바르지 않습니다: " + AgentDesktopTools.Clean(property, 60));
        var value = args["value"] is JsonValue v ? LineEdits.Normalize(v.ToString()).Trim().TrimEnd(';').TrimEnd() : null;
        if (value is "") value = null;
        var media = Opt(args, "media")?.Trim() is { } m ? CssSource.Normalize(m.StartsWith('@') ? m : "@media " + m) : null;
        var index = Int(args, "index");
        var same = property.StartsWith("--") ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var shown = AgentDesktopTools.Clean(want, 100);

        return EditText(ws, Opt(args, "path"), f =>
        {
            var s = f.Text;
            var sheet = CssSource.Parse(s);
            var line = HtmlSource.LineNumbers(s);
            var found = sheet.Rules.Where(r => r.Selector == want && (media is null || r.Context == media)).ToList();
            var unit = JsonTools.IndentOf(s) is { Length: > 0 } indent ? indent : "  ";
            var shape = Shape(sheet);
            string result, done;

            if (found.Count == 0)
            {
                if (media is not null)
                    throw new ArgumentException($"{media} 안에 '{shown}' 규칙이 없습니다. 새 규칙은 파일 끝(조건 밖)에만 만듭니다.");
                if (index is not null) throw new ArgumentException($"index {index} 가 범위를 벗어났습니다: '{shown}' 규칙이 없습니다.");
                if (value is null) return (null, $"'{shown}' 규칙이 없습니다. 바꾸지 않았습니다.");
                if (selector.StartsWith('@')) throw new ArgumentException("@규칙은 새로 만들 수 없습니다. css_insert 로 넣으세요.");
                var rule = $"{selector} {{\n{unit}{property}: {value};\n}}";
                result = s.Length == 0 ? rule : s.EndsWith('\n') ? s + "\n" + rule + "\n" : s + "\n\n" + rule;
                shape.Add(("", want, true, [(property, value)]));
                done = $"새 규칙을 파일 끝에 만들었습니다: {shown} {{ {property}: {value} }}";
            }
            else
            {
                if (index is null && found.Count > 1)
                    throw new ArgumentException($"'{shown}' 규칙이 {found.Count}개입니다. index(0부터) 나 media 로 고르세요:\n" + string.Join('\n', found.Take(20).Select((r, i) => Row(line, r, i))));
                int at = index ?? 0;
                if (at < 0 || at >= found.Count) throw new ArgumentException($"index {at} 가 범위를 벗어났습니다 (0~{found.Count - 1}).");
                var rule = found[at];
                if (rule.Close < 0) throw new InvalidOperationException("규칙의 '{' 가 닫히지 않아 바꾸지 않았습니다. css_check 로 확인하세요.");
                var decls = shape[sheet.Rules.IndexOf(rule)].Decls;
                var hits = rule.Decls.Where(d => d.Name.Equals(property, same)).ToList();
                var where = $"줄 {line(rule.Start)} {shown}";

                if (value is null)
                {
                    if (hits.Count == 0) return (null, $"{where} 에 {property} 속성이 없어 바꾸지 않았습니다.");
                    result = s;
                    foreach (var d in Enumerable.Reverse(hits)) result = Remove(result, d);
                    decls.RemoveAll(d => d.Name.Equals(property, same));
                    done = $"{where} 에서 {property} 를 지웠습니다.";
                }
                else if (hits.Count > 0)
                {
                    var target = hits.LastOrDefault(d => Important().IsMatch(d.Value)) ?? hits[^1]; // the one that applies
                    result = s[..target.ValueStart] + value + s[target.ValueEnd..];
                    decls[rule.Decls.IndexOf(target)] = (target.Name, value);
                    done = $"{where}: {property} 를 '{AgentDesktopTools.Clean(target.Value, 100)}' 에서 '{AgentDesktopTools.Clean(value, 100)}' 로 바꿨습니다.";
                }
                else
                {
                    result = Add(s, rule, property, value, unit);
                    decls.Add((property, value));
                    done = $"{where} 에 {property}: {AgentDesktopTools.Clean(value, 100)} 를 더했습니다.";
                }
            }

            var after = CssSource.Parse(result);
            if (after.Problems.Count > sheet.Problems.Count || Signature(Shape(after)) != Signature(shape))
                throw new InvalidOperationException("바꾸면 CSS 구조가 깨져 바꾸지 않았습니다(값이나 선택자의 따옴표·괄호·';'·'{ }'·주석, 또는 파일의 닫히지 않은 부분). css_check 로 확인하거나 css_replace_lines 를 쓰세요.");
            return (result, done);
        });
    }

    static List<(string Context, string Selector, bool Closed, List<(string Name, string Value)> Decls)> Shape(CssSource sheet) =>
        sheet.Rules.Select(r => (r.Context, r.Selector, r.Close >= 0, r.Decls.Select(d => (d.Name, d.Value)).ToList())).ToList();

    static string Signature(List<(string Context, string Selector, bool Closed, List<(string Name, string Value)> Decls)> shape) =>
        string.Join('\u0001', shape.Select(r => $"{r.Context}\u0002{r.Selector}\u0002{r.Closed}\u0002{string.Join('\u0003', r.Decls.Select(d => d.Name + "\u0004" + d.Value))}"));

    static int LineStart(string s, int at) => s.LastIndexOf('\n', at) + 1;

    /// <summary>A declaration alone on its line takes the line with it.</summary>
    static string Remove(string s, CssDecl d)
    {
        int from = LineStart(s, d.Start), to = d.End, end = s.IndexOf('\n', to);
        if (end >= 0 && string.IsNullOrWhiteSpace(s[from..d.Start]) && string.IsNullOrWhiteSpace(s[to..end])) return s.Remove(from, end + 1 - from);
        while (to < s.Length && s[to] is ' ' or '\t') to++;
        return s.Remove(d.Start, to - d.Start);
    }

    /// <summary>A new last declaration, written the way the block is (one line, or a line of its own).</summary>
    static string Add(string s, CssRule rule, string property, string value, string unit)
    {
        var decl = $"{property}: {value};";
        var last = rule.Decls.LastOrDefault();
        bool lines = s.AsSpan(rule.Open, rule.Close - rule.Open).Contains('\n');
        if (last is null)
        {
            var braceLine = s[LineStart(s, rule.Open)..rule.Open];
            var indent = braceLine[..(braceLine.Length - braceLine.TrimStart().Length)] + unit;
            return s.Insert(rule.Open + 1, lines ? "\n" + indent + decl : " " + decl + (rule.Open + 1 == rule.Close ? " " : ""));
        }
        bool ended = last.End > last.ValueEnd;
        if (!lines) return ended ? s.Insert(last.End, " " + decl) : s.Insert(last.ValueEnd, $"; {property}: {value}");

        var before = s[LineStart(s, last.Start)..last.Start];
        var own = string.IsNullOrWhiteSpace(before) ? before : unit;
        int at = last.End, eol = s.IndexOf('\n', at);
        if (eol >= 0 && eol < rule.Close && OnlyTrivia().IsMatch(s[at..eol])) at = eol; // a comment after the last one stays with it
        s = s.Insert(at, "\n" + own + decl);
        return ended ? s : s.Insert(last.ValueEnd, ";");
    }

    // ---------- css_check ----------

    protected override Task<string> CheckAsync(string fullPath, EditWorkspace? ws, CancellationToken ct)
    {
        var text = TextFile.Load(fullPath).Text;
        var sheet = CssSource.Parse(text);
        var line = HtmlSource.LineNumbers(text);
        var problems = new List<(int Line, int Column, string Text)>();
        foreach (var (at, message) in sheet.Problems)
        {
            int number = line(at), column = at - LineStart(text, at) + 1;
            problems.Add((number, column, $"줄 {number}, 열 {column}: {message}"));
        }
        foreach (var rule in sheet.Rules)
            if (rule.Close >= 0 && rule.Decls.Count == 0 && string.IsNullOrWhiteSpace(Comments().Replace(text[(rule.Open + 1)..rule.Close], "")))
                problems.Add((line(rule.Start), 0, $"줄 {line(rule.Start)}: 빈 규칙 {AgentDesktopTools.Clean(rule.Selector, 100)}"));

        var parser = new CssParser(new CssParserOptions { IsIncludingUnknownDeclarations = true, IsIncludingUnknownRules = true }, Context);
        parser.Error += (_, e) =>
        {
            if (e is CssErrorEvent error && problems.Count < 1000)
                problems.Add((error.Position.Line, error.Position.Column, $"줄 {error.Position.Line}, 열 {error.Position.Column}: CSS 파서 오류: {error.Message}"));
        };
        parser.ParseStyleSheet(text);

        if (problems.Count == 0) return Task.FromResult($"문제가 없습니다 (규칙 {sheet.Rules.Count}개).");
        var shown = problems.OrderBy(p => p.Line).ThenBy(p => p.Column).Select(p => p.Text).Take(MaxReported);
        return Task.FromResult($"문제 {problems.Count}개:\n" + string.Join('\n', shown) + (problems.Count > MaxReported ? $"\n… 외 {problems.Count - MaxReported}개" : ""));
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();
}
