using System.Text;
using System.Xml;
using DocumentFormat.OpenXml;
using A = DocumentFormat.OpenXml.Drawing;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Quicklight.Core.Docs.Formats;

/// <summary>
/// Text across the runs of one paragraph, for every Open XML format (docx, pptx). A paragraph is a list of parts in document order:
/// its text elements (<c>w:t</c>, <c>a:t</c>) and its boundaries, the non-text things that sit between runs (tab, line break, field
/// characters and codes, note and comment references, symbols, drawings; <c>a:br</c>, <c>a:fld</c>). Text is searched and replaced across
/// the runs of one stretch between boundaries; a match that would cross a boundary is never replaced, only counted as skipped.
/// The text a reader sees (<see cref="TextOf(IEnumerable{OpenXmlElement})"/>) shows a tab as '\t' and a break as '\n', which the search
/// text never contains: a find with a tab or break matches nothing. Wrappers (hyperlink, tracked insertion, content control, smart tag)
/// are transparent, so runs on both sides of one are one stretch; the content of <c>mc:Fallback</c> (the second copy of a text box)
/// is left out. Which elements are boundaries is defined once, in <see cref="Boundaries"/>.
/// </summary>
public static class OpenXmlText
{
    /// <summary>The boundary elements by type, with what a reader sees in their place.</summary>
    static readonly Dictionary<Type, Func<OpenXmlElement, string>> Boundaries = new()
    {
        [typeof(W.TabChar)] = _ => "\t", [typeof(W.PositionalTab)] = _ => "\t",
        [typeof(W.Break)] = _ => "\n", [typeof(W.CarriageReturn)] = _ => "\n", [typeof(A.Break)] = _ => "\n",
        [typeof(W.NoBreakHyphen)] = _ => "-", [typeof(W.SoftHyphen)] = _ => "",
        [typeof(W.FieldChar)] = _ => "", [typeof(W.FieldCode)] = _ => "", [typeof(W.SimpleField)] = _ => "",
        [typeof(W.FootnoteReference)] = _ => "", [typeof(W.EndnoteReference)] = _ => "", [typeof(W.FootnoteReferenceMark)] = _ => "", [typeof(W.EndnoteReferenceMark)] = _ => "",
        [typeof(W.CommentReference)] = _ => "", [typeof(W.AnnotationReferenceMark)] = _ => "", [typeof(W.PageNumber)] = _ => "",
        [typeof(W.SymbolChar)] = _ => "", [typeof(W.Drawing)] = _ => "", [typeof(W.Picture)] = _ => "", [typeof(W.EmbeddedObject)] = _ => "",
        [typeof(A.Field)] = e => e.InnerText, // a field's result is shown, never searched
    };

    static bool IsText(OpenXmlElement e) => e is W.Text or A.Text;

    static bool Skipped(OpenXmlElement e) => e is W.ParagraphProperties or W.RunProperties or A.ParagraphProperties or A.RunProperties or A.EndParagraphRunProperties or AlternateContentFallback;

    public static List<OpenXmlElement> Parts(W.Paragraph p) => Collect(p);

    public static List<OpenXmlElement> Parts(A.Paragraph p) => Collect(p);

    static List<OpenXmlElement> Collect(OpenXmlElement paragraph)
    {
        var parts = new List<OpenXmlElement>();
        void Walk(OpenXmlElement e)
        {
            foreach (var c in e.ChildElements)
            {
                if (IsText(c) || Boundaries.ContainsKey(c.GetType()))
                {
                    parts.Add(c);
                    if (c is W.SimpleField) { Walk(c); parts.Add(c); } // a field result is its own stretch: a boundary on each side
                }
                else if (!Skipped(c)) Walk(c);
            }
        }
        Walk(paragraph);
        return parts;
    }

    /// <summary>What a reader sees: the text with '\t' for tabs and '\n' for line breaks.</summary>
    public static string TextOf(IEnumerable<OpenXmlElement> parts) =>
        string.Concat(parts.Select(e => e is W.Text w ? w.Text : e is A.Text a ? a.Text : Boundaries.TryGetValue(e.GetType(), out var shown) ? shown(e) : ""));

