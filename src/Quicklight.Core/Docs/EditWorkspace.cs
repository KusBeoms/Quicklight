using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;
using Microsoft.VisualBasic.FileIO;
using Quicklight.Core.Ai;

namespace Quicklight.Core.Docs;

public enum ChangeKind { Added, Modified, Deleted, Moved }
public sealed record WsEntry(string Path, bool IsDirectory, long Size, DateTime Modified, ChangeKind? Change);
public sealed record WsChange(string Path, ChangeKind Kind, string? From);
public sealed record ApplyResult(IReadOnlyList<string> Written, IReadOnlyList<string> Deleted, IReadOnlyList<string> Conflicts);

/// <summary>
/// An overlay over a user folder: edits land in <c>sandbox\&lt;id&gt;\files</c>, deletions are tombstones, and the
/// originals are untouched until <see cref="Apply"/>. Paths are relative to <see cref="Root"/> with '\'. Files only:
/// folders are never moved or deleted.
/// </summary>
public sealed class EditWorkspace
{
    public static string DefaultSandboxBase => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quicklight", "sandbox");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly Regex DeviceName = new(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public string Id { get; }
    public string Root { get; }
    public string Sandbox { get; }
    string Files => Path.Combine(Sandbox, "files");
    readonly string? _userRoot;
    readonly State _s;

    /// <summary>Sends an original to the recycle bin on Apply. Tests swap it so nothing reaches the real bin.</summary>
    internal Action<string> Recycler { get; set; } = p => FileSystem.DeleteFile(p, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);

    EditWorkspace(string id, string root, string sandbox, string? userRoot)
    {
        Id = id; Root = root; Sandbox = sandbox; _userRoot = userRoot;
        _s = new State { Root = root };
    }

    /// <param name="userRoot">The folder the root must be under (the user profile when null); tests pass their temp folder.</param>
    public static EditWorkspace Start(string root, string? sandboxBase = null, string? userRoot = null)
    {
        userRoot = userRoot is null ? null : Path.GetFullPath(userRoot).TrimEnd('\\', '/');
        var full = SafePaths.CheckUserPath(root, userRoot);
        if (!Directory.Exists(full)) throw new ArgumentException("폴더가 아닙니다: " + full);
        var id = DateTime.Now.ToString("yyyyMMdd-HHmmss-") + Guid.NewGuid().ToString("N")[..6];
        var ws = new EditWorkspace(id, full, Path.Combine(Path.GetFullPath(sandboxBase ?? DefaultSandboxBase), id), userRoot);
        Directory.CreateDirectory(ws.Files);
        ws.Save();
        return ws;
    }

