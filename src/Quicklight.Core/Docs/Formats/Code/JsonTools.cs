using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Quicklight.Core.Ai;
using static Quicklight.Core.Docs.Formats.FormatKit;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>
/// JSON: the line tools plus json_get/json_set/json_delete by JSON Pointer (RFC 6901), json_format and json_check (in process,
/// nothing is started). Comments, trailing commas and duplicate keys are errors, reported with a line and column; a file
/// with one is never rewritten. Writing keeps key order, the indent (2, 4, tab or one line, as the file had it), line
/// endings, BOM, encoding and final line break; numbers keep their text (12345678901234567890 and 1.0 stay as they are).
/// A write prints the whole document again, so spacing that differs from the indent style is made uniform.
/// </summary>
public sealed class JsonTools : CodeTools
{
    const int MaxShown = 4000;
    static readonly DocFormat[] Json = [DocFormat.Json];
    static readonly JsonSerializerOptions Out = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }; // Korean stays Korean

    public JsonTools() : base(null, null, null) { }

    protected override string Prefix => "json";

    public override IReadOnlyList<DocFormat> Formats => Json;

    protected override bool CheckStartsProgram => false;

    protected override bool HasRun => false;

    protected override string CheckDescription => "Checks that a JSON file is valid (no comments, trailing commas or duplicate keys) and gives the line and column of the first error.";

    static JsonObject PathProp(bool write) => Prop("string", write ? "File path relative to the edit-mode folder" : "File path (relative to the edit-mode folder; absolute outside edit mode)");
    static JsonObject PointerProp => Prop("string", "JSON Pointer (RFC 6901): \"\" is the whole document, /a/0/b; ~1 is '/', ~0 is '~' inside a key");

    protected override IEnumerable<AgentTool> MoreTools =>
    [
        new("json_get", "Reads the value at a JSON Pointer in a JSON file.",
            Schema(new() { ["path"] = PathProp(false), ["pointer"] = PointerProp }, "path", "pointer"), ToolRisk.Read),
        new("json_set", "Sets the value at a JSON Pointer: replaces it, adds a missing key to an object, or appends to an array (index = length, or -). value_json is JSON text (a string needs its quotes). Keeps the file's indent and key order. Works on the edit-mode copy.",
            Schema(new() { ["path"] = PathProp(true), ["pointer"] = PointerProp, ["value_json"] = Prop("string", "The new value as JSON, e.g. 3, \"text\", {\"a\": [1, 2]}") }, "path", "pointer", "value_json"), ToolRisk.Write),
        new("json_delete", "Deletes the key or array item at a JSON Pointer. Works on the edit-mode copy.",
            Schema(new() { ["path"] = PathProp(true), ["pointer"] = PointerProp }, "path", "pointer"), ToolRisk.Write),
        new("json_format", "Re-indents a JSON file: indent 2, 4, \"tab\" or 0 (one line); without indent the file's own. Works on the edit-mode copy.",
            Schema(new() { ["path"] = PathProp(true), ["indent"] = Prop("string", "2, 4, tab or 0") }, "path"), ToolRisk.Write),
    ];

    protected override string? DescribeMore(string name, JsonObject args)
    {
        string S(string key) => AgentDesktopTools.Clean(Opt(args, key) ?? "", 60);
        return name switch
        {
            "json_get" => $"JSON 값 읽기: {S("path")} {S("pointer")}",
            "json_set" => $"JSON 값 바꾸기: {S("path")} {S("pointer")} = {S("value_json")}",
            "json_delete" => $"JSON 값 지우기: {S("path")} {S("pointer")}",
            "json_format" => $"JSON 정리: {S("path")}",
            _ => null,
        };
    }

    protected override Task<string>? CallMore(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct) => name switch
    {
        "json_get" => Task.FromResult(Get(args, ws)),
        "json_set" => Task.FromResult(Set(args, ws)),
        "json_delete" => Task.FromResult(Delete(args, ws)),
        "json_format" => Task.FromResult(Format(args, ws)),
        _ => null,
    };

    protected override Task<string> CheckAsync(string fullPath, EditWorkspace? ws, CancellationToken ct)
    {
        var text = TextFile.Load(fullPath).Text;
        if (Problem(text) is { } problem) return Task.FromResult("JSON 오류: " + problem);
        var root = JsonNode.Parse(text);
        var top = root switch { JsonObject o => $"객체, 키 {o.Count}개", JsonArray a => $"배열, 항목 {a.Count}개", null => "null", _ => "값" };
        return Task.FromResult($"올바른 JSON 입니다 (최상위: {top}).");
    }

    // ---------- tools ----------

    static string Get(JsonObject args, EditWorkspace? ws)
    {
        var pointer = Text(args, "pointer");
        var root = Load(TextFile.Load(Locate(ws, Str(args, "path")).Physical).Text, "파일");
        var shown = Print(At(root, Tokens(pointer), pointer), "  ");
        return shown.Length > MaxShown ? shown[..MaxShown] + "\n…(잘림. 더 깊은 pointer 로 나눠 읽으세요)" : shown;
    }

    static string Set(JsonObject args, EditWorkspace? ws)
    {
        var pointer = Text(args, "pointer");
        var value = Load(Text(args, "value_json"), "value_json");
        return EditText(ws, Opt(args, "path"), f =>
        {
            var root = Load(f.Text, "파일");
            var tokens = Tokens(pointer);
            string done;
            if (tokens.Length == 0) { root = value; done = "문서 전체를 바꿨습니다"; }
            else
            {
                var key = tokens[^1];
                switch (At(root, tokens[..^1], pointer))
                {
                    case JsonObject o:
                        done = o.ContainsKey(key) ? "값을 바꿨습니다" : "키를 더했습니다";
                        o[key] = value;
                        break;
                    case JsonArray a:
                        int i = key == "-" ? a.Count : Index(key, pointer);
                        if (i < a.Count) { a[i] = value; done = "값을 바꿨습니다"; }
                        else if (i == a.Count) { a.Add(value); done = $"배열 끝({i}번)에 더했습니다"; }
                        else throw new ArgumentException($"배열 번호 {i} 가 범위를 벗어났습니다 (항목 {a.Count}개, 끝에 더하려면 {a.Count} 또는 -): {pointer}");
                        break;
                    default: throw new ArgumentException($"객체나 배열이 아닌 값 아래에는 쓸 수 없습니다: {pointer}");
                }
            }
            return (Write(root, f.Text), $"{done}: {(pointer.Length == 0 ? "(문서 전체)" : pointer)}");
        });
    }

    static string Delete(JsonObject args, EditWorkspace? ws)
    {
        var pointer = Text(args, "pointer");
        var tokens = Tokens(pointer);
        if (tokens.Length == 0) throw new ArgumentException("문서 전체는 지울 수 없습니다.");
        return EditText(ws, Opt(args, "path"), f =>
        {
            var root = Load(f.Text, "파일");
            var key = tokens[^1];
            switch (At(root, tokens[..^1], pointer))
            {
                case JsonObject o:
                    if (!o.Remove(key)) throw new ArgumentException("없는 키입니다: " + pointer);
                    break;
                case JsonArray a:
                    int i = Index(key, pointer);
                    if (i >= a.Count) throw new ArgumentException($"배열 번호 {i} 가 범위를 벗어났습니다 (항목 {a.Count}개): {pointer}");
                    a.RemoveAt(i);
                    break;
                default: throw new ArgumentException("객체나 배열이 아닌 값 아래는 지울 수 없습니다: " + pointer);
            }
            return (Write(root, f.Text), "지웠습니다: " + pointer);
        });
    }

    static string Format(JsonObject args, EditWorkspace? ws)
    {
        string? indent = Opt(args, "indent") is "tab" or "\t" ? "\t"
            : Int(args, "indent") is { } n ? (n is >= 0 and <= 8 ? new string(' ', n) : throw new ArgumentException("indent 는 0~8 이나 tab 이어야 합니다."))
            : Opt(args, "indent") is { } other ? throw new ArgumentException("indent 는 0~8 이나 tab 이어야 합니다: " + other) : null;
        return EditText(ws, Opt(args, "path"), f =>
        {
            var used = indent ?? IndentOf(f.Text);
            var text = Write(Load(f.Text, "파일"), f.Text, used);
            var shape = used switch { "" => "한 줄", "\t" => "탭", _ => $"{used.Length}칸" };
            return text == f.Text ? (null, $"이미 그 모양이라 바꾸지 않았습니다 (들여쓰기: {shape}).") : (text, $"정리했습니다 (들여쓰기: {shape}).");
        });
    }

    // ---------- reading ----------

    /// <summary>The document, after <see cref="Problem"/> found nothing wrong (InvalidDataException with the line and column otherwise).</summary>
    static JsonNode? Load(string text, string what) =>
        Problem(text) is { } problem ? throw new InvalidDataException($"{what}이(가) 올바른 JSON 이 아닙니다: {problem}") : JsonNode.Parse(text);

    /// <summary>"줄 L, 열 C: …" for the first error (comment, trailing comma, duplicate key, anything else), or null. Columns count characters, so Korean counts one each.</summary>
    internal static string? Problem(string text)
    {
        var utf8 = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
        var keys = new Stack<HashSet<string>?>();
        try
        {
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject: keys.Push(new(StringComparer.Ordinal)); break;
                    case JsonTokenType.StartArray: keys.Push(null); break;
                    case JsonTokenType.EndObject or JsonTokenType.EndArray: keys.Pop(); break;
                    case JsonTokenType.PropertyName:
                        var key = reader.GetString()!;
                        if (!keys.Peek()!.Add(key)) return $"{Position(utf8, (int)reader.TokenStartIndex)}: 같은 키 \"{AgentDesktopTools.Clean(key, 60)}\" 가 두 번 있습니다";
                        break;
                }
            }
            return reader.TokenType == JsonTokenType.None ? "줄 1, 열 1: 비어 있습니다" : null;
        }
        catch (JsonException ex) when (ex.LineNumber is { } line && ex.BytePositionInLine is { } col)
        {
            var message = ex.Message;
            int cut = message.IndexOf(" LineNumber:", StringComparison.Ordinal);
            return $"줄 {line + 1}, 열 {Column(utf8, LineStart(utf8, line), (int)col)}: {(cut > 0 ? message[..cut] : message)}";
        }
    }

    static string Position(byte[] utf8, int offset)
    {
        int line = 0, start = 0;
        for (int i = 0; i < offset; i++) if (utf8[i] == '\n') { line++; start = i + 1; }
        return $"줄 {line + 1}, 열 {Column(utf8, start, offset - start)}";
    }

    static int LineStart(byte[] utf8, long line)
    {
        int start = 0;
        for (int i = 0; i < utf8.Length && line > 0; i++) if (utf8[i] == '\n') { line--; start = i + 1; }
        return start;
    }

    /// <summary>1-based character column of the byte <paramref name="bytes"/> bytes after <paramref name="start"/>.</summary>
    static int Column(byte[] utf8, int start, int bytes) => Encoding.UTF8.GetCharCount(utf8, start, Math.Clamp(bytes, 0, utf8.Length - start)) + 1;

    // ---------- pointers ----------

    static string[] Tokens(string pointer)
    {
        if (pointer.Length == 0) return [];
        if (pointer[0] != '/') throw new ArgumentException($"JSON Pointer 는 '/' 로 시작해야 합니다 (문서 전체는 빈 문자열): {pointer}");
        return [.. pointer[1..].Split('/').Select(t => Unescape(t, pointer))];
    }

    static string Unescape(string token, string pointer)
    {
        var sb = new StringBuilder(token.Length);
        for (int i = 0; i < token.Length; i++)
        {
            if (token[i] != '~') { sb.Append(token[i]); continue; }
            if (i + 1 >= token.Length || token[i + 1] is not ('0' or '1')) throw new ArgumentException($"JSON Pointer 의 '~' 뒤에는 0(~) 이나 1(/) 만 옵니다: {pointer}");
            sb.Append(token[++i] == '0' ? '~' : '/');
        }
        return sb.ToString();
    }

    /// <summary>An array index: digits without a leading zero.</summary>
    static int Index(string token, string pointer) =>
        token.Length > 0 && token.All(char.IsAsciiDigit) && (token.Length == 1 || token[0] != '0') && int.TryParse(token, out var i) ? i
            : throw new ArgumentException($"배열 번호가 아닙니다: '{token}' ({pointer})");

    static JsonNode? At(JsonNode? root, string[] tokens, string pointer)
    {
        var cur = root;
        foreach (var t in tokens)
        {
            cur = cur switch
            {
                JsonObject o => o.TryGetPropertyValue(t, out var v) ? v : throw new ArgumentException($"없는 키입니다: '{t}' ({pointer})"),
                JsonArray a => Index(t, pointer) is var i && i < a.Count ? a[i] : throw new ArgumentException($"배열 번호 {t} 가 범위를 벗어났습니다 (항목 {a.Count}개): {pointer}"),
                _ => throw new ArgumentException($"객체나 배열이 아닌 값 아래를 찾을 수 없습니다: '{t}' ({pointer})"),
            };
        }
        return cur;
    }

    // ---------- writing ----------

    /// <summary>The indent of the first indented line ("\t" or n spaces); "" for a one-line document; 2 spaces when lines have none.</summary>
    internal static string IndentOf(string text)
    {
        foreach (var line in text.Split('\n').Skip(1))
        {
            if (line.Length == 0 || line[0] is not (' ' or '\t')) continue;
            return line[0] == '\t' ? "\t" : new string(' ', line.TakeWhile(c => c == ' ').Count());
        }
        return text.TrimEnd().Contains('\n') ? "  " : "";
    }

    /// <summary>The document printed with <paramref name="indent"/> (the original's when null), ending with a line break when the original did.</summary>
    static string Write(JsonNode? root, string original, string? indent = null) =>
        Print(root, indent ?? IndentOf(original)) + (original.EndsWith('\n') ? "\n" : "");

    static string Print(JsonNode? node, string indent)
    {
        var sb = new StringBuilder();
        Print(sb, node, indent, 0);
        return sb.ToString();
    }

    static void Print(StringBuilder sb, JsonNode? node, string indent, int depth)
    {
        void Break(int d)
        {
            if (indent.Length == 0) return;
            sb.Append('\n');
            for (int i = 0; i < d; i++) sb.Append(indent);
        }
        switch (node)
        {
            case JsonObject { Count: 0 }: sb.Append("{}"); break;
            case JsonArray { Count: 0 }: sb.Append("[]"); break;
            case JsonObject o:
                sb.Append('{');
                int n = 0;
                foreach (var (key, value) in o)
                {
                    if (n++ > 0) sb.Append(',');
                    Break(depth + 1);
                    sb.Append(JsonSerializer.Serialize(key, Out)).Append(indent.Length == 0 ? ":" : ": ");
                    Print(sb, value, indent, depth + 1);
                }
                Break(depth);
                sb.Append('}');
                break;
            case JsonArray a:
                sb.Append('[');
                for (int i = 0; i < a.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    Break(depth + 1);
                    Print(sb, a[i], indent, depth + 1);
                }
                Break(depth);
                sb.Append(']');
                break;
            case null: sb.Append("null"); break;
            default: sb.Append(node.ToJsonString(Out)); break; // a parsed number writes its own text: no trip through double
        }
    }
}
