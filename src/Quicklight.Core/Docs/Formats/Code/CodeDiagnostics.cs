using System.Text.RegularExpressions;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>
/// Compiler error lines as one shape, <c>파일:줄:열: 메시지</c> (no 열 when the compiler gives none): MSVC and MSBuild
/// <c>file(line,col): error C…: msg [project]</c>, gcc/clang/rustc/javac <c>file:line:col: error: msg</c>. Files in the run copy
/// are named relative to it, a diagnostic MSBuild prints twice stays once, every other line is kept as it is.
/// </summary>
public static class CodeDiagnostics
{
    const string Message = @"\s*(?<m>(fatal error|error|warning|note)\b.*)$";
    static readonly Regex Msvc = new(@"^\s*(?<f>.+?)\((?<l>\d+)(,(?<c>\d+))?(,\d+,\d+)?\)\s*:" + Message, RegexOptions.CultureInvariant);
    static readonly Regex Gcc = new(@"^(?<f>([A-Za-z]:)?[^:]+):(?<l>\d+):((?<c>\d+):)?" + Message, RegexOptions.CultureInvariant);
    static readonly Regex Project = new(@"\s+\[[^\[\]]+proj(::[^\[\]]*)?\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Tidy(string output, string runDir)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var m = Msvc.Match(line);
            if (!m.Success) m = Gcc.Match(line);
            if (!m.Success) { lines.Add(line); continue; }
            var file = m.Groups["f"].Value;
            if (file.StartsWith(runDir + "\\", StringComparison.OrdinalIgnoreCase)) file = file[(runDir.Length + 1)..];
            else if (file.StartsWith(@".\", StringComparison.Ordinal) || file.StartsWith("./", StringComparison.Ordinal)) file = file[2..];
            var column = m.Groups["c"].Success ? ":" + m.Groups["c"].Value : "";
            var tidy = $"{file}:{m.Groups["l"].Value}{column}: {Project.Replace(m.Groups["m"].Value, "")}";
            if (seen.Add(tidy)) lines.Add(tidy);
        }
        return string.Join('\n', lines);
    }
}
