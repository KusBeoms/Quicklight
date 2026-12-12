using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Quicklight.Core.Ai;

namespace Quicklight.Core.Docs.Formats;

/// <summary>Where a file is read from (the overlay copy in edit mode) and where it lives for the user (links and project hints are relative to that).</summary>
public sealed record Located(string Physical, string Logical);

/// <summary>What every format's tools share: schema and argument helpers, and the path rules.</summary>
public static partial class FormatKit
{
    public const string NoWorkspace = "문서 수정 모드가 아닙니다. 먼저 start_edit_mode 로 폴더를 정하세요.";

    /// <summary>What a tool says for a problem the model (or the disk) caused, or null for any other exception.</summary>
    public static string? Explain(Exception ex) => ex switch
    {
        FileNotFoundException => ex.Message,
        ArgumentException or InvalidOperationException or InvalidDataException => "오류: " + ex.Message,
        IOException or UnauthorizedAccessException => "파일 오류: " + ex.Message,
        _ => null,
    };

    /// <summary>Runs a tool body; a wrong argument, a missing file or a refused path comes back as text for the model instead of an exception.</summary>
    public static string Guard(Func<string> body)
    {
        try { return body(); }
        catch (Exception ex) when (Explain(ex) is not null) { return Explain(ex)!; }
    }

    public static JsonObject Schema(JsonObject props, params string[] required) => new()
    {
        ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
    };

    public static JsonObject Prop(string type, string desc) => new() { ["type"] = type, ["description"] = desc };

    /// <summary>A non-empty string argument, or null.</summary>
    public static string? Opt(JsonObject? args, string key) => args?[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    public static string Str(JsonObject? args, string key) => Opt(args, key) ?? throw new ArgumentException($"'{key}'가 필요합니다.");

    /// <summary>A string argument that may be empty (the text of a deletion); it must be there when <paramref name="required"/>.</summary>
    public static string Text(JsonObject? args, string key, bool required = true) =>
        args?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : required ? throw new ArgumentException($"'{key}'가 필요합니다.") : "";

    public static int? Int(JsonObject? args, string key) => args?[key] is not JsonValue v ? null
        : v.TryGetValue<int>(out var i) ? i
        : v.TryGetValue<double>(out var d) ? (int)Math.Clamp(d, int.MinValue, int.MaxValue)
        : v.TryGetValue<string>(out var s) && int.TryParse(s, out var p) ? p : null;

    public static int RequiredInt(JsonObject? args, string key) => Int(args, key) ?? throw new ArgumentException($"'{key}'(정수)가 필요합니다.");

    public static bool Bool(JsonObject? args, string key) =>
        args?[key] is JsonValue v && (v.TryGetValue<bool>(out var b) && b || v.TryGetValue<string>(out var s) && s.Equals("true", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A file to read. Inside the edit-mode folder (relative, or absolute under it) it is the overlay copy as edited so far;
    /// otherwise an absolute path under the DesktopTools.CheckReadable rule.
    /// </summary>
    public static Located Locate(EditWorkspace? ws, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("'path'가 필요합니다.");
        path = path.Trim();
        Located found;
        if (ws is not null && InWorkspace(ws, path))
        {
            var rel = ws.Resolve(path);
            if (!ws.Exists(rel)) throw new FileNotFoundException("파일이 없습니다: " + path); // a deleted original is gone, though it is still on disk
            found = new(ws.PathToRead(rel), ws.FullOriginal(rel));
        }
        else
        {
            var full = DesktopTools.CheckReadable(path);
            found = new(full, full);
        }
        return File.Exists(found.Physical) ? found : throw new FileNotFoundException("파일이 없습니다: " + path);
    }

    static bool InWorkspace(EditWorkspace ws, string path)
    {
        if (!Path.IsPathFullyQualified(path)) return true;
        try { return SafePaths.Under(Path.GetFullPath(path), ws.Root); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>
    /// Loads a text file, lets <paramref name="edit"/> change it and writes the result into the edit-mode copy. The file must exist
    /// already (ws_create makes new ones). Nothing is written, and no undo step starts, when <paramref name="edit"/> throws or returns no text.
    /// </summary>
    public static string EditText(EditWorkspace? ws, string? path, Func<TextFile, (string? NewText, string Message)> edit)
    {
        if (ws is null) throw new InvalidOperationException(NoWorkspace);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("'path'가 필요합니다.");
        var rel = ws.Resolve(path);
        var file = TextFile.Load(Locate(ws, rel).Physical);
        var (text, message) = edit(file);
        if (text is not null)
        {
            var edited = file with { Text = text };
            edited.CheckEncodable(); // before PathToWrite: a refusal must leave no overlay copy and no undo step
            edited.Save(ws.PathToWrite(rel));
        }
        return message;
    }

    /// <summary>Writes to a temporary file next to <paramref name="path"/> and moves it over, so a crash leaves the old file whole.</summary>
    public static void WriteAtomic(string path, byte[] bytes)
    {
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                f.Write(bytes);
                f.Flush(true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    [GeneratedRegex(@"^(?:[A-Za-z][A-Za-z0-9+.\-]*:|//|/|#)")]
    private static partial Regex NotRelative();

    /// <summary>The file a link as written in a document points at, for <see cref="CheckLink"/>: without #… and ?…, %xx decoded. Null when it is not a relative link.</summary>
    public static string? RelativeTarget(string target)
    {
        if (target.Length == 0 || NotRelative().IsMatch(target)) return null;
        int cut = target.IndexOfAny(['#', '?']);
        if (cut >= 0) target = target[..cut];
        try { target = Uri.UnescapeDataString(target); } catch (UriFormatException) { }
        return target.Length == 0 ? null : target;
    }

    /// <summary>Whether a link target could be checked, and if so whether it exists.</summary>
    public enum LinkState { Exists, Missing, Unchecked }

    /// <summary>
    /// Whether a link written in the document at <paramref name="docLogical"/> leads to something that exists (in edit mode the overlay counts).
    /// Only paths the tools may read anyway are probed: in edit mode inside the folder, otherwise what <c>DesktopTools.CheckReadable</c> lets through.
    /// A rooted, drive, network or device target and anything that leaves the folder is <see cref="LinkState.Unchecked"/> and never touches the disk.
    /// </summary>
    public static LinkState CheckLink(EditWorkspace? ws, string docLogical, string target)
    {
        target = target.Replace('/', '\\');
        if (target.StartsWith('\\') || Path.IsPathRooted(target) || target.Contains(':')) return LinkState.Unchecked;
        try
        {
            var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(docLogical)!, target));
            if (ws is not null)
                return SafePaths.Under(full, ws.Root) ? (ws.Exists(full) ? LinkState.Exists : LinkState.Missing) : LinkState.Unchecked;
            full = DesktopTools.CheckReadable(full); // network paths, AppData, hidden items: refused
            return File.Exists(full) || Directory.Exists(full) ? LinkState.Exists : LinkState.Missing;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return LinkState.Unchecked; }
    }
}