    /// <summary>Deletes sandboxes whose state.json (or folder) was last written longer ago than <paramref name="age"/>. Returns how many went.</summary>
    public static int PurgeOlderThan(TimeSpan age, string? sandboxBase = null)
    {
        var dir = sandboxBase ?? DefaultSandboxBase;
        if (!Directory.Exists(dir)) return 0;
        int n = 0;
        foreach (var d in Directory.EnumerateDirectories(dir))
        {
            var state = Path.Combine(d, "state.json");
            var last = File.Exists(state) ? File.GetLastWriteTimeUtc(state) : Directory.GetLastWriteTimeUtc(d);
            if (DateTime.UtcNow - last <= age) continue;
            try { Formats.Code.RunCopy.RemoveTree(d); n++; } // a run copy's junctions go as links, their targets stay
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return n;
    }

    // ---------- paths ----------

    /// <summary>The canonical relative path ("" for the root). Refuses '..', other drives, ':' streams and reparse points below the root.</summary>
    public string Resolve(string path)
    {
        path = (path ?? "").Trim();
        string rel;
        if (Path.IsPathFullyQualified(path))
        {
            var full = Path.GetFullPath(path).TrimEnd('\\', '/');
            if (!SafePaths.Under(full, Root)) throw new ArgumentException("작업 폴더 밖입니다: " + path);
            rel = full[Root.Length..];
        }
        else if (Path.IsPathRooted(path)) throw new ArgumentException("작업 폴더 기준 상대 경로여야 합니다: " + path);
        else rel = path;
        if (rel.Contains(':')) throw new ArgumentException("':'는 쓸 수 없습니다: " + path);
        var parts = rel.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToArray();
        if (parts.Contains("..")) throw new ArgumentException("'..'는 쓸 수 없습니다: " + path);
        if (parts.FirstOrDefault(p => DeviceName.IsMatch(p.TrimEnd('.', ' '))) is { } dev) throw new ArgumentException("장치 이름은 쓸 수 없습니다: " + dev);
        // GetFullPath drops trailing dots and spaces the way Windows does, so "a." and "a" are one path.
        var canon = Path.GetFullPath(Path.Combine([Root, .. parts])).TrimEnd('\\', '/');
        if (!SafePaths.Under(canon, Root)) throw new ArgumentException("작업 폴더 밖입니다: " + path);
        var cur = Root;
        foreach (var part in canon[Root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            cur = Path.Combine(cur, part);
            FileAttributes a;
            try { a = File.GetAttributes(cur); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { break; }
            if ((a & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("바로가기(재분석 지점)는 건드릴 수 없습니다: " + cur);
        }
        return canon[Root.Length..].TrimStart('\\');
    }

    string FileRel(string path)
    {
        var rel = Resolve(path);
        return rel.Length == 0 ? throw new ArgumentException("파일 경로가 필요합니다.") : rel;
    }

    public string FullOriginal(string rel) => Path.Combine(Root, Resolve(rel));
    string Overlay(string rel) => Path.Combine(Files, rel);
    bool InOverlay(string rel) => File.Exists(Overlay(rel));

    public bool Exists(string rel)
    {
        rel = Resolve(rel);
        if (InOverlay(rel) || Directory.Exists(Overlay(rel))) return true;
        var orig = Path.Combine(Root, rel);
        return !_s.Deleted.Contains(rel) && (File.Exists(orig) || Directory.Exists(orig));
    }

    bool FileExists(string rel) => InOverlay(rel) || !_s.Deleted.Contains(rel) && File.Exists(Path.Combine(Root, rel));

    public string PathToRead(string rel)
    {
        rel = FileRel(rel);
        return InOverlay(rel) ? Overlay(rel) : Path.Combine(Root, rel);
    }

    // ---------- listing ----------

    public IReadOnlyList<WsEntry> List(string relDir = "", string? pattern = null, bool recursive = false, int max = 500)
    {
        var dir = Resolve(relDir);
        if (pattern is not null && (pattern.IndexOfAny(['\\', '/', ':']) >= 0 || pattern.Contains(".."))) throw new ArgumentException("패턴에 경로를 넣을 수 없습니다: " + pattern);
        // Reparse points are skipped so a junction never leads the walk out of the root.
        var walk = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint, RecurseSubdirectories = recursive };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<WsEntry>();
        foreach (var (top, overlay) in new[] { (Overlay(dir), true), (Path.Combine(Root, dir), false) })
        {
            if (!Directory.Exists(top)) continue;
            var baseDir = overlay ? Files : Root;
            foreach (var full in Directory.EnumerateFileSystemEntries(top, pattern ?? "*", walk))
            {
                if (list.Count >= max) return list;
                var rel = full[(baseDir.Length + 1)..];
                if (!seen.Add(rel) || !overlay && _s.Deleted.Contains(rel)) continue;
                var info = new FileInfo(full);
                bool isDir = (info.Attributes & FileAttributes.Directory) != 0;
                var orig = Path.Combine(Root, rel);
                ChangeKind? change = !overlay ? null
                    : isDir ? (Directory.Exists(orig) ? null : ChangeKind.Added)
                    : KindOf(rel);
                list.Add(new WsEntry(rel, isDir, isDir ? 0 : info.Length, info.LastWriteTime, change));
            }
        }
        return list;
    }

    ChangeKind KindOf(string overlayRel) =>
        _s.Moves.ContainsKey(overlayRel) ? ChangeKind.Moved : File.Exists(Path.Combine(Root, overlayRel)) ? ChangeKind.Modified : ChangeKind.Added;

    // ---------- changing ----------

    /// <summary>The overlay file to write <paramref name="rel"/> into; the first write copies the original in. Starts one undo step.</summary>
    public string PathToWrite(string rel)
    {
        rel = FileRel(rel);
        BeginStep(rel);
        Fork(rel);
        var dest = Overlay(rel);
        if (!File.Exists(dest))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var orig = Path.Combine(Root, rel);
            if (!_s.Deleted.Contains(rel) && File.Exists(orig)) File.Copy(orig, dest);
            else File.WriteAllBytes(dest, []);
        }
        _s.Deleted.Remove(rel);
        Save();
        return dest;
    }

    public void Create(string rel, byte[] content)
    {
        rel = FileRel(rel);
        BeginStep(rel);
        Fork(rel);
        var dest = Overlay(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.WriteAllBytes(dest, content);
        _s.Deleted.Remove(rel);
        Save();
    }

    public void Move(string from, string to)
    {
        from = FileRel(from); to = FileRel(to);
        if (!FileExists(from)) throw new FileNotFoundException("파일이 없습니다: " + from);
        if (from.Equals(to, StringComparison.OrdinalIgnoreCase)) return;
        if (Exists(to)) throw new IOException("이미 있습니다: " + to);
        BeginStep(from, to);
        Fork(from); Fork(to);
        var src = PathToRead(from);
        var dest = Overlay(to);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(src, dest, true);
        string? origin = _s.Moves.Remove(from, out var o) ? o : File.Exists(Path.Combine(Root, from)) ? from : null;
        Hide(from);
        _s.Deleted.Remove(to);
        if (origin is not null && !origin.Equals(to, StringComparison.OrdinalIgnoreCase)) _s.Moves[to] = origin;
        Save();
    }

    public void Delete(string rel)
    {
        rel = FileRel(rel);
        if (!FileExists(rel)) throw new FileNotFoundException("파일이 없습니다: " + rel);
        BeginStep(rel);
        Fork(rel);
        _s.Moves.Remove(rel);
        Hide(rel);
        Save();
    }

    /// <summary>Takes <paramref name="rel"/> out of the overlay and tombstones the original if there is one.</summary>
    void Hide(string rel)
    {
        if (InOverlay(rel)) File.Delete(Overlay(rel));
        if (File.Exists(Path.Combine(Root, rel))) _s.Deleted.Add(rel);
    }

    /// <summary>Records the original's hash the first time <paramref name="rel"/> is touched ("" = no original).</summary>
    void Fork(string rel)
    {
        if (_s.Hashes.ContainsKey(rel)) return;
        _s.Hashes[rel] = HashOf(Path.Combine(Root, rel));
    }

    static string HashOf(string path)
    {
        if (!File.Exists(path)) return "";
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    public IReadOnlyList<WsChange> Changes()
    {
        var list = new List<WsChange>();
        if (Directory.Exists(Files))
            foreach (var full in Directory.EnumerateFiles(Files, "*", new EnumerationOptions { RecurseSubdirectories = true }))
            {
                var rel = full[(Files.Length + 1)..];
                var kind = KindOf(rel);
                list.Add(new WsChange(rel, kind, kind == ChangeKind.Moved ? _s.Moves[rel] : null));
            }
        var moved = _s.Moves.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        list.AddRange(_s.Deleted.Where(d => !moved.Contains(d)).Select(d => new WsChange(d, ChangeKind.Deleted, null)));
        return list;
    }

    // ---------- undo ----------

    /// <summary>Saves the overlay copies of <paramref name="rels"/> and the state as they are before this change.</summary>
    void BeginStep(params string[] rels)
    {
        var dir = Path.Combine(Sandbox, "undo", _s.Steps.Count.ToString());
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "state.json"), JsonSerializer.Serialize(_s with { Steps = [] }, Json));
        foreach (var rel in rels.Where(InOverlay))
        {
            var copy = Path.Combine(dir, "files", rel);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(Overlay(rel), copy);
        }
        _s.Steps.Add(rels);
    }

    /// <summary>Undoes the last <paramref name="steps"/> changes; returns how many were undone.</summary>
    public int Undo(int steps = 1)
    {
        int done = 0;
        for (; done < steps && _s.Steps.Count > 0; done++)
        {
            int n = _s.Steps.Count - 1;
            var dir = Path.Combine(Sandbox, "undo", n.ToString());
            foreach (var rel in _s.Steps[n])
            {
                if (InOverlay(rel)) File.Delete(Overlay(rel));
                var copy = Path.Combine(dir, "files", rel);
                if (File.Exists(copy)) { Directory.CreateDirectory(Path.GetDirectoryName(Overlay(rel))!); File.Copy(copy, Overlay(rel)); }
            }
            var before = JsonSerializer.Deserialize<State>(File.ReadAllText(Path.Combine(dir, "state.json")))!;
            _s.Hashes.Clear(); foreach (var kv in before.Hashes) _s.Hashes[kv.Key] = kv.Value;
            _s.Moves.Clear(); foreach (var kv in before.Moves) _s.Moves[kv.Key] = kv.Value;
            _s.Deleted.Clear(); _s.Deleted.UnionWith(before.Deleted);
            _s.Steps.RemoveAt(n);
            Directory.Delete(dir, true);
            Save();
        }
        return done;
    }

    // ---------- results ----------

    /// <summary>
    /// Writes the overlay over the originals and recycles tombstoned originals. A file whose original changed since it
    /// was forked (SHA-256) is a conflict and stays in the sandbox; so does a move whose source changed, and a file that
    /// could not be written or recycled (locked, cancelled), or whose path no longer resolves (a junction made since). The rest apply.
    /// </summary>
    public ApplyResult Apply()
    {
        // Resolved again now: a junction created below the root after the edit must not be followed.
        string? Safe(string rel) { try { return FullOriginal(rel); } catch (ArgumentException) { return null; } }
        bool Changed(string rel) => Safe(rel) is not { } full || _s.Hashes.TryGetValue(rel, out var h) && h != HashOf(full);
        var changes = Changes();
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in changes)
            if (Changed(c.Path) || c.From is not null && Changed(c.From)) { conflicts.Add(c.Path); if (c.From is not null) conflicts.Add(c.From); }
        foreach (var d in _s.Deleted) if (Changed(d)) conflicts.Add(d);
        var written = new List<string>();
        var deleted = new List<string>();
        foreach (var c in changes.Where(c => c.Kind != ChangeKind.Deleted && !conflicts.Contains(c.Path)))
        {
            var dest = FullOriginal(c.Path);
            try { Directory.CreateDirectory(Path.GetDirectoryName(dest)!); File.Copy(Overlay(c.Path), dest, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { conflicts.Add(c.Path); if (c.From is not null) conflicts.Add(c.From); continue; }
            File.Delete(Overlay(c.Path));
            _s.Moves.Remove(c.Path);
            _s.Hashes.Remove(c.Path);
            written.Add(c.Path);
        }
        foreach (var rel in _s.Deleted.Where(d => !conflicts.Contains(d)).ToList())
        {
            var orig = FullOriginal(rel);
            try { if (File.Exists(orig)) Recycler(orig); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { conflicts.Add(rel); continue; }
            _s.Deleted.Remove(rel);
            _s.Hashes.Remove(rel);
            deleted.Add(rel);
        }
        // Applied changes cannot be undone from here; what is left is the conflicts.
        _s.Steps.Clear();
        var undo = Path.Combine(Sandbox, "undo");
        if (Directory.Exists(undo)) Directory.Delete(undo, true);
        Save();
        return new ApplyResult(written, deleted, conflicts.ToList());
    }

    /// <summary>
    /// Copies the changed files (not deletions) to <paramref name="destFolder"/> under their relative paths. Never
    /// overwrites: a file already there (or one that cannot be written) is listed in Conflicts and left alone.
    /// </summary>
    public ApplyResult SaveAs(string destFolder)
    {
        var dest = SafePaths.CheckUserPath(destFolder, _userRoot);
        if (SafePaths.Under(dest, Root)) throw new ArgumentException("작업 폴더 안에는 저장할 수 없습니다: " + dest);
        if (SafePaths.Under(Root, dest)) throw new ArgumentException("작업 폴더를 품은 폴더에는 저장할 수 없습니다: " + dest);
        var written = new List<string>();
        var conflicts = new List<string>();
        foreach (var c in Changes().Where(c => c.Kind != ChangeKind.Deleted))
        {
            var target = Path.Combine(dest, c.Path);
            try { Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(Overlay(c.Path), target, false); written.Add(c.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { conflicts.Add(c.Path); }
        }
        return new ApplyResult(written, [], conflicts);
    }

    /// <summary>Deletes the sandbox; the junctions of its run copy go as links, the folders they point at stay.</summary>
    public void Discard() => Formats.Code.RunCopy.RemoveTree(Sandbox);

    // ---------- diff ----------

    /// <summary>A unified diff of one change, or of all changes when <paramref name="rel"/> is null. Non-text files show sizes and a diff of their extracted text.</summary>
    public string Diff(string? rel = null, int maxChars = 4500)
    {
        var changes = Changes();
        if (rel is not null)
        {
            var r = FileRel(rel);
            changes = changes.Where(c => c.Path.Equals(r, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        var sb = new StringBuilder();
        foreach (var c in changes)
        {
            var oldRel = c.From ?? c.Path;
            string? oldPath = c.Kind == ChangeKind.Added ? null : Path.Combine(Root, oldRel);
            string? newPath = c.Kind == ChangeKind.Deleted ? null : Overlay(c.Path);
            sb.Append("--- ").Append(c.Kind == ChangeKind.Added ? "(없음)" : oldRel).Append('\n');
            sb.Append("+++ ").Append(c.Kind == ChangeKind.Deleted ? "(없음)" : c.Path).Append('\n');
            string? oldText = TextOf(oldPath), newText = TextOf(newPath);
            if ((oldPath is not null && oldText is null) || (newPath is not null && newText is null))
            {
                sb.Append($"크기: {SizeOf(oldPath)} → {SizeOf(newPath)} 바이트\n");
                oldText = oldPath is null ? "" : DocumentText.Extract(oldPath, maxChars) ?? "";
                newText = newPath is null ? "" : DocumentText.Extract(newPath, maxChars) ?? "";
            }
            Unified(sb, oldText ?? "", newText ?? "");
            if (sb.Length > maxChars) break;
        }
        return sb.Length > maxChars ? sb.ToString(0, maxChars) + "\n…(잘림)" : sb.ToString();
    }

    static long SizeOf(string? path) => path is not null && File.Exists(path) ? new FileInfo(path).Length : 0;

    /// <summary>The file as UTF-8 text, or null when it is not text (NUL byte, invalid UTF-8, over 2MB). Missing → "".</summary>
    static string? TextOf(string? path)
    {
        if (path is null || !File.Exists(path)) return "";
        if (new FileInfo(path).Length > 2_000_000) return null;
        var bytes = File.ReadAllBytes(path);
        if (Array.IndexOf(bytes, (byte)0) >= 0) return null;
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
        catch (DecoderFallbackException) { return null; }
    }

    static void Unified(StringBuilder sb, string oldText, string newText)
    {
        const int Context = 3;
        // A final newline is not a line of its own.
        static string Chomp(string t) => t.EndsWith("\r\n") ? t[..^2] : t.EndsWith('\n') ? t[..^1] : t;
        var lines = InlineDiffBuilder.Diff(Chomp(oldText), Chomp(newText), ignoreWhiteSpace: false).Lines;
        var near = new bool[lines.Count];
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].Type is ChangeType.Inserted or ChangeType.Deleted)
                for (int j = Math.Max(0, i - Context); j <= Math.Min(lines.Count - 1, i + Context); j++) near[j] = true;
        int oldNo = 1, newNo = 1;
        for (int i = 0; i < lines.Count;)
        {
            if (!near[i]) { Advance(lines[i], ref oldNo, ref newNo); i++; continue; }
            int end = i;
            while (end < lines.Count && near[end]) end++;
            int oldCount = lines.Skip(i).Take(end - i).Count(l => l.Type != ChangeType.Inserted);
            int newCount = lines.Skip(i).Take(end - i).Count(l => l.Type != ChangeType.Deleted);
            sb.Append($"@@ -{oldNo},{oldCount} +{newNo},{newCount} @@\n");
            for (; i < end; i++)
            {
                var l = lines[i];
                sb.Append(l.Type switch { ChangeType.Inserted => '+', ChangeType.Deleted => '-', _ => ' ' }).Append(l.Text).Append('\n');
                Advance(l, ref oldNo, ref newNo);
            }
        }
    }

    static void Advance(DiffPiece l, ref int oldNo, ref int newNo)
    {
        if (l.Type != ChangeType.Inserted) oldNo++;
        if (l.Type != ChangeType.Deleted) newNo++;
    }

    // ---------- state ----------

    void Save() => File.WriteAllText(Path.Combine(Sandbox, "state.json"), JsonSerializer.Serialize(_s, Json));

    /// <summary>state.json: the original folder, original hashes ("" = none), tombstones, moves (target → original) and undo steps (paths each touched).</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    sealed record State
    {
        public string Root { get; init; } = "";
        public Dictionary<string, string> Hashes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Deleted { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Moves { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string[]> Steps { get; init; } = [];
    }
}
