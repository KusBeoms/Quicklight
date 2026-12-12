using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Quicklight.Core.Ai;

/// <summary>
/// Files where passwords and keys live (.env, SSH keys, certificates, cloud credentials). A tool request that names one
/// is marked sensitive, and the permission gate asks for it at every level.
/// </summary>
public static partial class SensitiveFiles
{
    static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", "authorized_keys", ".npmrc", ".pypirc", ".netrc", "_netrc", ".git-credentials",
        ".htpasswd", "credentials", "credentials.json", "secrets.json", "secrets.yaml", "secrets.yml", "wallet.dat",
    };
    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pem", ".key", ".p12", ".pfx", ".jks", ".keystore", ".ppk", ".kdbx", ".ovpn", ".asc", ".gpg", ".crt", ".cer", ".der", ".p8",
    };
    static readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase) { ".ssh", ".aws", ".azure", ".gnupg", ".kube", ".docker", ".gcloud" };
    static readonly HashSet<string> SecretNameExtensions = new(StringComparer.OrdinalIgnoreCase) { "", ".json", ".txt", ".yaml", ".yml", ".ini", ".toml", ".cfg" };
    static readonly string[] SecretWords = ["token", "secret", "apikey", "api_key"];
    static readonly HashSet<string> ScriptExtensions = new(StringComparer.OrdinalIgnoreCase) { ".py", ".js", ".ps1", ".bat", ".cmd", ".sh" };
    /// <summary>Source code: there a word outside quotes is a name of the program's, a file only when it is written as a path.</summary>
    static readonly HashSet<string> SourceExtensions = new(StringComparer.OrdinalIgnoreCase) { ".ts", ".tsx", ".mjs", ".cjs" };
    /// <summary>Source code where only "…" is a string: ' is a character or a Rust lifetime, and pairing two of those would make code a string.</summary>
    static readonly HashSet<string> DoubleQuoted = new(StringComparer.OrdinalIgnoreCase) { ".java", ".cs", ".rs", ".c", ".h", ".cpp", ".cc", ".cxx", ".hpp", ".hh", ".hxx" };
    const int MaxScriptBytes = 1 << 20;

    public static bool IsSensitive(string fullPath)
    {
        var parts = fullPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        for (int i = 0; i < parts.Length; i++)
            if (Folders.Contains(parts[i]) || (i > 0 && parts[i].Equals("gcloud", StringComparison.OrdinalIgnoreCase) && parts[i - 1].Equals(".config", StringComparison.OrdinalIgnoreCase)))
                return true;
        var name = parts[^1];
        var lower = name.ToLowerInvariant();
        var ext = Path.GetExtension(lower);
        return Names.Contains(name) || Extensions.Contains(ext)
            || lower.StartsWith(".env.") || lower.EndsWith(".env") || lower.EndsWith("_rsa")
            || (lower.StartsWith("client_secret") && ext == ".json") || (lower.StartsWith("service-account") && ext == ".json")
            || (SecretNameExtensions.Contains(ext) && SecretWords.Any(lower.Contains));
    }

    /// <summary>인자 JSON 의 모든 문자열 값 중 경로로 보이는 것을 baseDir 기준으로 풀어 판단. 처음 걸린 경로, 없으면 null.</summary>
    public static string? InArgs(JsonObject args, string? baseDir) => Strings(args).Select(s => Check(s, baseDir)).FirstOrDefault(p => p is not null);

    static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(kv => Strings(kv.Value)),
        JsonArray a => a.SelectMany(Strings),
        JsonValue v when v.TryGetValue<string>(out var s) => [s],
        _ => [],
    };

    /// <summary>
    /// 명령줄의 낱말(따옴표, = 뒤 값 포함)과, 명령이 실행하는 스크립트·소스 파일(baseDir 안)의 글을 검사.
    /// <paramref name="sources"/>: 명령줄에 이름이 없는 소스 파일 (dotnet, cargo).
    /// </summary>
    public static string? InCommand(string commandLine, string baseDir, IEnumerable<string>? sources = null)
    {
        var words = Words(Environment.ExpandEnvironmentVariables(commandLine), code: false).ToList();
        if (InWords(words, baseDir) is { } hit) return hit;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir)) + Path.DirectorySeparatorChar;
        foreach (var w in words.Concat(sources ?? []))
        {
            if (Resolve(w, baseDir) is not { } script || !script.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            var ext = Path.GetExtension(script);
            bool source = SourceExtensions.Contains(ext) || DoubleQuoted.Contains(ext);
            if (!source && !ScriptExtensions.Contains(ext)) continue;
            try
            {
                var info = new FileInfo(script);
                if (!info.Exists || info.Length > MaxScriptBytes) continue;
                var text = File.ReadAllText(script);
                var inside = source ? Words(text, code: true, DoubleQuoted.Contains(ext) ? CodeWord() : Word(), pathsOnly: true) : Words(text, code: true);
                if (InWords(inside, baseDir) is { } inScript) return $"{inScript} ({Path.GetFileName(script)} 안)";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    static string? InWords(IEnumerable<string> words, string baseDir) =>
        words.SelectMany(w => w.Contains('=') ? [w, w[(w.IndexOf('=') + 1)..]] : new[] { w }).Select(w => Check(w, baseDir)).FirstOrDefault(p => p is not null);

    /// <summary>
    /// Quoted strings (without the quotes) and runs between spaces and the shell's operators. The inside of a quoted string
    /// is split again as code (<c>python -c "open('.env')"</c>). In code an unquoted word ending in a member access
    /// <c>.env</c> (<c>process.env</c>, <c>import.meta.env</c>) is not a file name; a quoted one (<c>'prod.env'</c>) is.
    /// </summary>
    /// <param name="word">What a word is (<see cref="Word"/> by default).</param>
    /// <param name="pathsOnly">A word outside quotes counts only with a folder in it (source code: <c>kv.Key</c>, <c>.env(…)</c> are no files).</param>
    static IEnumerable<string> Words(string text, bool code, Regex? word = null, bool pathsOnly = false)
    {
        foreach (Match m in (word ?? Word()).Matches(text))
        {
            var v = m.Value;
            bool quoted = v[0] is '"' or '\'';
            var inner = quoted ? v[1..^1] : v;
            if (inner.Length == 0 || !quoted && pathsOnly && inner.IndexOfAny(['\\', '/']) < 0 && !inner.StartsWith('~')) continue;
            if (quoted || !code || !MemberEnv().IsMatch(inner)) yield return inner;
            if (quoted) foreach (var w in Words(inner, code: true)) yield return w;
        }
    }

    [GeneratedRegex(@"[\w$\]]\.env$", RegexOptions.IgnoreCase)]
    private static partial Regex MemberEnv();

    [GeneratedRegex("""
        "[^"\r\n]*"|'[^'\r\n]*'|[^\s&|<>()"',;`]+
        """)]
    private static partial Regex Word();

    [GeneratedRegex("""
        "[^"\r\n]*"|[^\s&|<>()"',;`]+
        """)]
    private static partial Regex CodeWord();

    /// <summary>
    /// The full path of <paramref name="s"/> when it is sensitive, else null. A relative bare word (no separator, no dot,
    /// nothing by that name there) counts only by an exact name from the table (<c>id_rsa</c>, <c>credentials</c>): "token"
    /// or "secret" in prose or code is not a file.
    /// </summary>
    static string? Check(string s, string? baseDir)
    {
        if (Resolve(s, baseDir) is not { } full || !IsSensitive(full)) return null;
        s = s.Trim();
        if (Path.IsPathFullyQualified(s) || s.StartsWith('~') || s.IndexOfAny(['\\', '/', '.']) >= 0 || Path.Exists(full)) return full;
        var lower = s.ToLowerInvariant();
        return Names.Contains(lower) || lower.EndsWith("_rsa") ? full : null;
    }

    /// <summary>A string as a full path: absolute ones always, relative ones only against <paramref name="baseDir"/>.</summary>
    static string? Resolve(string s, string? baseDir)
    {
        s = s.Trim();
        if (s.Length == 0 || s.Contains("://") || s.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
        if (s.StartsWith('~')) s = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + s[1..];
        try
        {
            if (Path.IsPathFullyQualified(s)) return Path.GetFullPath(s);
            if (baseDir is null) return null;
            return Path.GetFullPath(s, baseDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }
}
