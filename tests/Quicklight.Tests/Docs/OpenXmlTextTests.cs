using DocumentFormat.OpenXml;
using Quicklight.Core.Docs.Formats;
using A = DocumentFormat.OpenXml.Drawing;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Quicklight.Tests;

public class OpenXmlTextTests
{
    static W.Paragraph Word(params string[] runs) => new(runs.Select(r => new W.Run(new W.Text(r))));

    static A.Paragraph Draw(params string[] runs) => new(runs.Select(r => new A.Run(new A.Text(r))));

    static string[] Runs(W.Paragraph p) => p.Descendants<W.Text>().Select(t => t.Text).ToArray();

    static string[] Runs(A.Paragraph p) => p.Descendants<A.Text>().Select(t => t.Text).ToArray();

    [Fact]
    public void Replace_inside_one_run()
    {
        var p = Word("가나다라");
        Assert.Equal(1, OpenXmlText.Replace(p, "나다", "XY"));
        Assert.Equal(["가XY라"], Runs(p));
    }

    [Fact]
    public void Replace_across_two_runs_keeps_the_first_run_and_empties_the_consumed_part_of_the_second()
    {
        var p = Word("안녕", "하세요 여러분");
        Assert.Equal(1, OpenXmlText.Replace(p, "안녕하세요", "반갑습니다"));
        Assert.Equal(["반갑습니다", " 여러분"], Runs(p));
    }

    [Fact]
    public void Replace_across_three_runs_empties_the_middle_one()
    {
        var p = Word("앞 ab", "cd", "ef 뒤");
        Assert.Equal(1, OpenXmlText.Replace(p, "abcdef", "Z"));
        Assert.Equal(["앞 Z", "", " 뒤"], Runs(p));
    }

    [Fact]
    public void Replace_at_paragraph_start_and_end()
    {
        var start = Word("ab", "cd");
        Assert.Equal(1, OpenXmlText.Replace(start, "abc", "X"));
        Assert.Equal(["X", "d"], Runs(start));

        var end = Word("ab", "cd");
        Assert.Equal(1, OpenXmlText.Replace(end, "bcd", "X"));
        Assert.Equal(["aX", ""], Runs(end));

        var all = Word("ab", "cd");
        Assert.Equal(1, OpenXmlText.Replace(all, "abcd", ""));
        Assert.Equal(["", ""], Runs(all));
    }

    [Fact]
    public void Replace_makes_every_match_and_counts_them()
    {
        var p = Word("a", "b a", "b ab");
        Assert.Equal(3, OpenXmlText.Replace(p, "ab", "Q"));
        Assert.Equal(["Q", " Q", " Q"], Runs(p));
    }

    [Fact]
    public void Replace_after_a_match_that_spans_runs_goes_on_in_the_same_pass()
    {
        var p = Word("x a", "b y a", "b");
        Assert.Equal(2, OpenXmlText.Replace(p, "ab", "-"));
        Assert.Equal("x - y -", string.Concat(Runs(p)));
    }

    [Fact]
    public void Count_limits_the_matches_from_the_front()
    {
        var p = Word("aa", "aa");
        Assert.Equal(3, OpenXmlText.Replace(p, "a", "b", 3));
        Assert.Equal("bbba", string.Concat(Runs(p)));
        Assert.Equal(0, OpenXmlText.Replace(p, "zzz", "b", 3));
    }

    [Fact]
    public void A_longer_and_a_shorter_replacement()
    {
        var longer = Word("a", "b");
        OpenXmlText.Replace(longer, "ab", "1234567890");
        Assert.Equal(["1234567890", ""], Runs(longer));

        var shorter = Word("12345", "67890");
        OpenXmlText.Replace(shorter, "3456", "-");
        Assert.Equal(["12-", "7890"], Runs(shorter));
    }

    [Fact]
    public void A_replacement_that_contains_the_search_text_is_not_searched_again()
    {
        var p = Word("a", "b");
        Assert.Equal(1, OpenXmlText.Replace(p, "ab", "abab"));
        Assert.Equal("abab", string.Concat(Runs(p)));
    }

