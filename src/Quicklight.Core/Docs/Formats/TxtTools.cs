using System.Text.Json.Nodes;
using Quicklight.Core.Ai;
using static Quicklight.Core.Docs.Formats.FormatKit;

namespace Quicklight.Core.Docs.Formats;

/// <summary>Plain text by lines: read with line numbers, replace a range, insert, find and replace. The line logic is <see cref="LineEdits"/>.</summary>
public sealed class TxtTools : IFormatTools
{
    const int PreviewChars = 1200;

    static readonly AgentTool[] All =
    [
        new("txt_read", "Reads a text file with line numbers (1-based), 200 lines or about 4000 characters at a time. Read before editing: line numbers shift after every edit.",
            Schema(new() { ["path"] = Prop("string", "File path (relative to the edit-mode folder; absolute outside edit mode)"), ["from_line"] = Prop("integer", "First line (default 1)"), ["count"] = Prop("integer", "How many lines (default 200)") }, "path"), ToolRisk.Read),
        new("txt_replace_lines", "Replaces lines from_line..to_line (inclusive) of a text file with text (an empty text deletes them). Works on the edit-mode copy.",
            Schema(new() { ["path"] = Prop("string", "File path relative to the edit-mode folder"), ["from_line"] = Prop("integer", "First line to replace"), ["to_line"] = Prop("integer", "Last line to replace"), ["text"] = Prop("string", "New text, any number of lines") }, "path", "from_line", "to_line", "text"), ToolRisk.Write),
        new("txt_insert", "Inserts text after line after_line of a text file (0: at the top, the last line number: at the end). Works on the edit-mode copy.",
            Schema(new() { ["path"] = Prop("string", "File path relative to the edit-mode folder"), ["after_line"] = Prop("integer", "Line to insert after; 0 for the top"), ["text"] = Prop("string", "Text to insert, any number of lines") }, "path", "after_line", "text"), ToolRisk.Write),
        new("txt_find_replace", "Replaces text in a whole text file and says how many places changed. Literal by default; with regex true find is a .NET regular expression (^ and $ per line, $1 in replace). Works on the edit-mode copy.",
            Schema(new()
            {
                ["path"] = Prop("string", "File path relative to the edit-mode folder"), ["find"] = Prop("string", "Text (or regex) to find"), ["replace"] = Prop("string", "Replacement (empty deletes)"),
                ["regex"] = Prop("boolean", "Treat find as a regular expression (default false)"), ["count"] = Prop("integer", "Replace only the first N (default all)"),
            }, "path", "find", "replace"), ToolRisk.Write),
    ];

    public IReadOnlyList<DocFormat> Formats { get; } = [DocFormat.Txt];

    public IReadOnlyList<AgentTool> Tools => All;

    public string Describe(string name, JsonObject args)
    {
        string S(string key) => AgentDesktopTools.Clean(Opt(args, key) ?? "", 60);
        return name switch
        {
            "txt_read" => "텍스트 읽기: " + S("path"),
            "txt_replace_lines" => $"줄 바꾸기: {S("path")} {Int(args, "from_line")}~{Int(args, "to_line")}줄",
            "txt_insert" => $"줄 끼워 넣기: {S("path")} {Int(args, "after_line")}줄 뒤",
            "txt_find_replace" => $"찾아 바꾸기: {S("path")} · '{S("find")}' → '{S("replace")}'",
            _ => name,
        };
    }

    public Task<string> CallAsync(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct) => Task.FromResult(Guard(() => name switch
    {
        "txt_read" => Read(args, ws),
        "txt_replace_lines" => ReplaceLines(args, ws),
        "txt_insert" => Insert(args, ws),
        "txt_find_replace" => FindReplace(args, ws),
        _ => "알 수 없는 도구: " + name,
    }));

    static string Read(JsonObject args, EditWorkspace? ws)
    {
        var file = TextFile.Load(Locate(ws, Str(args, "path")).Physical);
        return LineEdits.Numbered(file.Text, Int(args, "from_line") ?? 1, Math.Clamp(Int(args, "count") ?? 200, 1, 1000));
    }

    static string ReplaceLines(JsonObject args, EditWorkspace? ws)
    {
        int from = RequiredInt(args, "from_line"), to = RequiredInt(args, "to_line");
        var text = Text(args, "text");
        return EditText(ws, Opt(args, "path"), f =>
        {
            var result = LineEdits.ReplaceLines(f.Text, from, to, text);
            int added = text.Length == 0 ? 0 : LineEdits.Lines(text).Count;
            var msg = text.Length == 0 ? $"줄 {from}~{to} 를 지웠습니다 (이제 전체 {LineEdits.LineCount(result)}줄)."
                : $"줄 {from}~{to} 를 바꿨습니다 (이제 전체 {LineEdits.LineCount(result)}줄). 바뀐 곳:\n{LineEdits.Numbered(result, from, added, PreviewChars)}";
            return (result, msg);
        });
    }

    static string Insert(JsonObject args, EditWorkspace? ws)
    {
        int after = RequiredInt(args, "after_line");
        var text = Text(args, "text");
        return EditText(ws, Opt(args, "path"), f =>
        {
            var result = LineEdits.InsertAfter(f.Text, after, text);
            return (result, $"줄 {after} 뒤에 {LineEdits.Lines(text).Count}줄을 넣었습니다 (이제 전체 {LineEdits.LineCount(result)}줄). 넣은 곳:\n{LineEdits.Numbered(result, after + 1, LineEdits.Lines(text).Count, PreviewChars)}");
        });
    }

    static string FindReplace(JsonObject args, EditWorkspace? ws)
    {
        var find = Str(args, "find");
        var replace = Text(args, "replace");
        return EditText(ws, Opt(args, "path"), f =>
        {
            var (result, n) = LineEdits.FindReplace(f.Text, find, replace, Bool(args, "regex"), Int(args, "count"));
            return n == 0 ? (null, "바꾼 개수: 0 (찾지 못해 파일은 그대로입니다)") : (result, $"바꾼 개수: {n}");
        });
    }
}
