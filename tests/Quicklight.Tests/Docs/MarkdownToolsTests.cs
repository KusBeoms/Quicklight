using Quicklight.Core.Docs.Formats;
using static Quicklight.Tests.DocFixture;

namespace Quicklight.Tests;

public class MarkdownToolsTests : IDisposable
{
    readonly DocFixture _f = new();
    readonly MarkdownTools _md = new();

    public void Dispose() => _f.Dispose();

    const string Doc = "# 제목\n\n## 개요\n\n개요 본문\n\n### 세부\n\n세부 본문\n\n## 결론\n\n결론 본문\n";

    [Fact]
    public void Includes_the_txt_tools_by_name()
    {
        var names = _md.Tools.Select(t => t.Name).ToList();
        Assert.Equal(new TxtTools().Tools.Select(t => t.Name), names.Take(4));
        Assert.Equal(["md_outline", "md_edit_section", "md_insert_table", "md_check"], names.Skip(4));
        Assert.Equal(names, _md.Tools.Select(t => t.Name)); // stable
    }

    [Fact]
    public async Task Section_edit_stops_at_same_level()
    {
        _f.Write("a.md", Doc);
        var ws = _f.Start();

        await Call(_md, "md_edit_section", ws, new { path = "a.md", heading = "개요", text = "새 본문" });

        // the subsection went with the old body, the next ## heading and the blank line before it stayed
        Assert.Equal("# 제목\n\n## 개요\n\n새 본문\n\n## 결론\n\n결론 본문\n", Current(ws, "a.md"));
    }

    [Fact]
    public async Task Section_edit_of_a_subsection_stops_at_a_higher_heading()
    {
        _f.Write("a.md", Doc);
        var ws = _f.Start();

        await Call(_md, "md_edit_section", ws, new { path = "a.md", heading = "### 세부", text = "바뀐 세부" });

        Assert.Equal("# 제목\n\n## 개요\n\n개요 본문\n\n### 세부\n\n바뀐 세부\n\n## 결론\n\n결론 본문\n", Current(ws, "a.md"));
    }

    [Fact]
    public async Task Section_edit_ignores_hashes_in_fenced_code()
    {
        _f.Write("a.md", "# A\n\n## 코드\n\n```bash\n# 주석 줄\n## 또 주석\n```\n\n끝\n\n## 다음\n\n본문\n");
        var ws = _f.Start();
        Assert.DoesNotContain("주석", await Call(_md, "md_outline", ws, new { path = "a.md" }));

        await Call(_md, "md_edit_section", ws, new { path = "a.md", heading = "코드", text = "비움" });

        Assert.Equal("# A\n\n## 코드\n\n비움\n\n## 다음\n\n본문\n", Current(ws, "a.md"));
    }

    [Fact]
    public async Task Section_edit_can_rename_with_a_heading_of_the_same_level_and_keeps_a_deeper_one_as_body()
    {
        _f.Write("a.md", Doc);
        var ws = _f.Start();

        await Call(_md, "md_edit_section", ws, new { path = "a.md", heading = "결론", text = "## 맺음\n\n맺음 본문" });
        Assert.EndsWith("## 맺음\n\n맺음 본문\n", Current(ws, "a.md"));

        await Call(_md, "md_edit_section", ws, new { path = "a.md", heading = "맺음", text = "### 하위\n\n내용" });
        Assert.EndsWith("## 맺음\n\n### 하위\n\n내용\n", Current(ws, "a.md"));
    }

