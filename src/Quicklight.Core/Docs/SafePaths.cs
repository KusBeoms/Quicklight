namespace Quicklight.Core.Docs;

/// <summary>Path rules for tools that change the user's files.</summary>
public static class SafePaths
{
    static readonly string Profile = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd('\\', '/');

    /// <summary>The normalized path if it is allowed (absolute, inside <paramref name="root"/>, not AppData, nothing hidden/system/reparse on the way); otherwise ArgumentException.</summary>
    /// <param name="root">A full path without a trailing separator; the user profile when null.</param>
    public static string CheckUserPath(string? path, string? root = null)
    {
        root ??= Profile;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new ArgumentException("절대 경로여야 합니다: " + path);
        if (path.Split('\\', '/').Contains("..")) throw new ArgumentException("'..'는 쓸 수 없습니다: " + path);
        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\', '/'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { throw new ArgumentException("잘못된 경로입니다: " + path); }
        if (full.StartsWith(@"\\", StringComparison.Ordinal) && !root.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException("네트워크/장치 경로는 쓸 수 없습니다.");
        if (Path.GetPathRoot(full)?.TrimEnd('\\', '/').Equals(full, StringComparison.OrdinalIgnoreCase) == true) throw new ArgumentException("드라이브 루트는 쓸 수 없습니다.");
        if (!Under(full, root)) throw new ArgumentException("사용자 폴더 밖입니다: " + full);
        if (Under(full, Path.Combine(root, "AppData"))) throw new ArgumentException("AppData는 건드릴 수 없습니다: " + full);
        // Every existing piece below the root: a junction or hidden/system item anywhere on the way is refused.
        var cur = root;
        foreach (var part in full[root.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            cur = Path.Combine(cur, part);
            FileAttributes a;
            try { a = File.GetAttributes(cur); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { break; }
            if ((a & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) != 0) throw new ArgumentException("숨김/시스템/바로가기 항목은 건드릴 수 없습니다: " + cur);
        }
        return full;
    }

    /// <summary><paramref name="path"/> is <paramref name="dir"/> or below it (compared up to the separator).</summary>
    internal static bool Under(string path, string dir) => path.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || path.Equals(dir, StringComparison.OrdinalIgnoreCase);
}