    [Fact]
    public void Matching_is_exact_and_an_empty_search_is_refused()
    {
        var p = Word("Hello");
        Assert.Equal(0, OpenXmlText.Replace(p, "hello", "x"));
        Assert.Throws<ArgumentException>(() => OpenXmlText.Replace(p, "", "x"));
    }

    [Fact]
    public void Word_text_with_edge_spaces_keeps_them()
    {
        var p = Word("a", "b");
        OpenXmlText.Replace(p, "ab", " x ");
        Assert.Equal(" x ", Runs(p)[0]);
        Assert.Equal(DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve, p.Descendants<W.Text>().First().Space!.Value);
    }

    [Fact]
    public void The_same_rules_hold_for_drawingml_paragraphs()
    {
        var p = Draw("안녕", "하세요");
        Assert.Equal("안녕하세요", OpenXmlText.TextOf(p));
        Assert.Equal(1, OpenXmlText.Replace(p, "안녕하세요", "Hi"));
        Assert.Equal(["Hi", ""], Runs(p));
    }

    [Fact]
    public void Formatting_of_the_first_run_stays()
    {
        var p = new W.Paragraph(
            new W.Run(new W.RunProperties(new W.Bold()), new W.Text("굵게")),
            new W.Run(new W.RunProperties(new W.Italic()), new W.Text("기울임")));
        OpenXmlText.Replace(p, "굵게기울", "X");
        var runs = p.Elements<W.Run>().ToList();
        Assert.NotNull(runs[0].RunProperties!.Bold);
        Assert.Equal("X", runs[0].GetFirstChild<W.Text>()!.Text);
        Assert.Equal("임", runs[1].GetFirstChild<W.Text>()!.Text);
        Assert.NotNull(runs[1].RunProperties!.Italic);
    }

    // ---------- boundaries: tab, break, field, picture ----------

    static W.Run Txt(string t) => new(new W.Text(t));

    static W.Paragraph Mixed(params OpenXmlElement[] parts) => new(parts);

    static W.Paragraph TabBetween() => Mixed(Txt("이름"), new W.Run(new W.TabChar()), Txt("날짜"));

    [Fact]
    public void A_tab_shows_as_a_tab_and_a_match_across_it_is_skipped_and_counted()
    {
        var p = TabBetween();
        Assert.Equal("이름\t날짜", OpenXmlText.TextOf(p));

        Assert.Equal(0, OpenXmlText.Replace(p, "이름날짜", "X", int.MaxValue, out var skipped));

        Assert.Equal(1, skipped);
        Assert.Equal("이름\t날짜", OpenXmlText.TextOf(p));
    }

    [Fact]
    public void A_match_on_one_side_of_a_tab_is_replaced_and_the_tab_stays_in_place()
    {
        var p = TabBetween();

        Assert.Equal(1, OpenXmlText.Replace(p, "이름", "성명", int.MaxValue, out var skipped));
        Assert.Equal(0, skipped);
        Assert.Equal(1, OpenXmlText.Replace(p, "날짜", "일자"));

        Assert.Equal("성명\t일자", OpenXmlText.TextOf(p));
        Assert.IsType<W.TabChar>(p.Elements<W.Run>().ElementAt(1).FirstChild);
    }

    [Fact]
    public void A_find_with_a_tab_or_break_matches_nothing()
    {
        var p = TabBetween();
        Assert.Equal(0, OpenXmlText.Replace(p, "이름\t날짜", "X", int.MaxValue, out var skipped));
        Assert.Equal(0, skipped);
        Assert.Equal(0, OpenXmlText.Replace(p, "이름\n", "X"));
    }

    [Fact]
    public void A_line_break_is_a_boundary_and_shows_as_a_newline()
    {
        var p = Mixed(Txt("윗줄"), new W.Run(new W.Break()), Txt("아랫줄"));
        Assert.Equal("윗줄\n아랫줄", OpenXmlText.TextOf(p));
        Assert.Equal(0, OpenXmlText.Replace(p, "윗줄아랫줄", "X", int.MaxValue, out var skipped));
        Assert.Equal(1, skipped);
        Assert.Equal(1, OpenXmlText.Replace(p, "아랫줄", "끝"));
        Assert.Equal("윗줄\n끝", OpenXmlText.TextOf(p));
    }

