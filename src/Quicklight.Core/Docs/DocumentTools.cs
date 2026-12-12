using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs.Formats;
using static Quicklight.Core.Docs.Formats.FormatKit;

namespace Quicklight.Core.Docs;

/// <summary>
/// The document tools of every format. open_document is always there; the tools of a format (txt_*, md_*, docx_* …) join once a
/// file of it is in play: attached, named in the user's text, or opened with open_document earlier in the conversation. Which
/// format a file is comes from <see cref="FormatRouter"/>. Results of file tools in edit mode lead with the folder like WorkspaceTools.
/// </summary>
public sealed partial class DocumentTools(EditSessions sessions, IEnumerable<IFormatTools> formats) : IAgentTools
{
    const int MaxCandidates = 30, MaxConversations = 50, ParticleTrim = 4;

    static readonly AgentTool OpenDocument = new("open_document",
        "Opens a document to see what format it is and to get the tools for that format (they appear from the next step on). Call it for any file you are going to read or change that is not already covered by your tools.",
        Schema(new() { ["path"] = Prop("string", "File path (relative to the edit-mode folder; absolute outside edit mode)") }, "path"), ToolRisk.Read);

    readonly IReadOnlyList<IFormatTools> _formats = [.. formats];
    readonly Dictionary<string, HashSet<DocFormat>> _opened = [];
    readonly Queue<string> _openedOrder = new();
    readonly object _lock = new();
    string _conv = "";
    string _userText = "";
    HashSet<DocFormat> _inTurn = [];

    EditWorkspace? Ws => sessions.For(_conv);

    public int Priority => 20;

    public string? PathBase => Ws?.Root;

    public IReadOnlyList<AgentTool> Tools
    {
        get
        {
            var active = Active();
            var list = new List<AgentTool> { OpenDocument };
            var seen = new HashSet<string> { OpenDocument.Name };
            foreach (var f in _formats)
                if (f.Formats.Any(active.Contains))
                    foreach (var t in f.Tools)
                        if (seen.Add(t.Name)) list.Add(t);
            return list;
        }
    }

    HashSet<DocFormat> Active()
    {
        lock (_lock)
        {
            var all = new HashSet<DocFormat>(_inTurn);
            if (_opened.TryGetValue(_conv, out var opened)) all.UnionWith(opened);
            return all;
        }
    }