    public static string TextOf(W.Paragraph p) => TextOf(Parts(p));

    public static string TextOf(A.Paragraph p) => TextOf(Parts(p));

    public static int Replace(W.Paragraph p, string find, string replace, int max = int.MaxValue) => Replace(Parts(p), find, replace, max, out _);

    public static int Replace(A.Paragraph p, string find, string replace, int max = int.MaxValue) => Replace(Parts(p), find, replace, max, out _);

    public static int Replace(W.Paragraph p, string find, string replace, int max, out int skipped) => Replace(Parts(p), find, replace, max, out skipped);

    public static int Replace(A.Paragraph p, string find, string replace, int max, out int skipped) => Replace(Parts(p), find, replace, max, out skipped);

    /// <summary>
    /// Replaces the first <paramref name="max"/> exact (case-sensitive) occurrences of <paramref name="find"/> in the text of
    /// <paramref name="parts"/>, wherever the run boundaries fall inside one stretch between boundaries. The replacement goes into the run
    /// the match starts in, so that run's formatting stays; the other runs lose the part the match covered (a run left empty stays in
    /// place). Matches that would cross a boundary are not replaced and counted in <paramref name="skipped"/>. Returns how many were
    /// replaced. The replaced text is not searched again.
    /// </summary>
    public static int Replace(IReadOnlyList<OpenXmlElement> parts, string find, string replace, int max, out int skipped)
    {
        var leaves = new List<OpenXmlLeafTextElement>();
        var groups = new List<int>();
        int group = 0;
        foreach (var part in parts)
            if (IsText(part)) { leaves.Add((OpenXmlLeafTextElement)part); groups.Add(group); }
            else group++;
        var (texts, n, skip) = ReplaceIn([.. leaves.Select(r => r.Text ?? "")], [.. groups], find, replace, max);
        skipped = skip;
        if (n == 0) return 0;
        for (int i = 0; i < leaves.Count; i++)
        {
            if (leaves[i].Text == texts[i]) continue;
            leaves[i].Text = texts[i];
            if (leaves[i] is W.Text w && (texts[i].Length > 0 && (char.IsWhiteSpace(texts[i][0]) || char.IsWhiteSpace(texts[i][^1])))) w.Space = SpaceProcessingModeValues.Preserve;
        }
        return n;
    }

    /// <summary>The text of each run after the replacement, how many matches were replaced and how many crossed a boundary (<paramref name="groups"/>: the stretch of each run).</summary>
    internal static (string[] Texts, int Count, int Skipped) ReplaceIn(string[] runs, int[] groups, string find, string replace, int max)
    {
        if (find.Length == 0) throw new ArgumentException("찾을 글이 비어 있습니다.");
        var all = string.Concat(runs);
        var starts = new int[runs.Length];
        for (int i = 1; i < runs.Length; i++) starts[i] = starts[i - 1] + runs[i - 1].Length;
        int Owner(int pos) // the run holding the character at pos
        {
            int o = 0;
            while (starts[o] + runs[o].Length <= pos) o++;
            return o;
        }
        var hits = new List<int>();
        int skipped = 0;
        for (int i = all.IndexOf(find, StringComparison.Ordinal); i >= 0 && hits.Count < max;)
        {
            if (groups[Owner(i)] == groups[Owner(i + find.Length - 1)]) { hits.Add(i); i = all.IndexOf(find, i + find.Length, StringComparison.Ordinal); }
            else { skipped++; i = all.IndexOf(find, i + 1, StringComparison.Ordinal); }
        }
        if (hits.Count == 0) return (runs, 0, skipped);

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
            built[Owner(hit)].Append(replace);
            pos = hit + find.Length;
        }
        Keep(pos, all.Length);
        return ([.. built.Select(b => b.ToString())], hits.Count, skipped);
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