    [Fact]
    public void A_field_is_a_boundary_on_both_sides_of_its_result()
    {
        W.Run Field(W.FieldCharValues t) => new(new W.FieldChar { FieldCharType = t });
        var p = Mixed(Txt("총 "), Field(W.FieldCharValues.Begin), new W.Run(new W.FieldCode(" PAGE ")), Field(W.FieldCharValues.Separate), Txt("3"), Field(W.FieldCharValues.End), Txt(" 쪽"));
        Assert.Equal("총 3 쪽", OpenXmlText.TextOf(p));

        Assert.Equal(0, OpenXmlText.Replace(p, "총 3", "X", int.MaxValue, out var skipped));
        Assert.Equal(1, skipped);
        Assert.Equal(0, OpenXmlText.Replace(p, "3 쪽", "X"));
        Assert.Equal(1, OpenXmlText.Replace(p, "총 ", "전체 "));
        Assert.Equal("전체 3 쪽", OpenXmlText.TextOf(p));
    }

    [Fact]
    public void Footnote_references_and_pictures_are_boundaries()
    {
        var p = Mixed(Txt("본문"), new W.Run(new W.FootnoteReference { Id = 1 }), Txt("이어짐"), new W.Run(new W.Picture()), Txt("끝"));
        Assert.Equal("본문이어짐끝", OpenXmlText.TextOf(p));
        Assert.Equal(0, OpenXmlText.Replace(p, "본문이어짐", "X", int.MaxValue, out var a));
        Assert.Equal(0, OpenXmlText.Replace(p, "이어짐끝", "X", int.MaxValue, out var b));
        Assert.Equal((1, 1), (a, b));
    }

    [Fact]
    public void A_hyperlink_is_not_a_boundary()
    {
        var p = Mixed(new W.Hyperlink(Txt("링")) { Anchor = "a" }, Txt("크"));
        Assert.Equal(1, OpenXmlText.Replace(p, "링크", "연결", int.MaxValue, out var skipped));
        Assert.Equal(0, skipped);
        Assert.Equal("연결", OpenXmlText.TextOf(p));
    }

    [Fact]
    public void The_fallback_copy_of_a_text_box_is_not_counted_twice()
    {
        var p = Mixed(Txt("앞 "), new AlternateContent(
            new AlternateContentChoice(Txt("상자")) { Requires = "wps" },
            new AlternateContentFallback(Txt("상자"))));

        Assert.Equal("앞 상자", OpenXmlText.TextOf(p));
        Assert.Equal(1, OpenXmlText.Replace(p, "상자", "박스"));
        Assert.Equal("앞 박스", OpenXmlText.TextOf(p));
        Assert.Equal("상자", p.Descendants<AlternateContentFallback>().Single().InnerText); // the copy itself stays as it was
    }

    [Fact]
    public void The_same_boundaries_hold_for_drawingml_paragraphs()
    {
        var p = new A.Paragraph(new A.Run(new A.Text("이름")), new A.Break(), new A.Run(new A.Text("날짜")));
        Assert.Equal("이름\n날짜", OpenXmlText.TextOf(p));

        Assert.Equal(0, OpenXmlText.Replace(p, "이름날짜", "X", int.MaxValue, out var skipped));
        Assert.Equal(1, skipped);
        Assert.Equal(1, OpenXmlText.Replace(p, "이름", "성명"));
        Assert.Equal("성명\n날짜", OpenXmlText.TextOf(p));

        var field = new A.Paragraph(new A.Run(new A.Text("쪽 ")), new A.Field(new A.Text("7")) { Type = "slidenum" });
        Assert.Equal("쪽 7", OpenXmlText.TextOf(field));
        Assert.Equal(0, OpenXmlText.Replace(field, "쪽 7", "X", int.MaxValue, out skipped));
    }
}
