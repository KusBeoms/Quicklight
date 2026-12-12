using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Quicklight.Core.Ai;

namespace Quicklight.Core.Docs;

/// <summary>
/// The edit-mode workspace of each conversation (conversation id → <see cref="EditWorkspace"/>), shared by the tools and
/// the conversation view's bar. Held in memory only: after a restart the mode is off and the sandbox waits for the 7-day purge.
/// </summary>
/// <param name="sandboxBase">Where sandboxes go (the real one when null); tests pass a temp folder.</param>
/// <param name="userRoot">The folder a workspace must be under (the user profile when null); tests pass a temp folder.</param>
/// <param name="recycler">Sends an original to the recycle bin on apply (the real bin when null); tests pass a plain delete.</param>
public sealed class EditSessions(string? sandboxBase = null, string? userRoot = null, Action<string>? recycler = null)
{
    readonly ConcurrentDictionary<string, EditWorkspace> _map = new();

    /// <summary>The folder a workspace must be under, normalized (null: the user profile).</summary>
    public string? UserRoot { get; } = userRoot is null ? null : Path.GetFullPath(userRoot).TrimEnd('\\', '/');

    /// <summary>A workspace started, changed or ended (the conversation id). May fire on any thread.</summary>
    public event Action<string>? Changed;

    public EditWorkspace? For(string conversationId) => _map.TryGetValue(conversationId, out var ws) ? ws : null;

    public EditWorkspace Start(string conversationId, string root)
    {
        var ws = EditWorkspace.Start(root, sandboxBase, UserRoot);
        if (recycler is not null) ws.Recycler = recycler;
        _map[conversationId] = ws;
        Touch(conversationId);
        return ws;
    }

    /// <summary>Leaves edit mode; the sandbox stays on disk (the purge takes it).</summary>
    public void End(string conversationId)
    {
        if (_map.TryRemove(conversationId, out _)) Touch(conversationId);
    }

    /// <summary>Tells the bar that the workspace of <paramref name="conversationId"/> changed.</summary>
    public void Touch(string conversationId) => Changed?.Invoke(conversationId);

    /// <summary>Writes the changes over the originals. Without conflicts edit mode ends; with them it stays, holding only the conflicting files.</summary>
    public ApplyResult Apply(string conversationId) => Finish(conversationId, ws => ws.Apply());

    /// <summary>Copies the changed files to <paramref name="dest"/> (never over a file there). Without conflicts edit mode ends.</summary>
    public ApplyResult SaveAs(string conversationId, string dest) => Finish(conversationId, ws => ws.SaveAs(dest));

    public void Discard(string conversationId)
    {
        if (For(conversationId) is not { } ws) return;
        ws.Discard();
        End(conversationId);
    }

    ApplyResult Finish(string conversationId, Func<EditWorkspace, ApplyResult> act)
    {
        var ws = For(conversationId) ?? throw new InvalidOperationException("문서 수정 모드가 아닙니다.");
        var r = act(ws);
        if (r.Conflicts.Count == 0) { ws.Discard(); End(conversationId); }
        else Touch(conversationId);
        return r;
    }
}

/// <summary>
/// Edit mode for Qutra: start_edit_mode picks a folder, then the ws_* tools work on an overlay of it (paths relative to
/// the folder) and the originals stay as they are until ws_finish applies. Without a workspace only start_edit_mode is
/// offered, with one everything but it. start_edit_mode and ws_finish ask the consent themselves (after validating;
/// ws_finish by mode: apply and save_as are irreversible, discard is not).
/// </summary>
public sealed class WorkspaceTools(EditSessions sessions, IConsent consent) : IAgentTools
{
    const int Page = 4500, MaxList = 500, ShownLines = 15;
    const string NotStarted = "문서 수정 모드가 아닙니다. 먼저 start_edit_mode 로 폴더를 정하세요.";

    string _conv = "";

    static JsonObject Schema(JsonObject props, params string[] required) => new()
    {
        ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
    };

    static JsonObject P(string type, string desc) => new() { ["type"] = type, ["description"] = desc };

    static readonly AgentTool[] StartOnly =
    [
        new("start_edit_mode", "Starts document edit mode on a folder: from then on files are created and changed in a safe copy, and the originals stay untouched until the user applies. Call it before creating or changing any document.",
            Schema(new() { ["folder"] = P("string", "Absolute path of the folder to work in") }, "folder"), ToolRisk.Write, AsksItself: true),
    ];

