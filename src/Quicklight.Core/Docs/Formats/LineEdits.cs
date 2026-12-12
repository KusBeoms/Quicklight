using System.Text;
using System.Text.RegularExpressions;

namespace Quicklight.Core.Docs.Formats;

/// <summary>
/// Line-oriented edits on the text of a <see cref="TextFile"/> (any text format: txt, md, code). Text has '\n' line breaks;
/// line numbers are 1-based. A final line break ends the last line, it does not start another: "a\nb\n" has 2 lines and
/// keeps its final break after every edit (a file without one stays without). Input text may use "\r\n" and is normalized.
/// Errors are ArgumentException with a Korean message for the model; nothing here touches a file.
/// </summary>
public static class LineEdits
{
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    const int MaxLineChars = 800;

    public static string Normalize(string s) => s.Replace("\r\n", "\n");

    /// <summary>The lines of <paramref name="text"/> (none for an empty text).</summary>
    public static List<string> Lines(string text) => Split(Normalize(text), out _);

    public static int LineCount(string text) => Lines(text).Count;

    static List<string> Split(string text, out bool final)
    {
        final = text.EndsWith('\n');
        if (text.Length == 0) return [];
        return [.. (final ? text[..^1] : text).Split('\n')];
    }

    static string Join(List<string> lines, bool final) => lines.Count == 0 ? "" : string.Join('\n', lines) + (final ? "\n" : "");

    /// <summary>Text to lines: one trailing break only ends the last line.</summary>
    static List<string> ToLines(string text)
    {
        text = Normalize(text);
        return [.. (text.EndsWith('\n') ? text[..^1] : text).Split('\n')];
    }

    /// <summary>Replaces lines <paramref name="from"/>..<paramref name="to"/> (both inclusive) with <paramref name="replacement"/>; an empty replacement deletes them.</summary>
    public static string ReplaceLines(string text, int from, int to, string replacement)
    {
        var lines = Split(text, out var final);
        if (lines.Count == 0) throw new ArgumentException("파일이 비어 있어 줄을 바꿀 수 없습니다. 줄을 넣으려면 삽입(after_line 0)을 쓰세요.");
        if (from < 1 || to < from || to > lines.Count) throw new ArgumentException($"줄 번호가 범위를 벗어났습니다: {from}~{to}. 이 파일은 1~{lines.Count}줄입니다.");
        lines.RemoveRange(from - 1, to - from + 1);
        if (replacement.Length > 0) lines.InsertRange(from - 1, ToLines(replacement));
        return Join(lines, final);
    }

    /// <summary>Inserts <paramref name="insertion"/> after line <paramref name="after"/> (0: at the top, the line count: at the end).</summary>
    public static string InsertAfter(string text, int after, string insertion)
    {
        var lines = Split(text, out var final);
        if (after < 0 || after > lines.Count) throw new ArgumentException($"삽입 위치(줄 {after})가 범위를 벗어났습니다: 0~{lines.Count} 사이여야 합니다 (0: 맨 위, {lines.Count}: 맨 끝).");
        if (insertion.Length == 0) throw new ArgumentException("넣을 글이 비어 있습니다.");
        bool wasEmpty = lines.Count == 0;
        lines.InsertRange(after, ToLines(insertion));
        return Join(lines, wasEmpty ? insertion.EndsWith('\n') : final);
    }

    /// <summary>
    /// Replaces occurrences of <paramref name="find"/> (a literal, or a .NET regex over the whole text with ^ and $ per line;
    /// the replacement may use $1 then) — all of them, or the first <paramref name="count"/>. Returns the new text and how many were replaced.
    /// </summary>
    public static (string Text, int Count) FindReplace(string text, string find, string replace, bool regex = false, int? count = null, TimeSpan? timeout = null)
    {
        if (find.Length == 0) throw new ArgumentException("찾을 글이 비어 있습니다.");
        find = Normalize(find);
        replace = Normalize(replace);
        int limit = count is > 0 ? count.Value : -1;
        int n = 0;
        if (!regex)
        {
            var sb = new StringBuilder();
            int pos = 0;
            for (int i; (limit < 0 || n < limit) && (i = text.IndexOf(find, pos, StringComparison.Ordinal)) >= 0; n++)
            {
                sb.Append(text, pos, i - pos).Append(replace);
                pos = i + find.Length;
            }
            return n == 0 ? (text, 0) : (sb.Append(text, pos, text.Length - pos).ToString(), n);
        }
        Regex re;
        try { re = new Regex(find, RegexOptions.Multiline | RegexOptions.CultureInvariant, timeout ?? RegexTimeout); }
        catch (ArgumentException ex) { throw new ArgumentException("정규식이 올바르지 않습니다: " + ex.Message); }
        try { return (re.Replace(text, m => { n++; return m.Result(replace); }, limit), n); }
        catch (RegexMatchTimeoutException) { throw new ArgumentException("정규식이 너무 오래 걸려 중단했습니다. 더 단순한 식이나 일반 글 찾기를 쓰세요."); }
        catch (ArgumentException ex) { throw new ArgumentException("바꿀 글이 올바르지 않습니다: " + ex.Message); }
    }

    /// <summary>
    /// Lines from <paramref name="from"/> on, each with its number and a tab, at most <paramref name="count"/> lines and about
    /// <paramref name="maxChars"/> characters; says where to go on (from_line) when it stopped early.
    /// </summary>
    public static string Numbered(string text, int from = 1, int count = 200, int maxChars = 4000)
    {
        var lines = Lines(text);
        if (lines.Count == 0) return "(빈 파일)";
        if (from < 1) from = 1;
        if (from > lines.Count) throw new ArgumentException($"시작 줄 {from}이(가) 마지막 줄({lines.Count})을 넘습니다.");
        int width = lines.Count.ToString().Length, i = from;
        var sb = new StringBuilder();
        for (; i <= lines.Count && i - from < count; i++)
        {
            var line = lines[i - 1];
            if (line.Length > MaxLineChars) line = line[..MaxLineChars] + "…(줄이 길어 잘림)";
            var row = i.ToString().PadLeft(width) + "\t" + line + "\n";
            if (i > from && sb.Length + row.Length > maxChars) break;
            sb.Append(row);
        }
        var head = $"줄 {from}~{i - 1} / 전체 {lines.Count}줄\n";
        return head + sb.ToString().TrimEnd('\n') + (i <= lines.Count ? $"\n[이어서 읽으려면 from_line={i}]" : "");
    }
}
