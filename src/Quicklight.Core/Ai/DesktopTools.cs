using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Quicklight.Core.Providers;

namespace Quicklight.Core.Ai;

/// <summary>
/// Reading a document, the clipboard, and moving windows around. Only copy_text changes anything the user could lose,
/// so only it asks first. The clipboard needs the app's UI thread, so it comes in as delegates.
/// </summary>
public sealed partial class DesktopTools(Func<string>? readClipboard = null, Action<string>? writeClipboard = null,
    Func<IReadOnlyList<WindowProvider.OpenWindow>>? windows = null, Action<long, string>? arrange = null) : IAgentTools
{
    const int Chunk = 4500;         // under AiSession's limit for one tool result (5000)
    const int MaxRead = 200_000;    // how far into a document paging goes
    static readonly string[] SecretExtensions = [".pem", ".key", ".pfx", ".p12", ".kdbx", ".ppk"];
    static readonly string[] Places = ["focus", "left", "right", "top", "bottom", "maximize", "minimize"];

    static JsonObject Prop(string type, string desc) => new() { ["type"] = type, ["description"] = desc };
    static JsonObject Schema(JsonObject props, params string[] required) =>
        new() { ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()) };

    static readonly AgentTool[] All =
    [
        new("read_file", "문서의 글을 읽습니다 (텍스트, 코드, Word, PowerPoint, Excel, hwpx, PDF 읽기를 설치했으면 PDF). 파일의 내용을 묻거나 요약해 달라고 하면 get_context나 search로 경로를 알아낸 뒤 이 도구로 읽으세요.",
            Schema(new() { ["path"] = Prop("string", "파일의 절대 경로"), ["offset"] = Prop("number", "긴 문서에서 이어 읽을 글자 위치 (기본 0)") }, "path"), ToolRisk.Read),
        new("read_clipboard", "클립보드에 있는 글(또는 복사한 파일 목록)을 읽습니다. '방금 복사한 것'이라고 하면 쓰세요.", Schema([]), ToolRisk.Read),
        new("copy_text", "글을 클립보드에 복사합니다. 지금 클립보드 내용은 바뀝니다.", Schema(new() { ["text"] = Prop("string", "복사할 글") }, "text"), ToolRisk.Write),
        new("arrange_window", "열린 창을 앞으로 가져오거나 화면의 왼쪽/오른쪽/위/아래 절반, 최대화, 최소화로 배치합니다. 두 창을 나란히 놓으려면 left와 right로 두 번 부르세요. 창은 닫지 않습니다.",
            Schema(new()
            {
                ["window"] = Prop("string", "창 제목이나 프로그램 이름의 일부 (list_windows에 보이는 것, 예: chrome, 메모장)"),
                ["place"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(Places.Select(p => (JsonNode)p).ToArray()) },
            }, "window", "place"), ToolRisk.Irreversible),
    ];

    public IReadOnlyList<AgentTool> Tools => All;

    public string Describe(string name, JsonObject args) =>
        name == "copy_text" ? "클립보드에 복사: " + AgentDesktopTools.Clean(Str(args, "text") ?? "", 80) : name;

    public Task<string> CallAsync(string name, JsonObject args, CancellationToken ct) => Task.Run(() =>
    {
        try
        {
            switch (name)
            {
                case "read_file": return ReadFile(args);
                case "read_clipboard": return readClipboard?.Invoke() ?? "클립보드를 읽을 수 없습니다.";
                case "copy_text":
                    var text = Str(args, "text") ?? throw new ArgumentException("text가 필요합니다.");
                    if (writeClipboard is null) return "클립보드에 쓸 수 없습니다.";
                    writeClipboard(text);
                    return "클립보드에 복사했습니다.";
                case "arrange_window": return Arrange(args);
                default: return "알 수 없는 도구: " + name;
            }
        }
        catch (ArgumentException ex) { return "인자 오류: " + ex.Message; }
        catch (Exception ex) { Log.Error("desktop tool failed: " + name, ex); return "실패했습니다: " + ex.Message; }
    }, ct);

    // ---------- files ----------

    string ReadFile(JsonObject args)
    {
        var path = CheckReadable(Str(args, "path"));
        if (!File.Exists(path)) return "파일이 없습니다: " + path;
        if (!DocumentText.Supports(path)) return "글을 읽을 수 없는 형식입니다 (PDF는 설정에서 'PDF 읽기'를 설치해야 합니다): " + path;
        int offset = args["offset"] is JsonValue v && v.TryGetValue<double>(out var o) ? (int)Math.Clamp(o, 0, MaxRead) : 0;
        var text = DocumentText.Extract(path, offset + Chunk + 1); // one more tells whether there is more
        if (text is null) return "읽을 글이 없습니다: " + path;
        if (offset >= text.Length) return "더 읽을 내용이 없습니다.";
        int n = Math.Min(Chunk, text.Length - offset);
        var more = offset + n < text.Length && offset + n < MaxRead ? $", 이어서 읽으려면 offset={offset + n}" : "";
        return $"{path} (글자 {offset}~{offset + n}{more}):\n{text.Substring(offset, n)}";
    }

    /// <summary>
    /// A local file the model may read: no network paths (it could be tricked into asking a server), nothing in AppData,
    /// no hidden, system or dot-named items or links on the way, no key files. This is where passwords and keys live.
    /// </summary>
    internal static string CheckReadable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new ArgumentException("절대 경로여야 합니다: " + path);
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is NotSupportedException or PathTooLongException) { throw new ArgumentException("잘못된 경로입니다: " + path); }
        var root = Path.GetPathRoot(full)!;
        if (root.Length != 3 || root[1] != ':' || new DriveInfo(root).DriveType == DriveType.Network) throw new ArgumentException("네트워크/장치 경로는 읽을 수 없습니다.");
        if (SecretExtensions.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("키/암호 파일은 읽지 않습니다.");
        var parts = full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        // Names first, for the whole path: whether or not it exists. ':' is an alternate data stream, "~1" a short name
        // (APPDAT~1), and a trailing dot or space names the same file as without it.
        if (parts.Any(p => p.StartsWith('.') || p.Contains(':') || p.TrimEnd('.', ' ') != p || p.Equals("AppData", StringComparison.OrdinalIgnoreCase) || ShortName().IsMatch(p)))
            throw new ArgumentException("읽을 수 없는 위치입니다: " + full);
        var cur = root;
        foreach (var part in parts)
        {
            cur = Path.Combine(cur, part);
            var info = new FileInfo(cur);
            if ((int)info.Attributes == -1) break; // does not exist: reported by the caller
            // OneDrive placeholders are reparse points too, but only links and junctions have a target.
            if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || info.LinkTarget is not null)
                throw new ArgumentException("숨김/시스템/바로가기 항목은 읽을 수 없습니다: " + cur);
        }
        return full;
    }

    [GeneratedRegex(@"~\d")]
    private static partial Regex ShortName();

    // ---------- windows ----------

    string Arrange(JsonObject args)
    {
        var query = Str(args, "window")?.Trim() ?? throw new ArgumentException("window가 필요합니다.");
        var place = Str(args, "place") ?? "";
        if (!Places.Contains(place)) throw new ArgumentException("place는 " + string.Join(", ", Places) + " 중 하나여야 합니다.");
        var open = (windows ?? WindowProvider.List)(); // front to back, so the first match is the one used last
        var found = open.FirstOrDefault(w => w.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || w.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase));
        if (found is null)
            return $"'{query}' 창이 없습니다. 열린 창:\n" + string.Join("\n", open.Take(30).Select(w => $"- {w.Title} ({w.ProcessName})"));
        (arrange ?? WindowProvider.Arrange)(found.Handle, place);
        return $"'{found.Title}' 창을 {place} 처리했습니다.";
    }

    static string? Str(JsonObject a, string k) => a[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
}