    public void Prepare(TurnContext turn)
    {
        var ws = sessions.For(turn.ConversationId);
        var inTurn = new HashSet<DocFormat>();
        var hints = new Dictionary<string, ProjectHints>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Candidates(turn, ws))
            if (Route(path, turn.UserText, ws, hints) is { } route) inTurn.Add(route.Format);
        inTurn.UnionWith(Mentioned(turn.UserText, ws));
        lock (_lock)
        {
            (_conv, _userText, _inTurn) = (turn.ConversationId, turn.UserText, inTurn);
        }
    }

    /// <summary>The route of an existing file, or null when it cannot be read this way (then no format is activated by it).</summary>
    static DocRoute? Route(string path, string userText, EditWorkspace? ws, Dictionary<string, ProjectHints> hints)
    {
        try
        {
            var at = Locate(ws, path);
            var dir = Path.GetDirectoryName(at.Logical)!;
            if (!hints.TryGetValue(dir, out var h)) hints[dir] = h = ProjectHints.Scan(dir, ws?.Root);
            return FormatRouter.Route(at.Physical, userText, h);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    // ---------- finding the files a question is about ----------

    [GeneratedRegex(@"[""'`“”‘’](?<p>[^""'`“”‘’\r\n<>|?*]+\.\w{1,8})[""'`“”‘’]")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"(?<![\w:\\/])(?:[A-Za-z]:[\\/])?[^\s""'`“”‘’<>|?*:\\/]+(?:[\\/][^\s""'`“”‘’<>|?*:\\/]+)*")]
    private static partial Regex Unquoted();

    /// <summary>Attachments, then paths in the text (quoted ones first, then bare words that read as a path) that exist. A Korean particle stuck to a path ("a.md를") is peeled off.</summary>
    static IEnumerable<string> Candidates(TurnContext turn, EditWorkspace? ws)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in turn.Attachments)
            if (a.Path.Length > 0 && seen.Add(a.Path) && seen.Count <= MaxCandidates) yield return a.Path;
        var words = Quoted().Matches(turn.UserText).Select(m => m.Groups["p"].Value)
            .Concat(Unquoted().Matches(turn.UserText).Select(m => m.Value).Where(w => Path.HasExtension(w) || w.Contains('.')));
        int tried = 0;
        foreach (var word in words)
        {
            if (seen.Count >= MaxCandidates || ++tried > MaxCandidates * 2) yield break;
            foreach (var path in Peeled(word))
                if (seen.Add(path) && Exists(path, ws)) { yield return path; break; }
        }
    }

    /// <summary>The word as a path, then without a Korean particle stuck to it (up to <see cref="ParticleTrim"/> letters); only forms that have an extension.</summary>
    static IEnumerable<string> Peeled(string word)
    {
        for (int cut = 0; cut <= ParticleTrim && word.Length - cut > 2; cut++)
        {
            if (word[^cut..].Any(c => c is < '가' or > '힣')) yield break; // only Hangul can be a particle
            var path = word[..^cut].TrimEnd('.', ',', ';', ')', ']', '!');
            if (Path.HasExtension(path)) yield return path;
        }
    }

    [GeneratedRegex(@"(?<![\w/\\])\.([A-Za-z0-9]{1,8})(?![A-Za-z0-9_])")]
    private static partial Regex ExtensionWord();

    /// <summary>
    /// The formats the text speaks of without a file that exists yet: a path (the quoting and particle rules of <see cref="Candidates"/>) or a bare
    /// extension word (".docx") whose extension belongs to a format that can create files. Nothing is read from the disk for these, and a path
    /// the tools would refuse (network, outside the folder) counts for nothing.
    /// </summary>
    HashSet<DocFormat> Mentioned(string text, EditWorkspace? ws)
    {
        var found = new HashSet<DocFormat>();
        var words = Quoted().Matches(text).Select(m => m.Groups["p"].Value)
            // a word that begins in the middle of something (\\host\share\x.docx would give host\share\x.docx) is not a path of its own
            .Concat(Unquoted().Matches(text).Where(m => m.Index == 0 || !(char.IsLetterOrDigit(text[m.Index - 1]) || "-_.\\/:".Contains(text[m.Index - 1]))).Select(m => m.Value).Where(w => w.Contains('.')))
            .Take(MaxCandidates * 2);
        foreach (var word in words)
            foreach (var path in Peeled(word))
                if (Creatable(path) is { } format && Plausible(path, ws)) { found.Add(format); break; }
        foreach (Match m in ExtensionWord().Matches(text).Take(MaxCandidates))
            if (Creatable("x" + m.Value) is { } format) found.Add(format);
        return found;
    }

    /// <summary>The format of a path's extension when one of the tool sets can make files of it (has a *_new tool); null otherwise.</summary>
    DocFormat? Creatable(string path)
    {
        var format = FormatRouter.FromExtension(path.Trim());
        return format != DocFormat.Unknown && _formats.Any(f => f.Formats.Contains(format) && f.Tools.Any(t => t.Name.EndsWith("_new", StringComparison.Ordinal))) ? format : null;
    }

    /// <summary>Whether a file of that name could be made: inside the edit-mode folder, or (outside edit mode, where the answer is to start it) a path the tools may read at all. No disk access beyond what <c>CheckReadable</c> does for local drives.</summary>
    static bool Plausible(string path, EditWorkspace? ws)
    {
        try
        {
            if (Path.IsPathFullyQualified(path))
            {
                if (ws is null) { _ = DesktopTools.CheckReadable(path); return true; }
                if (!SafePaths.Under(Path.GetFullPath(path), ws.Root)) return false;
            }
            else if (Path.IsPathRooted(path)) return false;
            ws?.Resolve(path);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException) { return false; }
    }

    static bool Exists(string path, EditWorkspace? ws)
    {
        try { _ = Locate(ws, path); return true; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { return false; }
    }

    // ---------- calling ----------

    public string Describe(string name, JsonObject args)
    {
        var what = name == OpenDocument.Name ? "문서 열기: " + AgentDesktopTools.Clean(Opt(args, "path") ?? "", 200)
            : _formats.FirstOrDefault(f => f.Tools.Any(t => t.Name == name))?.Describe(name, args) ?? name;
        return Ws is { } ws ? $"문서 수정 모드({Path.GetFileName(ws.Root)}) · {what}" : what;
    }

    public async Task<string> CallAsync(string name, JsonObject args, CancellationToken ct)
    {
        var ws = Ws;
        try
        {
            string result;
            if (name == OpenDocument.Name) result = Open(args, ws);
            else if (_formats.FirstOrDefault(f => f.Tools.Any(t => t.Name == name)) is { } owner)
            {
                result = await owner.CallAsync(name, args, ws, ct);
                if (ws is not null && owner.Tools.First(t => t.Name == name).Risk != ToolRisk.Read) sessions.Touch(_conv);
            }
            else return "알 수 없는 도구: " + name;
            return ws is null ? result : $"기준: {Path.GetFileName(ws.Root)}\n" + result;
        }
        catch (Exception ex) when (Explain(ex) is { } text) { return text; }
    }

    string Open(JsonObject args, EditWorkspace? ws)
    {
        var path = Str(args, "path");
        if (Creatable(path) is { } format && !Exists(path, ws) && Plausible(path, ws)) return NotYet(format, path, ws);
        var at = Locate(ws, path);
        var dir = Path.GetDirectoryName(at.Logical)!;
        var route = FormatRouter.Route(at.Physical, _userText, ProjectHints.Scan(dir, ws?.Root));
        Remember(route.Format);
        var tools = _formats.Where(f => f.Formats.Contains(route.Format)).SelectMany(f => f.Tools.Select(t => t.Name)).Distinct().ToList();
        var text = $"형식: {FormatRouter.DisplayName(route.Format)} ({route.Mime})\n판단: {route.Reason}\n";
        if (tools.Count > 0) return text + "쓸 수 있는 도구: " + string.Join(", ", tools) + "\n다음 단계부터 이 도구들을 부를 수 있습니다.";
        text += "이 형식을 읽거나 고치는 문서 도구는 없습니다.";
        return route.Format == DocFormat.Unknown && route.Reason.Contains("Apple/Google")
            ? text + "\nWindows 형식(docx/xlsx/pptx)으로 내보낸 뒤 다시 열어 주세요." : text;
    }

    /// <summary>A file that does not exist yet, of a format that has a *_new tool: the format's tools come from the next step on and the answer names the one that creates it.</summary>
    string NotYet(DocFormat format, string path, EditWorkspace? ws)
    {
        Remember(format);
        var tools = _formats.Where(f => f.Formats.Contains(format)).SelectMany(f => f.Tools.Select(t => t.Name)).Distinct().ToList();
        var maker = tools.First(t => t.EndsWith("_new", StringComparison.Ordinal));
        var text = $"형식: {FormatRouter.DisplayName(format)}\n파일이 아직 없습니다: {AgentDesktopTools.Clean(path, 200)}\n새 파일은 {maker} 로 만듭니다.";
        if (ws is null) text += "\n새 파일은 문서 수정 모드에서만 만들 수 있습니다. 먼저 start_edit_mode 로 폴더를 정하세요.";
        return text + "\n쓸 수 있는 도구: " + string.Join(", ", tools) + "\n다음 단계부터 이 도구들을 부를 수 있습니다.";
    }

    void Remember(DocFormat format)
    {
        lock (_lock)
        {
            if (!_opened.TryGetValue(_conv, out var set))
            {
                if (_openedOrder.Count >= MaxConversations) _opened.Remove(_openedOrder.Dequeue());
                _opened[_conv] = set = [];
                _openedOrder.Enqueue(_conv);
            }
            set.Add(format);
        }
    }
}