    static readonly AgentTool[] Editing =
    [
        new("ws_list", "Lists files in the edit-mode folder (name, size, date, and whether it was changed). Paths are relative to the folder.",
            Schema(new() { ["path"] = P("string", "Relative folder (default: the top)"), ["pattern"] = P("string", "File name pattern such as *.md"), ["recursive"] = P("boolean", "Include subfolders (default false)") }), ToolRisk.Read),
        new("ws_read", $"Reads the text of a file in the edit-mode folder (as edited so far), {Page} characters at a time.",
            Schema(new() { ["path"] = P("string", "Relative file path"), ["offset"] = P("integer", "Character to start from (default 0)") }, "path"), ToolRisk.Read),
        new("ws_create", "Creates a new file in the edit-mode folder.",
            Schema(new() { ["path"] = P("string", "Relative file path"), ["text"] = P("string", "Its text (default empty)") }, "path"), ToolRisk.Write),
        new("ws_write_text", "Replaces the whole text of a text file in the edit-mode folder (creates it if missing).",
            Schema(new() { ["path"] = P("string", "Relative file path"), ["text"] = P("string", "The complete new text") }, "path", "text"), ToolRisk.Write),
        new("ws_move", "Moves or renames a file in the edit-mode folder.",
            Schema(new() { ["from"] = P("string", "Relative file path"), ["to"] = P("string", "New relative file path") }, "from", "to"), ToolRisk.Write),
        new("ws_delete", "Deletes a file in the edit-mode folder.",
            Schema(new() { ["path"] = P("string", "Relative file path") }, "path"), ToolRisk.Irreversible),
        new("ws_diff", "Shows what changed so far as a diff, for one file or all.",
            Schema(new() { ["path"] = P("string", "Relative file path (default: all changes)") }), ToolRisk.Read),
        new("ws_undo", "Undoes the last changes in edit mode.",
            Schema(new() { ["steps"] = P("integer", "How many changes to undo (default 1)") }), ToolRisk.Write),
        new("ws_finish", "Ends edit mode: apply writes the changes over the originals, save_as copies the changed files to another folder (dest), discard throws the changes away. Only when the user asks for it.",
            Schema(new()
            {
                ["mode"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("apply", "save_as", "discard") },
                ["dest"] = P("string", "Absolute path of the folder for save_as"),
            }, "mode"), ToolRisk.Irreversible, AsksItself: true),
    ];

    EditWorkspace? Ws => sessions.For(_conv);

    public IReadOnlyList<AgentTool> Tools => Ws is null ? StartOnly : Editing;

    public int Priority => 10;

    public void Prepare(TurnContext turn) => _conv = turn.ConversationId;

    public string? PathBase => Ws?.Root;

    public string Describe(string name, JsonObject args)
    {
        string S(string key) => AgentDesktopTools.Clean(Opt(args, key) ?? "", 200);
        var what = name switch
        {
            "ws_create" => "새 파일 만들기: " + S("path"),
            "ws_write_text" => "파일 내용 바꾸기: " + S("path"),
            "ws_move" => $"파일 옮기기: {S("from")} → {S("to")}",
            "ws_delete" => "파일 지우기: " + S("path"),
            "ws_undo" => "수정 되돌리기",
            _ => name,
        };
        return Ws is { } ws ? $"문서 수정 모드({Path.GetFileName(ws.Root)}) · {what}" : what;
    }

    public async Task<string> CallAsync(string name, JsonObject args, CancellationToken ct)
    {
        try
        {
            if (name == "start_edit_mode") return await StartAsync(args, ct);
            if (Ws is not { } ws) return NotStarted;
            var result = name switch
            {
                "ws_list" => List(ws, args),
                "ws_read" => Read(ws, args),
                "ws_create" => Create(ws, args),
                "ws_write_text" => WriteText(ws, args),
                "ws_move" => Changed(() => ws.Move(Str(args, "from"), Str(args, "to")), $"옮겼습니다: {Str(args, "from")} → {Str(args, "to")}"),
                "ws_delete" => Changed(() => ws.Delete(Str(args, "path")), "지웠습니다 (반영하기 전까지 원본은 그대로): " + Str(args, "path")),
                "ws_diff" => Diff(ws, args),
                "ws_undo" => Undo(ws, args),
                "ws_finish" => await FinishAsync(ws, args, ct),
                _ => "알 수 없는 도구: " + name,
            };
            return Head(ws) + result;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return "오류: " + ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "파일 오류: " + ex.Message; }
    }

    static string Head(EditWorkspace ws) => $"기준: {Path.GetFileName(ws.Root)}\n";

    string Changed(Action act, string done)
    {
        act();
        sessions.Touch(_conv);
        return done;
    }

