using Quicklight.Core.Native;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>
/// 실행은 원본 폴더가 아니라 "실행 사본"에서 한다: 샌드박스의 겹친 결과를 합친 전체 트리 (<c>sandbox\&lt;id&gt;\run</c>).
/// The original tree is copied, then the overlay files go over it and tombstoned files (deleted, moved away) are left out:
/// exactly what <see cref="EditWorkspace.Changes"/> says. Big folders (<see cref="Linked"/>) are not copied but junctioned to
/// the original, so what runs there can change them (an <c>npm install</c> writes into the real node_modules). The second
/// time only what differs (size or modified time) is copied, and what is no longer wanted goes. Nothing here ever deletes
/// or writes through a junction or symbolic link: links are removed as links, and none is walked into.
/// </summary>
public static class RunCopy
{
    public const string TooBig = "폴더가 너무 커서 실행 사본을 만들 수 없습니다";

    /// <summary>Folder names that are junctioned to the original instead of copied, at any depth.</summary>
    public static readonly IReadOnlySet<string> Linked = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "node_modules", ".venv", "venv", "target", "bin", "obj", ".git", "dist", "build", "__pycache__" };

    static readonly EnumerationOptions OneLevel = new() { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
    static readonly object Gate = new(); // ponytail: one lock for every workspace; per-sandbox locks if two conversations ever run at once

    /// <summary>Where the run copy of <paramref name="ws"/> is (it may not exist yet).</summary>
    public static string Dir(EditWorkspace ws) => Path.Combine(ws.Sandbox, "run");

    /// <summary>
    /// Builds or brings up to date the run copy and returns its folder. <paramref name="maxBytes"/> and <paramref name="maxFiles"/>
    /// count what is copied (not what is junctioned); over either, InvalidOperationException(<see cref="TooBig"/>) before anything is written.
    /// </summary>
    public static string Materialize(EditWorkspace ws, long maxBytes = 300_000_000, int maxFiles = 20_000)
    {
        lock (Gate)
        {
            var run = Dir(ws);
            if (SafePaths.Under(run, ws.Root)) throw new InvalidOperationException("실행 사본이 작업 폴더 안에 생길 수 없습니다.");
            var (files, links) = Plan(ws, maxBytes, maxFiles);
            Sync(run, files, links);
            return run;
        }
    }

    // ---------- what the copy should hold ----------

    static (Dictionary<string, FileInfo> Files, Dictionary<string, string> Links) Plan(EditWorkspace ws, long maxBytes, int maxFiles)
    {
        var changes = ws.Changes();
        var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in changes)
        {
            if (c.Kind == ChangeKind.Deleted) gone.Add(c.Path);
            if (c.From is not null) gone.Add(c.From);
        }
        // The walk stops early only past what the tombstones could still take away.
        long goneBytes = gone.Sum(g => new FileInfo(Path.Combine(ws.Root, g)) is { Exists: true } f ? f.Length : 0);
        var files = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        var stack = new Stack<string>([""]);
        while (stack.Count > 0)
        {
            var rel = stack.Pop();
            foreach (var info in new DirectoryInfo(Path.Combine(ws.Root, rel)).EnumerateFileSystemInfos("*", OneLevel))
            {
                var r = rel.Length == 0 ? info.Name : rel + "\\" + info.Name;
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue; // the user's own link: neither followed, copied nor linked
                if (info is DirectoryInfo d)
                {
                    if (!Linked.Contains(d.Name)) stack.Push(r);
                    else if (SafePaths.Under(d.FullName, ws.Root)) links[r] = d.FullName;
                    continue;
                }
                files[r] = (FileInfo)info;
                bytes += files[r].Length;
                if (files.Count > maxFiles + gone.Count || bytes > maxBytes + goneBytes) throw new InvalidOperationException(TooBig);
            }
        }
        foreach (var c in changes.Where(c => c.Kind != ChangeKind.Deleted)) files[c.Path] = new FileInfo(ws.PathToRead(c.Path));
        foreach (var g in gone) files.Remove(g);
        // An edited file inside a linked folder cannot go in without writing into the original through the link: left out.
        foreach (var r in files.Keys.Where(r => links.Keys.Any(l => r.StartsWith(l + "\\", StringComparison.OrdinalIgnoreCase))).ToList()) files.Remove(r);
        if (files.Count > maxFiles || files.Values.Sum(f => f.Length) > maxBytes) throw new InvalidOperationException(TooBig);
        return (files, links);
    }

    // ---------- making the copy so ----------

    static void Sync(string run, Dictionary<string, FileInfo> files, Dictionary<string, string> links)
    {
        if (Directory.Exists(run) && IsLink(new DirectoryInfo(run))) Directory.Delete(run); // the link only
        Directory.CreateDirectory(run);
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in files.Keys.Concat(links.Keys))
            for (var p = Path.GetDirectoryName(rel); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p)) dirs.Add(p);
        Prune(run, "", files, links, dirs);
        foreach (var (rel, target) in links)
        {
            var link = Path.Combine(run, rel);
            if (Directory.Exists(link)) continue; // kept by Prune: a link to this very target
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            Junction.Create(link, target);
        }
        foreach (var (rel, src) in files)
        {
            var dest = new FileInfo(Path.Combine(run, rel));
            if (dest.Exists && dest.Length == src.Length && dest.LastWriteTimeUtc == src.LastWriteTimeUtc) continue;
            Directory.CreateDirectory(dest.DirectoryName!);
            if (dest.Exists && dest.IsReadOnly) dest.IsReadOnly = false;
            File.Copy(src.FullName, dest.FullName, overwrite: true); // keeps the modified time: the next sync compares against it
            dest.Refresh();
            if (dest.IsReadOnly) dest.IsReadOnly = false;
        }
    }

    /// <summary>Removes what is in the copy but not wanted, folder by folder; a link is kept only when it is a wanted one to the same target.</summary>
    static void Prune(string run, string rel, Dictionary<string, FileInfo> files, Dictionary<string, string> links, HashSet<string> dirs)
    {
        foreach (var e in new DirectoryInfo(Path.Combine(run, rel)).EnumerateFileSystemInfos("*", OneLevel).ToList())
        {
            var r = rel.Length == 0 ? e.Name : rel + "\\" + e.Name;
            if (IsLink(e))
            {
                if (e is DirectoryInfo && links.TryGetValue(r, out var target) && SameFolder(e.LinkTarget, target)) continue;
                Unlink(e);
            }
            else if (e is DirectoryInfo)
            {
                if (dirs.Contains(r)) Prune(run, r, files, links, dirs);
                else RemoveTree(e.FullName);
            }
            else if (!files.ContainsKey(r)) DeleteFile((FileInfo)e);
        }
    }

    static bool SameFolder(string? linkTarget, string target) =>
        linkTarget is not null && Path.TrimEndingDirectorySeparator(linkTarget.StartsWith(@"\??\", StringComparison.Ordinal) ? linkTarget[4..] : linkTarget)
            .Equals(Path.TrimEndingDirectorySeparator(target), StringComparison.OrdinalIgnoreCase);

    // ---------- deleting without following links ----------

    static bool IsLink(FileSystemInfo e) => (e.Attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>Removes the link itself (RemoveDirectory / DeleteFile on a reparse point leave the target alone).</summary>
    static void Unlink(FileSystemInfo e)
    {
        if (e is DirectoryInfo) Directory.Delete(e.FullName, recursive: false);
        else File.Delete(e.FullName);
    }

    static void DeleteFile(FileInfo f)
    {
        if (f.IsReadOnly) f.IsReadOnly = false;
        f.Delete();
    }

    /// <summary>
    /// Deletes a folder and everything in it, but never anything a junction or symbolic link below it points at: a link is
    /// removed as a link before anything walks it. Used for the run copy and for whole sandboxes (discard, the 7-day purge).
    /// </summary>
    public static void RemoveTree(string path)
    {
        var dir = new DirectoryInfo(path);
        if (!dir.Exists) return;
        if (IsLink(dir)) { Unlink(dir); return; }
        foreach (var e in dir.EnumerateFileSystemInfos("*", OneLevel).ToList())
        {
            if (IsLink(e)) Unlink(e);
            else if (e is DirectoryInfo) RemoveTree(e.FullName);
            else DeleteFile((FileInfo)e);
        }
        if (dir.Attributes.HasFlag(FileAttributes.ReadOnly)) dir.Attributes &= ~FileAttributes.ReadOnly;
        dir.Delete(recursive: false);
    }
}