    [Fact]
    public async Task Section_edit_unknown_or_ambiguous_heading_changes_nothing()
    {
        _f.Write("a.md", "## 같음\n\na\n\n## 같음\n\nb\n");
        var ws = _f.Start();

        Assert.Contains("2개", await Call(_md, "md_edit_section", ws, new { path = "a.md", heading = "같음", text = "x" }));
        Assert.Contains("없습니다", await Call(_md, "md_edit_section", ws, new { path = "a.md", heading = "없음", text = "x" }));
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public async Task Outline_lists_levels_and_lines()
    {
        _f.Write("a.md", "---\n# yaml comment\n---\n# 제목\n\n## 개요 ##\n\n#태그 아님\n");
        Assert.Contains("파일이 없습니다", await Call(_md, "md_outline", null, new { path = Path.Combine(_f.Outside, "none.md") }));

        var outline = await Call(_md, "md_outline", _f.Start(), new { path = "a.md" });
        Assert.Contains("4\t# 제목", outline);
        Assert.Contains("6\t## 개요", outline);
        Assert.DoesNotContain("yaml", outline);
        Assert.DoesNotContain("태그", outline);
    }

    [Fact]
    public async Task Insert_table_builds_a_pipe_table()
    {
        _f.Write("a.md", "앞\n뒤\n");
        var ws = _f.Start();

        await Call(_md, "md_insert_table", ws, new { path = "a.md", after_line = 1, rows = new[] { new[] { "이름", "값" }, new[] { "a|b", "1" }, new[] { "c" } } });

        Assert.Equal("앞\n\n| 이름 | 값 |\n| --- | --- |\n| a\\|b | 1 |\n| c |  |\n\n뒤\n", Current(ws, "a.md"));
    }

    [Fact]
    public async Task Check_reports_broken_link()
    {
        _f.Write("docs/a.md", "# A\n\n### 건너뜀\n\n[좋음](b.md) [나쁨](missing.md#x) ![그림](img/none.png) [위](../top.md)\n[웹](https://x.y/z) [메일](mailto:a@b.c) [앵커](#a)\n`[코드](code.md)`\n\n```\n[펜스](fence.md)\n```\n");
        _f.Write("docs/b.md", "b");
        _f.Write("top.md", "t");
        var ws = _f.Start();

        var r = await Call(_md, "md_check", ws, new { path = "docs/a.md" });

        Assert.Contains("줄 3: 제목 단계를 건너뜀", r);
        Assert.Contains("줄 5: 없는 링크 경로 missing.md", r);
        Assert.Contains("줄 5: 없는 그림 경로 img/none.png", r);
        foreach (var fine in new[] { "b.md\n", "top.md", "https", "mailto", "code.md", "fence.md" }) Assert.DoesNotContain(fine, r);
    }

    [Fact]
    public async Task Check_never_probes_network_rooted_or_outside_targets()
    {
        _f.Write("docs/a.md", "[a](\\\\host\\share\\a.png) ![b](C:\\x.png) ![c](..\\..\\outside.png) [d](\\rooted.md) [e](<//h/s/x.png>)\n");
        var ws = _f.Start();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var r = await Call(_md, "md_check", ws, new { path = "docs/a.md" });
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2));
        Assert.DoesNotContain("없는", r);
        Assert.Contains("확인하지 않은 링크 3개", r); // UNC, ..\..\ and the rooted one; C: and // are plain skips like http
        Assert.Contains("줄 1", r);
        Assert.Equal(FormatKit.LinkState.Unchecked, FormatKit.CheckLink(null, Path.Combine(_f.Outside, "a.md"), @"\\host\share\a.png"));
        Assert.Equal(FormatKit.LinkState.Unchecked, FormatKit.CheckLink(null, Path.Combine(_f.Outside, "a.md"), @"C:\x.png"));
        Assert.Equal(FormatKit.LinkState.Missing, FormatKit.CheckLink(null, Path.Combine(_f.Outside, "a.md"), "none.png"));
    }

    [Fact]
    public async Task Check_counts_a_file_added_in_edit_mode()
    {
        _f.Write("a.md", "[새](new.md)\n");
        var ws = _f.Start();
        Assert.Contains("없는 링크", await Call(_md, "md_check", ws, new { path = "a.md" }));
        ws.Create("new.md", "x"u8.ToArray());
        Assert.Contains("문제가 없습니다", await Call(_md, "md_check", ws, new { path = "a.md" }));
    }

    [Fact]
    public async Task Check_outside_edit_mode_reads_by_absolute_path()
    {
        File.WriteAllText(Path.Combine(_f.Outside, "a.md"), "[x](gone.md)\n");
        Assert.Contains("gone.md", await Call(_md, "md_check", null, new { path = Path.Combine(_f.Outside, "a.md") }));
    }
}