    async Task<string> StartAsync(JsonObject args, CancellationToken ct)
    {
        if (Ws is { } open) return Head(open) + "이미 문서 수정 모드입니다. 다른 폴더로 바꾸려면 먼저 ws_finish 로 끝내세요.";
        var full = SafePaths.CheckUserPath(Str(args, "folder"), sessions.UserRoot);
        if (!Directory.Exists(full)) return "폴더가 없습니다: " + full;
        if (SensitiveFiles.IsSensitive(full)) return $"보안에 민감한 폴더({full})라 문서 수정 모드로 열 수 없습니다. 다른 폴더를 고르세요.";
        if (!await consent.ConfirmAsync(new ConsentRequest("문서 수정 모드 시작: " + AgentDesktopTools.Clean(full, 300), ToolRisk.Write), ct)) return "사용자가 거절했습니다";
        var ws = sessions.Start(_conv, full);
        return Head(ws) + "문서 수정 모드를 시작했습니다. 경로는 이 폴더 기준 상대 경로로 쓰세요. 원본은 반영하기 전까지 바뀌지 않습니다.";
    }

    static string List(EditWorkspace ws, JsonObject args)
    {
        bool recursive = args["recursive"] is JsonValue v && v.TryGetValue<bool>(out var r) && r;
        var entries = ws.List(Opt(args, "path") ?? "", Opt(args, "pattern"), recursive, MaxList);
        if (entries.Count == 0) return "비어 있습니다.";
        var sb = new StringBuilder();
        foreach (var e in entries)
        {
            var change = e.Change switch { ChangeKind.Added => "\t새 파일", ChangeKind.Modified => "\t수정됨", ChangeKind.Moved => "\t옮김", _ => "" };
            sb.AppendLine(e.IsDirectory ? $"{e.Path}\\\t폴더{change}" : $"{e.Path}\t{e.Size}B\t{e.Modified:yyyy-MM-dd}{change}");
        }
        if (entries.Count >= MaxList) sb.AppendLine($"(처음 {MaxList}개만)");
        return sb.ToString().TrimEnd();
    }

    static string Read(EditWorkspace ws, JsonObject args)
    {
        var path = Str(args, "path");
        if (!ws.Exists(path)) return "파일이 없습니다: " + path;
        int offset = Math.Max(0, Int(args, "offset") ?? 0);
        var text = DocumentText.Extract(ws.PathToRead(path), offset + Page);
        if (text is null) return "빈 파일이거나 글자를 읽을 수 없는 파일입니다: " + path;
        if (offset >= text.Length) return "더 읽을 내용이 없습니다.";
        var part = text[offset..];
        return text.Length == offset + Page ? part + $"\n[이어서 읽으려면 offset={offset + Page}]" : part;
    }

    string Create(EditWorkspace ws, JsonObject args)
    {
        var path = Str(args, "path");
        if (ws.Exists(path)) return $"이미 있습니다: {path}. 내용을 바꾸려면 ws_write_text 를 쓰세요.";
        return Changed(() => ws.Create(path, Encoding.UTF8.GetBytes(Opt(args, "text") ?? "")), "만들었습니다: " + path);
    }

    static readonly HashSet<DocFormat> Binary = [DocFormat.Docx, DocFormat.Xlsx, DocFormat.Pptx, DocFormat.Pdf, DocFormat.Png, DocFormat.Jpeg,
        DocFormat.Gif, DocFormat.Webp, DocFormat.Mp3, DocFormat.M4a, DocFormat.Mp4, DocFormat.Mov];

