using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Quicklight.Core.Ai;
using static Quicklight.Core.Docs.Formats.FormatKit;

namespace Quicklight.Core.Docs.Formats;

/// <summary>Markdown: the txt_* tools by lines plus outline, section edit, table insert and a check of heading levels and relative links. Only ATX headings (# …) count.</summary>
public sealed partial class MarkdownTools : IFormatTools
{
    const int MaxTableRows = 500, MaxTableColumns = 50, MaxReported = 50;

    readonly TxtTools _txt = new();
    readonly AgentTool[] _tools;

    public MarkdownTools()
    {
        _tools =
        [
            .. _txt.Tools,
            new("md_outline", "Lists the headings of a Markdown file with their level and line number (fenced code is skipped).",
                Schema(new() { ["path"] = Prop("string", "File path (relative to the edit-mode folder; absolute outside edit mode)") }, "path"), ToolRisk.Read),
            new("md_edit_section", "Replaces the body of the section under a heading (everything up to the next heading of the same or a higher level, subsections included) with text. The heading line stays; to rename it begin text with the new heading line of the same level. Works on the edit-mode copy.",
                Schema(new() { ["path"] = Prop("string", "File path relative to the edit-mode folder"), ["heading"] = Prop("string", "The heading's text, e.g. 개요 or '## 개요' to name the level too"), ["text"] = Prop("string", "The new body (Markdown)") }, "path", "heading", "text"), ToolRisk.Write),
            new("md_insert_table", "Inserts a Markdown table after a line. rows is an array of rows, each an array of strings; the first row is the header. Works on the edit-mode copy.",
                Schema(new()
                {
                    ["path"] = Prop("string", "File path relative to the edit-mode folder"), ["after_line"] = Prop("integer", "Line to insert after; 0 for the top"),
                    ["rows"] = new JsonObject { ["type"] = "array", ["description"] = "Rows; the first is the header", ["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } } },
                }, "path", "after_line", "rows"), ToolRisk.Write),
            new("md_check", "Checks a Markdown file: heading levels that skip a level, and relative links and images whose file does not exist.",
                Schema(new() { ["path"] = Prop("string", "File path (relative to the edit-mode folder; absolute outside edit mode)") }, "path"), ToolRisk.Read),
        ];
    }

    public IReadOnlyList<DocFormat> Formats { get; } = [DocFormat.Markdown];

    public IReadOnlyList<AgentTool> Tools => _tools;

    public string Describe(string name, JsonObject args) => name switch
    {
        "md_outline" => "Markdown 제목 보기: " + AgentDesktopTools.Clean(Opt(args, "path") ?? "", 60),
        "md_edit_section" => $"Markdown 절 바꾸기: {AgentDesktopTools.Clean(Opt(args, "path") ?? "", 60)} · {AgentDesktopTools.Clean(Opt(args, "heading") ?? "", 60)}",
        "md_insert_table" => $"Markdown 표 넣기: {AgentDesktopTools.Clean(Opt(args, "path") ?? "", 60)} {Int(args, "after_line")}줄 뒤",
        "md_check" => "Markdown 검사: " + AgentDesktopTools.Clean(Opt(args, "path") ?? "", 60),
        _ => _txt.Describe(name, args),
    };

    public Task<string> CallAsync(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct) => name switch
    {
        "md_outline" => Task.FromResult(Guard(() => Outline(args, ws))),
        "md_edit_section" => Task.FromResult(Guard(() => EditSection(args, ws))),
        "md_insert_table" => Task.FromResult(Guard(() => InsertTable(args, ws))),
        "md_check" => Task.FromResult(Guard(() => Check(args, ws))),
        _ => _txt.CallAsync(name, args, ws, ct),
    };

    // ---------- structure ----------

    sealed record Heading(int Level, string Title, int Line);

    [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})(.*)$")]
    private static partial Regex FenceOpen();

    [GeneratedRegex(@"^ {0,3}(#{1,6})(?:[ \t]+(.*?))?[ \t]*$")]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"[ \t]+#+$")]
    private static partial Regex ClosingHashes();

    /// <summary>Per line: inside a fenced code block (fences included) or the YAML front matter, where # and [..](..) mean nothing.</summary>
    static bool[] CodeLines(List<string> lines)
    {
        var code = new bool[lines.Count];
        int start = 0;
        if (lines.Count > 0 && lines[0].TrimEnd() == "---")
            for (int j = 1; j < lines.Count; j++)
                if (lines[j].TrimEnd() is "---" or "...") { for (int k = 0; k <= j; k++) code[k] = true; start = j + 1; break; }
        char fence = '\0';
        int fenceLen = 0;
        for (int i = start; i < lines.Count; i++)
        {
            var m = FenceOpen().Match(lines[i]);
            if (fence != '\0')
            {
                code[i] = true;
                var run = m.Success ? m.Groups[1].Value : "";
                if (run.Length >= fenceLen && run[0] == fence && m.Groups[2].Value.Trim().Length == 0) fence = '\0';
            }
            else if (m.Success && !(m.Groups[1].Value[0] == '`' && m.Groups[2].Value.Contains('`')))
            {
                code[i] = true;
                (fence, fenceLen) = (m.Groups[1].Value[0], m.Groups[1].Value.Length);
            }
        }
        return code;
    }

    static List<Heading> Headings(List<string> lines, bool[] code)
    {
        var found = new List<Heading>();
        for (int i = 0; i < lines.Count; i++)
        {
            if (code[i] || AtxHeading().Match(lines[i]) is not { Success: true } m) continue;
            found.Add(new(m.Groups[1].Length, ClosingHashes().Replace(m.Groups[2].Value, "").Trim(), i + 1));
        }
        return found;
    }

    // ---------- tools ----------

    static string Outline(JsonObject args, EditWorkspace? ws)
    {
        var lines = LineEdits.Lines(TextFile.Load(Locate(ws, Str(args, "path")).Physical).Text);
        var headings = Headings(lines, CodeLines(lines));
        if (headings.Count == 0) return $"제목이 없습니다 (전체 {lines.Count}줄).";
        var sb = new StringBuilder($"제목 {headings.Count}개 (전체 {lines.Count}줄)\n");
        foreach (var h in headings.Take(300)) sb.Append(h.Line).Append('\t').Append('#', h.Level).Append(' ').AppendLine(h.Title);
        if (headings.Count > 300) sb.AppendLine("… 외 " + (headings.Count - 300) + "개");
        return sb.ToString().TrimEnd();
    }

    static string EditSection(JsonObject args, EditWorkspace? ws)
    {
        var want = Str(args, "heading").Trim();
        var text = Text(args, "text");
        return EditText(ws, Opt(args, "path"), f =>
        {
            var lines = LineEdits.Lines(f.Text);
            var headings = Headings(lines, CodeLines(lines));
            var named = AtxHeading().Match(want);
            int level = named.Success ? named.Groups[1].Length : 0;
            var title = (named.Success ? ClosingHashes().Replace(named.Groups[2].Value, "") : want).Trim();
            var hits = headings.Where(h => h.Title.Equals(title, StringComparison.OrdinalIgnoreCase) && (level == 0 || h.Level == level)).ToList();
            if (hits.Count == 0)
                throw new ArgumentException($"'{want}' 제목이 없습니다. 있는 제목: " + string.Join(" / ", headings.Take(20).Select(h => $"{h.Line}줄 {new string('#', h.Level)} {h.Title}")));
            if (hits.Count > 1)
                throw new ArgumentException($"'{want}' 제목이 {hits.Count}개입니다 ({string.Join(", ", hits.Select(h => h.Line + "줄"))}). '## 제목' 처럼 단계까지 쓰거나 txt_replace_lines 로 줄을 정하세요.");
            var h = hits[0];
            int end = headings.FirstOrDefault(x => x.Line > h.Line && x.Level <= h.Level)?.Line - 1 ?? lines.Count;
            bool hasNext = end < lines.Count;
            int last = end;
            while (last > h.Line && string.IsNullOrWhiteSpace(lines[last - 1])) last--; // the blank lines before the next heading stay
            var body = LineEdits.Lines(text.Trim('\r', '\n'));
            var retitled = body.Count > 0 && AtxHeading().Match(body[0]) is { Success: true } first && first.Groups[1].Length <= h.Level;
            var part = retitled ? body : body.Count == 0 ? [] : new List<string> { "" }.Concat(body).ToList();
            if (hasNext && end == last && part.Count > 0) part.Add("");
            int from = retitled ? h.Line : h.Line + 1;
            var replacement = part.Count == 0 ? "" : string.Join('\n', part) + "\n";
            string result;
            if (from > last) result = replacement.Length == 0 ? f.Text : LineEdits.InsertAfter(f.Text, from - 1, replacement);
            else result = LineEdits.ReplaceLines(f.Text, from, last, replacement);
            var shownTo = LineEdits.LineCount(result) - (lines.Count - end);
            return (result, $"'{h.Title}' 절을 바꿨습니다 (이제 전체 {LineEdits.LineCount(result)}줄). 바뀐 곳:\n{LineEdits.Numbered(result, h.Line, Math.Max(1, shownTo - h.Line + 1), 1500)}");
        });
    }

    static string InsertTable(JsonObject args, EditWorkspace? ws)
    {
        int after = RequiredInt(args, "after_line");
        if (args["rows"] is not JsonArray { Count: > 0 } rows) throw new ArgumentException("'rows'(문자열 배열의 배열, 첫 줄이 머리)가 필요합니다.");
        if (rows.Count > MaxTableRows) throw new ArgumentException($"표는 {MaxTableRows}줄까지입니다.");
        var grid = rows.Select(r => r is JsonArray a ? a.Select(c => Cell(c?.ToString() ?? "")).ToList() : throw new ArgumentException("rows 의 각 줄은 배열이어야 합니다.")).ToList();
        int cols = grid.Max(r => r.Count);
        if (cols == 0 || cols > MaxTableColumns) throw new ArgumentException($"표의 열은 1~{MaxTableColumns}개여야 합니다.");
        string Row(List<string> r) => "| " + string.Join(" | ", Enumerable.Range(0, cols).Select(i => i < r.Count ? r[i] : "")) + " |";
        var table = new List<string> { Row(grid[0]), "| " + string.Join(" | ", Enumerable.Repeat("---", cols)) + " |" };
        table.AddRange(grid.Skip(1).Select(Row));
        return EditText(ws, Opt(args, "path"), f =>
        {
            var lines = LineEdits.Lines(f.Text);
            if (after < 0 || after > lines.Count) throw new ArgumentException($"삽입 위치(줄 {after})가 범위를 벗어났습니다: 0~{lines.Count} 사이여야 합니다.");
            var part = new List<string>(table);
            if (after > 0 && !string.IsNullOrWhiteSpace(lines[after - 1])) part.Insert(0, ""); // a table needs a blank line before and after
            if (after < lines.Count && !string.IsNullOrWhiteSpace(lines[after])) part.Add("");
            var result = LineEdits.InsertAfter(f.Text, after, string.Join('\n', part) + "\n");
            return (result, $"줄 {after} 뒤에 표({grid.Count}줄 x {cols}열)를 넣었습니다 (이제 전체 {LineEdits.LineCount(result)}줄).");
        });
    }

    static string Cell(string s) => s.Replace("\r\n", "\n").Replace("\n", "<br>").Replace("|", "\\|").Trim();

    // ---------- check ----------

    [GeneratedRegex(@"(!?)\[(?:[^\]\\]|\\.)*\]\((<[^>]*>|[^)\s]*)(?:\s+(?:""[^""]*""|'[^']*'))?\)")]
    private static partial Regex InlineLink();

    [GeneratedRegex(@"^ {0,3}\[[^\]]+\]:\s*(<[^>]*>|\S+)")]
    private static partial Regex LinkDefinition();

    [GeneratedRegex(@"`+[^`]*`+")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"^(?:[A-Za-z][A-Za-z0-9+.\-]*:|//|/|#)")]
    private static partial Regex NotRelative();

    static string Check(JsonObject args, EditWorkspace? ws)
    {
        var at = Locate(ws, Str(args, "path"));
        var lines = LineEdits.Lines(TextFile.Load(at.Physical).Text);
        var code = CodeLines(lines);
        var problems = new List<string>();
        var headings = Headings(lines, code);
        for (int i = 1; i < headings.Count; i++)
            if (headings[i].Level > headings[i - 1].Level + 1)
                problems.Add($"줄 {headings[i].Line}: 제목 단계를 건너뜀 ({new string('#', headings[i - 1].Level)} → {new string('#', headings[i].Level)} \"{headings[i].Title}\")");
        int skipped = problems.Count;
        var notChecked = new List<int>();
        for (int i = 0; i < lines.Count; i++)
        {
            if (code[i]) continue;
            var line = CodeSpan().Replace(lines[i], "");
            var links = InlineLink().Matches(line).Select(m => (Target: m.Groups[2].Value, Image: m.Groups[1].Length > 0))
                .Concat(LinkDefinition().Matches(line).Select(m => (Target: m.Groups[1].Value, Image: false)));
            foreach (var (raw, image) in links)
            {
                var target = raw.Trim('<', '>').Trim();
                if (target.Length == 0 || NotRelative().IsMatch(target)) continue;
                int cut = target.IndexOfAny(['#', '?']);
                if (cut >= 0) target = target[..cut];
                try { target = Uri.UnescapeDataString(target); } catch (UriFormatException) { }
                if (target.Length == 0) continue;
                var state = FormatKit.CheckLink(ws, at.Logical, target);
                if (state == FormatKit.LinkState.Unchecked) { notChecked.Add(i + 1); continue; }
                if (state == FormatKit.LinkState.Exists) continue;
                problems.Add($"줄 {i + 1}: 없는 {(image ? "그림" : "링크")} 경로 {AgentDesktopTools.Clean(target, 120)}");
            }
        }
        var note = notChecked.Count == 0 ? "" : $"\n확인하지 않은 링크 {notChecked.Count}개 (절대·네트워크 경로이거나 작업 폴더 밖): 줄 {string.Join(", ", notChecked.Distinct().Take(10))}";
        if (problems.Count == 0) return "문제가 없습니다 (제목 단계, 상대 링크·그림 경로)." + note;
        var shown = problems.Take(MaxReported).ToList();
        return $"제목 단계 건너뜀 {skipped}개, 깨진 링크·그림 {problems.Count - skipped}개:\n" + string.Join('\n', shown) + (problems.Count > shown.Count ? $"\n… 외 {problems.Count - shown.Count}개" : "") + note;
    }
}
