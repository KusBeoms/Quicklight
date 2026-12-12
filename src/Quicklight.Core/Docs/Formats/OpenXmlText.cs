using System.Text;
using System.Xml;
using DocumentFormat.OpenXml;
using A = DocumentFormat.OpenXml.Drawing;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Quicklight.Core.Docs.Formats;

/// <summary>
/// Text across the runs of one paragraph, for every Open XML format (docx, pptx). A paragraph's text is its run texts
/// (<c>w:t</c> or <c>a:t</c>) one after the other, so a word the user typed in two styles sits in two runs. Everything works on
/// a list of such text elements, so Word and DrawingML paragraphs share it; tabs, breaks and fields between runs are not part of the text.
/// </summary>
public static class OpenXmlText
{
    public static List<OpenXmlLeafTextElement> Texts(W.Paragraph p) => [.. p.Descendants<W.Text>()];

    public static List<OpenXmlLeafTextElement> Texts(A.Paragraph p) => [.. p.Descendants<A.Text>()];

    public static string TextOf(IEnumerable<OpenXmlLeafTextElement> texts) => string.Concat(texts.Select(t => t.Text));

    public static string TextOf(W.Paragraph p) => TextOf(Texts(p));

    public static string TextOf(A.Paragraph p) => TextOf(Texts(p));

    public static int Replace(W.Paragraph p, string find, string replace, int max = int.MaxValue) => Replace(Texts(p), find, replace, max);

    public static int Replace(A.Paragraph p, string find, string replace, int max = int.MaxValue) => Replace(Texts(p), find, replace, max);

    /// <summary>
    /// Replaces the first <paramref name="max"/> exact (case-sensitive) occurrences of <paramref name="find"/> in the joined text of
    /// <paramref name="runs"/>, wherever the run boundaries fall. The replacement goes into the run the match starts in, so that run's
    /// formatting stays; the other runs lose the part the match covered (a run left empty stays in place). Returns how many were replaced.
    /// The replaced text is not searched again.
    /// </summary>
    public static int Replace(IReadOnlyList<OpenXmlLeafTextElement> runs, string find, string replace, int max = int.MaxValue)
    {
        var (texts, n) = ReplaceIn([.. runs.Select(r => r.Text ?? "")], find, replace, max);
        if (n == 0) return 0;
        for (int i = 0; i < runs.Count; i++)
        {
            if (runs[i].Text == texts[i]) continue;
            runs[i].Text = texts[i];
            if (runs[i] is W.Text w && (texts[i].Length > 0 && (char.IsWhiteSpace(texts[i][0]) || char.IsWhiteSpace(texts[i][^1])))) w.Space = SpaceProcessingModeValues.Preserve;
        }
        return n;
    }

    /// <summary>The text of each run after the replacement, and how many matches there were.</summary>
    internal static (string[] Texts, int Count) ReplaceIn(string[] runs, string find, string replace, int max)
    {
        if (find.Length == 0) throw new ArgumentException("찾을 글이 비어 있습니다.");
        var all = string.Concat(runs);
        var hits = new List<int>();
        for (int i = all.IndexOf(find, StringComparison.Ordinal); i >= 0 && hits.Count < max; i = all.IndexOf(find, i + find.Length, StringComparison.Ordinal)) hits.Add(i);
        if (hits.Count == 0) return (runs, 0);

        var starts = new int[runs.Length];
        for (int i = 1; i < runs.Length; i++) starts[i] = starts[i - 1] + runs[i - 1].Length;
        var built = runs.Select(_ => new StringBuilder()).ToArray();
        // the characters of all[from..to) go back to the runs they came from
        void Keep(int from, int to)
        {
            for (int r = 0; r < runs.Length; r++)
            {
                int lo = Math.Max(from, starts[r]), hi = Math.Min(to, starts[r] + runs[r].Length);
                if (lo < hi) built[r].Append(all, lo, hi - lo);
            }
        }
        int pos = 0;
        foreach (var hit in hits)
        {
            Keep(pos, hit);
            int owner = 0;
            while (starts[owner] + runs[owner].Length <= hit) owner++; // the run holding the first character of the match
            built[owner].Append(replace);
            pos = hit + find.Length;
        }
        Keep(pos, all.Length);
        return ([.. built.Select(b => b.ToString())], hits.Count);
    }

    /// <summary>The text without the characters XML cannot hold (control characters, a lone surrogate); the SDK would refuse to save them.</summary>
    public static string XmlSafe(string s)
    {
        if (s.All(c => XmlConvert.IsXmlChar(c))) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (i + 1 < s.Length && XmlConvert.IsXmlSurrogatePair(s[i + 1], s[i])) { sb.Append(s[i]).Append(s[i + 1]); i++; }
            else if (XmlConvert.IsXmlChar(s[i])) sb.Append(s[i]);
        }
        return sb.ToString();
    }
}