    string WriteText(EditWorkspace ws, JsonObject args)
    {
        var path = Str(args, "path");
        var text = args["text"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new ArgumentException("'text'가 필요합니다.");
        if (Binary.Contains(FormatRouter.FromExtension(path)) || ws.Exists(path) && !IsText(ws.PathToRead(path)))
            return "텍스트 파일이 아니라 통째로 바꿀 수 없습니다: " + path;
        return Changed(() => File.WriteAllText(ws.PathToWrite(path), text, new UTF8Encoding(false)), "바꿨습니다: " + path);
    }

    /// <summary>No NUL byte in the first 8KB (Office files, PDFs, pictures all have one).</summary>
    static bool IsText(string path)
    {
        using var f = File.OpenRead(path);
        var head = new byte[8192];
        int n = f.Read(head, 0, head.Length);
        return Array.IndexOf(head, (byte)0, 0, n) < 0;
    }

    static string Diff(EditWorkspace ws, JsonObject args)
    {
        var diff = ws.Diff(Opt(args, "path"));
        return diff.Length == 0 ? "바뀐 것이 없습니다." : diff;
    }

    string Undo(EditWorkspace ws, JsonObject args)
    {
        int n = ws.Undo(Math.Clamp(Int(args, "steps") ?? 1, 1, 100));
        if (n > 0) sessions.Touch(_conv);
        return n == 0 ? "되돌릴 수정이 없습니다." : $"수정 {n}개를 되돌렸습니다.";
    }

    async Task<string> FinishAsync(EditWorkspace ws, JsonObject args, CancellationToken ct)
    {
        var mode = Str(args, "mode");
        var changes = ws.Changes();
        if (mode is not ("apply" or "save_as" or "discard")) throw new ArgumentException("mode는 apply, save_as, discard 중 하나여야 합니다: " + mode);
        if (changes.Count == 0)
        {
            sessions.Discard(_conv);
            return "바뀐 것이 없어 문서 수정 모드를 끝냈습니다.";
        }
        string? dest = mode == "save_as" ? SafePaths.CheckUserPath(Str(args, "dest"), sessions.UserRoot) : null;
        var shown = mode == "save_as" ? changes.Where(c => c.Kind != ChangeKind.Deleted).ToList() : changes.ToList();
        var sb = new StringBuilder(mode switch
        {
            "apply" => $"원본 폴더에 반영: {AgentDesktopTools.Clean(ws.Root, 300)} (변경 {changes.Count}개)\n",
            "save_as" => $"다른 곳에 저장: {AgentDesktopTools.Clean(dest!, 300)} (파일 {shown.Count}개)\n",
            _ => $"수정 내용 버리기: 변경 {changes.Count}개\n",
        });
        if (mode != "discard")
        {
            foreach (var c in shown.Take(ShownLines)) sb.AppendLine(Line(c));
            if (shown.Count > ShownLines) sb.AppendLine($"… 외 {shown.Count - ShownLines}개");
        }
        bool sensitive = changes.Any(c => SensitiveFiles.IsSensitive(Path.Combine(ws.Root, c.Path)) || c.From is not null && SensitiveFiles.IsSensitive(Path.Combine(ws.Root, c.From)))
            || dest is not null && SensitiveFiles.IsSensitive(dest);
        var risk = mode == "discard" ? ToolRisk.Write : ToolRisk.Irreversible;
        if (!await consent.ConfirmAsync(new ConsentRequest(sb.ToString().TrimEnd(), risk, sensitive), ct)) return "사용자가 거절했습니다";

        if (mode == "discard")
        {
            sessions.Discard(_conv);
            return "수정 내용을 버리고 문서 수정 모드를 끝냈습니다. 원본은 그대로입니다.";
        }
        var r = mode == "apply" ? sessions.Apply(_conv) : sessions.SaveAs(_conv, dest!);
        return Report(r, mode == "apply" ? "반영" : "저장");
    }

    static string Line(WsChange c) => AgentDesktopTools.Clean(c.Kind switch
    {
        ChangeKind.Added => "새 파일 " + c.Path,
        ChangeKind.Deleted => "삭제 " + c.Path,
        ChangeKind.Moved => $"이동 {c.From} → {c.Path}",
        _ => "수정 " + c.Path,
    }, 200);

    /// <summary>One result for the model: what was written, and the conflicts that kept edit mode open.</summary>
    public static string Report(ApplyResult r, string verb)
    {
        var sb = new StringBuilder($"{verb}했습니다: 파일 {r.Written.Count}개" + (r.Deleted.Count > 0 ? $", 삭제 {r.Deleted.Count}개" : "") + ".");
        if (r.Conflicts.Count == 0) return sb.Append(" 문서 수정 모드를 끝냈습니다.").ToString();
        sb.Append($"\n{verb}하지 못한 파일 {r.Conflicts.Count}개 (원본이 그사이 바뀌었거나, 이미 있거나, 쓸 수 없음): ")
          .Append(string.Join(", ", r.Conflicts.Take(20)))
          .Append("\n이 파일들은 수정 모드에 남아 있습니다. 사용자에게 알리고, 다른 곳에 저장하거나 버릴지 물어보세요.");
        return sb.ToString();
    }

    static string? Opt(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
    static string Str(JsonObject? o, string key) => Opt(o, key) ?? throw new ArgumentException($"'{key}'가 필요합니다.");
    static int? Int(JsonObject o, string key) => o[key] is not JsonValue v ? null : v.TryGetValue<int>(out var i) ? i : v.TryGetValue<double>(out var d) ? (int)d : null;
}
