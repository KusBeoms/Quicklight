using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs;
using Quicklight.Core.Docs.Formats;
using static Quicklight.Tests.DocFixture;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Quicklight.Tests;

/// <summary>Sample .docx files built with the Open XML SDK (also used by the tests of the other Office formats).</summary>
public static class DocxSample
{
    /// <summary>A document with the styles Normal, Heading1 ("heading 1") and ListBullet ("List Bullet"); <paramref name="fill"/> adds the body.</summary>
    public static string Make(string path, Action<W.Body> fill, bool styles = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var doc = WordprocessingDocument.Create(path, DocumentFormat.OpenXml.WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new W.Document(new W.Body());
        if (styles)
        {
            main.AddNewPart<StyleDefinitionsPart>().Styles = new W.Styles(
                Style("Normal", "Normal", isDefault: true),
                Style("Heading1", "heading 1"),
                Style("ListBullet", "List Bullet"));
        }
        fill(main.Document.Body!);
        main.Document.Save();
        return path;
    }

    static W.Style Style(string id, string name, bool isDefault = false) => new(new W.StyleName { Val = name })
    {
        Type = W.StyleValues.Paragraph, StyleId = id, Default = isDefault ? true : null,
    };

    public static W.Paragraph P(string text, string? style = null)
    {
        var p = new W.Paragraph(new W.Run(new W.Text(text)));
        if (style is not null) p.PrependChild(new W.ParagraphProperties(new W.ParagraphStyleId { Val = style }));
        return p;
    }

    public static W.Paragraph Runs(params string[] runs) => new(runs.Select(r => new W.Run(new W.RunProperties(new W.Bold()), new W.Text(r))));

    public static W.Table Table(int rows, int cols)
    {
        var table = new W.Table(new W.TableGrid(Enumerable.Range(0, cols).Select(_ => new W.GridColumn { Width = "2000" })));
        for (int r = 1; r <= rows; r++)
            table.Append(new W.TableRow(Enumerable.Range(1, cols).Select(c => new W.TableCell(P($"r{r}c{c}")))));
        return table;
    }

    /// <summary>The blocks of the body as "style:text" (a table as "TABLE rows x cols").</summary>
    public static List<string> Blocks(string path)
    {
        using var doc = WordprocessingDocument.Open(path, false);
        return doc.MainDocumentPart!.Document!.Body!.ChildElements.Select(e => e switch
        {
            W.Paragraph p => (p.ParagraphProperties?.ParagraphStyleId?.Val?.Value ?? "") + ":" + string.Concat(p.Descendants<W.Text>().Select(t => t.Text)),
            W.Table t => $"TABLE {t.Elements<W.TableRow>().Count()}x{t.Elements<W.TableRow>().First().Elements<W.TableCell>().Count()}",
            _ => null,
        }).Where(s => s is not null).ToList()!;
    }
}

public class DocxToolsTests : IDisposable
{
    readonly DocFixture _f = new();
    readonly DocxTools _docx = new();

    public void Dispose() => _f.Dispose();

    /// <summary>Normal "서문", Heading1 "제목", a 2x3 table, Normal "끝".</summary>
    string Sample(string name = "a.docx") => DocxSample.Make(Path.Combine(_f.Root, name), b =>
    {
        b.Append(DocxSample.P("서문"), DocxSample.P("제목", "Heading1"), DocxSample.Table(2, 3), DocxSample.P("끝"));
    });

    static string Current(EditWorkspace ws, string rel, int i) => DocxSample.Blocks(ws.PathToRead(rel))[i];

    [Fact]
    public void Tools_are_the_documented_ones_in_a_stable_order()
    {
        Assert.Equal(["docx_outline", "docx_read", "docx_insert_paragraph", "docx_replace_text", "docx_delete_paragraphs", "docx_insert_table", "docx_set_style", "docx_new"],
            _docx.Tools.Select(t => t.Name));
        Assert.Equal(_docx.Tools.Select(t => t.Name), new DocxTools().Tools.Select(t => t.Name));
        Assert.Equal([DocFormat.Docx], _docx.Formats);
        Assert.Equal(["docx_outline", "docx_read"], _docx.Tools.Where(t => t.Risk == ToolRisk.Read).Select(t => t.Name));
        Assert.All(_docx.Tools, t => Assert.False(string.IsNullOrWhiteSpace(_docx.Describe(t.Name, new JsonObject { ["path"] = "a.docx" }))));
    }

    [Fact]
    public async Task Replace_across_runs()
    {
        DocxSample.Make(Path.Combine(_f.Root, "a.docx"), b => b.Append(DocxSample.Runs("안녕", "하세요"), DocxSample.P("안녕 하세요")));
        var ws = _f.Start();

        var r = await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "안녕하세요", replace = "반갑습니다" });

        Assert.Contains("바꾼 개수: 1", r);
        Assert.Equal([":반갑습니다", ":안녕 하세요"], DocxSample.Blocks(ws.PathToRead("a.docx")));
        // the first run keeps its bold, the other is emptied
        using var doc = WordprocessingDocument.Open(ws.PathToRead("a.docx"), false);
        var runs = doc.MainDocumentPart!.Document!.Body!.Elements<W.Paragraph>().First().Elements<W.Run>().ToList();
        Assert.NotNull(runs[0].RunProperties!.Bold);
        Assert.Equal("", runs[1].GetFirstChild<W.Text>()!.Text);
    }

    [Fact]
    public async Task Replace_reaches_table_cells_and_honours_count()
    {
        DocxSample.Make(Path.Combine(_f.Root, "a.docx"), b => b.Append(DocxSample.P("가 가 가"), DocxSample.Table(1, 2)));
        var ws = _f.Start();

        Assert.Contains("바꾼 개수: 2", await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "가", replace = "나", count = 2 }));
        Assert.Equal(":나 나 가", Current(ws, "a.docx", 0));

        Assert.Contains("바꾼 개수: 2", await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "r1c", replace = "R" }));
        Assert.Contains("R1R2", DocxText(ws, "a.docx"));
    }

    static string DocxText(EditWorkspace ws, string rel)
    {
        using var doc = WordprocessingDocument.Open(ws.PathToRead(rel), false);
        return doc.MainDocumentPart!.Document!.Body!.InnerText;
    }

    [Fact]
    public async Task Replace_with_no_match_changes_nothing()
    {
        Sample();
        var ws = _f.Start();

        Assert.Contains("바꾼 개수: 0", await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "없는말", replace = "x" }));

        Assert.Empty(ws.Changes());
        Assert.Equal(0, ws.Undo(1));
    }

    [Fact]
    public async Task Replace_refuses_a_line_break_in_the_replacement()
    {
        Sample();
        var ws = _f.Start();
        Assert.Contains("docx_insert_paragraph", await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "서문", replace = "a\nb" }));
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public async Task Insert_heading_appears_in_outline()
    {
        Sample();
        var ws = _f.Start();

        var r = await Call(_docx, "docx_insert_paragraph", ws, new { path = "a.docx", after = 1, text = "새 장", style = "Heading1" });
        var outline = await Call(_docx, "docx_outline", ws, new { path = "a.docx" });

        Assert.Contains("새 장", r);
        Assert.Contains("2\tH1\t새 장", outline);
        Assert.Contains("3\tH1\t제목", outline); // the old heading moved down by one
        Assert.DoesNotContain("서문", outline);
        Assert.Equal([":서문", "Heading1:새 장"], DocxSample.Blocks(ws.PathToRead("a.docx")).Take(2));
    }

    [Fact]
    public async Task Insert_after_zero_goes_to_the_top_and_style_names_work_in_any_case()
    {
        Sample();
        var ws = _f.Start();

        await Call(_docx, "docx_insert_paragraph", ws, new { path = "a.docx", after = 0, text = "맨 위", style = "heading 1" });
        await Call(_docx, "docx_insert_paragraph", ws, new { path = "a.docx", after = 0, text = "더 위", style = "LISTBULLET" });

        Assert.Equal(["ListBullet:더 위", "Heading1:맨 위", ":서문"], DocxSample.Blocks(ws.PathToRead("a.docx")).Take(3));
    }

    [Fact]
    public async Task Insert_splits_lines_into_paragraphs_and_keeps_spaces()
    {
        Sample();
        var ws = _f.Start();

        var r = await Call(_docx, "docx_insert_paragraph", ws, new { path = "a.docx", after = 4, text = " 하나 \n둘" });

        Assert.Contains("2개", r);
        Assert.Equal([":끝", ": 하나 ", ":둘"], DocxSample.Blocks(ws.PathToRead("a.docx")).Skip(3));
    }

    [Fact]
    public async Task Unknown_style_lists_available()
    {
        Sample();
        var ws = _f.Start();

        var r = await Call(_docx, "docx_insert_paragraph", ws, new { path = "a.docx", after = 1, text = "x", style = "Fancy" });

        Assert.Contains("Fancy", r);
        Assert.Contains("Normal", r);
        Assert.Contains("Heading1", r);
        Assert.Contains("List Bullet", r);
        Assert.Empty(ws.Changes());
        Assert.Equal(0, ws.Undo(1));

        Assert.Contains("Heading1", await Call(_docx, "docx_set_style", ws, new { path = "a.docx", paragraph = 1, style = "Fancy" }));
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public async Task Read_numbers_blocks_and_shows_tables()
    {
        Sample();
        var ws = _f.Start();

        var r = await Call(_docx, "docx_read", ws, new { path = "a.docx" });

        Assert.Contains("1 [Normal] 서문", r);
        Assert.Contains("2 [Heading1] 제목", r);
        Assert.Contains("3 [표 1: 2×3]", r);
        Assert.Contains("4 [Normal] 끝", r);

        var part = await Call(_docx, "docx_read", ws, new { path = "a.docx", from = 4, count = 5 });
        Assert.DoesNotContain("서문", part);
        Assert.Contains("4 [Normal] 끝", part);
    }

    [Fact]
    public async Task Read_works_outside_edit_mode_by_absolute_path()
    {
        var path = DocxSample.Make(Path.Combine(_f.Outside, "o.docx"), b => b.Append(DocxSample.P("바깥 문서", "Heading1")));

        var r = await Call(_docx, "docx_read", null, new { path });
        var outline = await Call(_docx, "docx_outline", null, new { path });

        Assert.Contains("1 [Heading1] 바깥 문서", r);
        Assert.Contains("1\tH1\t바깥 문서", outline);
    }

    [Fact]
    public async Task Read_pages_a_long_document()
    {
        DocxSample.Make(Path.Combine(_f.Root, "long.docx"), b =>
        {
            for (int i = 1; i <= 300; i++) b.Append(DocxSample.P($"문단 {i} " + new string('가', 100)));
        });
        var ws = _f.Start();

        var first = await Call(_docx, "docx_read", ws, new { path = "long.docx" });

        Assert.True(first.Length < 5000);
        Assert.Contains("from=", first);
        Assert.Contains("1 [Normal] 문단 1 ", first);
        Assert.DoesNotContain("문단 300 ", first);
    }

    [Fact]
    public async Task Delete_paragraphs_removes_the_range_including_a_table()
    {
        Sample();
        var ws = _f.Start();

        var r = await Call(_docx, "docx_delete_paragraphs", ws, new { path = "a.docx", from = 2, to = 3 });

        Assert.Contains("2개", r);
        Assert.Equal([":서문", ":끝"], DocxSample.Blocks(ws.PathToRead("a.docx")));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(3, 2)]
    [InlineData(1, 5)]
    public async Task Delete_out_of_range_changes_nothing(int from, int to)
    {
        Sample();
        var ws = _f.Start();

        Assert.Contains("1~4", await Call(_docx, "docx_delete_paragraphs", ws, new { path = "a.docx", from, to }));

        Assert.Empty(ws.Changes());
    }

    [Fact]
    public async Task Set_style_changes_one_paragraph()
    {
        Sample();
        var ws = _f.Start();

        await Call(_docx, "docx_set_style", ws, new { path = "a.docx", paragraph = 1, style = "Heading 1" });
        Assert.Equal("Heading1:서문", Current(ws, "a.docx", 0));

        Assert.Contains("표", await Call(_docx, "docx_set_style", ws, new { path = "a.docx", paragraph = 3, style = "Normal" }));
    }

    [Fact]
    public async Task Insert_table_after_a_paragraph()
    {
        Sample();
        var ws = _f.Start();

        var r = await Call(_docx, "docx_insert_table", ws, new { path = "a.docx", after = 1, rows = new[] { new[] { "이름", "나이" }, new[] { "가", "1" }, new[] { "나" } } });

        Assert.Contains("[표 1: 3×2]", r);
        var blocks = DocxSample.Blocks(ws.PathToRead("a.docx"));
        Assert.Equal(["TABLE 3x2", "Heading1:제목"], blocks.Skip(1).Take(2));
        using var doc = WordprocessingDocument.Open(ws.PathToRead("a.docx"), false);
        var table = doc.MainDocumentPart!.Document!.Body!.Elements<W.Table>().First();
        Assert.NotNull(table.Elements<W.TableRow>().First().TableRowProperties?.GetFirstChild<W.TableHeader>());
        Assert.All(table.Elements<W.TableRow>(), row => Assert.Equal(2, row.Elements<W.TableCell>().Count()));
        Assert.Contains("나", table.InnerText);
    }

    [Fact]
    public async Task Insert_table_next_to_another_table_keeps_them_apart()
    {
        Sample();
        var ws = _f.Start();

        await Call(_docx, "docx_insert_table", ws, new { path = "a.docx", after = 3, rows = new[] { new[] { "a" } }, header = false });

        Assert.Equal(["TABLE 2x3", ":", "TABLE 1x1", ":끝"], DocxSample.Blocks(ws.PathToRead("a.docx")).Skip(2));
    }

    [Fact]
    public async Task Bad_table_arguments_change_nothing()
    {
        Sample();
        var ws = _f.Start();

        Assert.Contains("rows", await Call(_docx, "docx_insert_table", ws, new { path = "a.docx", after = 1 }));
        Assert.Contains("0~4", await Call(_docx, "docx_insert_table", ws, new { path = "a.docx", after = 9, rows = new[] { new[] { "a" } } }));
        Assert.Contains("열", await Call(_docx, "docx_insert_table", ws, new { path = "a.docx", after = 1, rows = new[] { Enumerable.Repeat("x", 100).ToArray() } }));

        Assert.Empty(ws.Changes());
    }

    [Fact]
    public async Task New_document_opens_in_DocumentText()
    {
        var ws = _f.Start();

        var r = await Call(_docx, "docx_new", ws, new { path = "보고서.docx", title = "분기 보고서" });

        Assert.Contains("보고서.docx", r);
        var change = Assert.Single(ws.Changes());
        Assert.Equal(ChangeKind.Added, change.Kind);
        Assert.Contains("분기 보고서", DocumentText.Extract(ws.PathToRead("보고서.docx"))!);
        Assert.Equal(["Title:분기 보고서"], DocxSample.Blocks(ws.PathToRead("보고서.docx")));
    }

    [Fact]
    public async Task New_document_has_the_default_styles_and_can_be_edited()
    {
        var ws = _f.Start();
        await Call(_docx, "docx_new", ws, new { path = "빈.docx" });

        foreach (var style in new[] { "Normal", "Heading1", "Heading9", "Title", "ListBullet", "ListNumber" })
            Assert.DoesNotContain("알 수 없는 스타일", await Call(_docx, "docx_insert_paragraph", ws, new { path = "빈.docx", after = 0, text = style, style }));
        await Call(_docx, "docx_insert_table", ws, new { path = "빈.docx", after = 0, rows = new[] { new[] { "a", "b" } } });

        Assert.Equal(7, DocxSample.Blocks(ws.PathToRead("빈.docx")).Count); // the table, then the six paragraphs in reverse
        var outline = await Call(_docx, "docx_outline", ws, new { path = "빈.docx" });
        Assert.Contains("5\tH9\tHeading9", outline);
        Assert.Contains("6\tH1\tHeading1", outline);
    }

    [Fact]
    public async Task What_the_tools_write_is_valid_open_xml()
    {
        var ws = _f.Start();
        await Call(_docx, "docx_new", ws, new { path = "v.docx", title = "검증" });
        await Call(_docx, "docx_insert_paragraph", ws, new { path = "v.docx", after = 1, text = " 앞뒤 공백 \n둘째", style = "ListBullet" });
        await Call(_docx, "docx_insert_table", ws, new { path = "v.docx", after = 3, rows = new[] { new[] { "머리", "글\n둘째 줄" }, new[] { "가" } } });
        await Call(_docx, "docx_set_style", ws, new { path = "v.docx", paragraph = 1, style = "Heading 2" });
        await Call(_docx, "docx_replace_text", ws, new { path = "v.docx", find = "검증", replace = "확인" });
        await Call(_docx, "docx_delete_paragraphs", ws, new { path = "v.docx", from = 2, to = 2 });

        using var doc = WordprocessingDocument.Open(ws.PathToRead("v.docx"), false);
        var errors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(doc).Select(e => e.Description + " @ " + e.Path?.XPath).ToList();
        Assert.Empty(errors);
    }

    [Fact]
    public async Task New_refuses_to_overwrite_and_wants_a_docx_name()
    {
        Sample();
        var ws = _f.Start();

        Assert.Contains("이미 있습니다", await Call(_docx, "docx_new", ws, new { path = "a.docx" }));
        Assert.Contains(".docx", await Call(_docx, "docx_new", ws, new { path = "a.txt" }));
        Assert.Empty(ws.Changes());

        await Call(_docx, "docx_new", ws, new { path = "sub/b.docx" });
        Assert.Contains("이미 있습니다", await Call(_docx, "docx_new", ws, new { path = "sub/b.docx" }));
        Assert.Single(ws.Changes());
    }

    [Fact]
    public async Task Writing_without_edit_mode_points_to_start_edit_mode()
    {
        var path = Sample();
        var before = File.ReadAllBytes(path);

        foreach (var (tool, args) in new (string, object)[]
        {
            ("docx_insert_paragraph", new { path, after = 0, text = "x" }), ("docx_replace_text", new { path, find = "서문", replace = "x" }),
            ("docx_delete_paragraphs", new { path, from = 1, to = 1 }), ("docx_insert_table", new { path, after = 0, rows = new[] { new[] { "a" } } }),
            ("docx_set_style", new { path, paragraph = 1, style = "Normal" }), ("docx_new", new { path = Path.Combine(_f.Outside, "n.docx") }),
        })
            Assert.Contains("start_edit_mode", await Call(_docx, tool, null, args));

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(Path.Combine(_f.Outside, "n.docx")));
    }

    [Fact]
    public async Task Deleted_document_is_not_found_and_not_resurrected()
    {
        Sample();
        var ws = _f.Start();
        ws.Delete("a.docx");

        Assert.Contains("파일이 없습니다", await Call(_docx, "docx_read", ws, new { path = "a.docx" }));
        Assert.Contains("파일이 없습니다", await Call(_docx, "docx_outline", ws, new { path = "a.docx" }));
        Assert.Contains("파일이 없습니다", await Call(_docx, "docx_insert_paragraph", ws, new { path = "a.docx", after = 0, text = "x" }));
        Assert.Contains("파일이 없습니다", await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "서문", replace = "x" }));

        var change = Assert.Single(ws.Changes());
        Assert.Equal(ChangeKind.Deleted, change.Kind);
        Assert.False(ws.Exists("a.docx"));
        Assert.Equal(1, ws.Undo(1)); // only the deletion itself was a step
    }

    [Fact]
    public async Task Corrupt_or_foreign_files_give_a_friendly_error_and_stay_untouched()
    {
        var bad = _f.Write("bad.docx", "이건 docx 가 아닙니다");
        var zip = _f.Write("zip.docx", ZipWithoutDocument());
        var ws = _f.Start();

        foreach (var name in new[] { "bad.docx", "zip.docx" })
        {
            Assert.Contains("Word 문서", await Call(_docx, "docx_read", ws, new { path = name }));
            Assert.Contains("Word 문서", await Call(_docx, "docx_replace_text", ws, new { path = name, find = "a", replace = "b" }));
            Assert.Contains("Word 문서", await Call(_docx, "docx_insert_paragraph", ws, new { path = name, after = 0, text = "b" }));
        }

        Assert.Empty(ws.Changes());
        Assert.Equal("이건 docx 가 아닙니다", File.ReadAllText(bad));
        Assert.NotEmpty(File.ReadAllBytes(zip));
    }

    /// <summary>A ZIP without the main document part: a package that is not a Word file.</summary>
    static byte[] ZipWithoutDocument()
    {
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
        using (var w = new StreamWriter(zip.CreateEntry("hello.txt").Open())) w.Write("hi");
        return ms.ToArray();
    }

    [Fact]
    public async Task Too_big_a_file_is_refused()
    {
        var path = Path.Combine(_f.Root, "big.docx");
        using (var fs = File.Create(path)) fs.SetLength(51L * 1024 * 1024);
        var ws = _f.Start();

        Assert.Contains("너무 커서", await Call(_docx, "docx_read", ws, new { path = "big.docx" }));
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public async Task Missing_arguments_are_reported_not_thrown()
    {
        Sample();
        var ws = _f.Start();

        Assert.Contains("path", await Call(_docx, "docx_read", ws, new { }));
        Assert.Contains("after", await Call(_docx, "docx_insert_paragraph", ws, new { path = "a.docx", text = "x" }));
        Assert.Contains("find", await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", replace = "x" }));
        Assert.Contains("범위", await Call(_docx, "docx_insert_paragraph", ws, new { path = "a.docx", after = 99, text = "x" }));
        Assert.Contains("알 수 없는 도구", await Call(_docx, "docx_nope", ws, new { path = "a.docx" }));
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public async Task Control_characters_in_text_do_not_break_the_file()
    {
        Sample();
        var ws = _f.Start();

        await Call(_docx, "docx_insert_paragraph", ws, new { path = "a.docx", after = 1, text = "a\u0001b\u0000c" });

        Assert.Equal(":abc", Current(ws, "a.docx", 1));
    }

    [Fact]
    public async Task Edits_are_undoable_and_save_atomically()
    {
        Sample();
        var ws = _f.Start();

        await Call(_docx, "docx_insert_paragraph", ws, new { path = "a.docx", after = 1, text = "x" });
        Assert.Equal(5, DocxSample.Blocks(ws.PathToRead("a.docx")).Count);
        Assert.Equal(1, ws.Undo(1));
        Assert.Empty(ws.Changes());
        Assert.Empty(Directory.GetFiles(ws.Sandbox, "*.tmp-*", SearchOption.AllDirectories));
    }

    // ---------- the framework ----------

    DocumentTools Framework(string text, params Attachment[] attachments)
    {
        var tools = new DocumentTools(_f.Sessions, [new TxtTools(), new MarkdownTools(), _docx]);
        tools.Prepare(new TurnContext("c1", text, attachments));
        return tools;
    }

    [Fact]
    public void Docx_tools_are_not_visible_when_only_a_markdown_file_is_active()
    {
        var md = Path.Combine(_f.Outside, "n.md");
        File.WriteAllText(md, "# a\n");

        var names = Framework("읽어 줘", new Attachment("file", md)).Tools.Select(t => t.Name).ToList();

        Assert.Contains("md_outline", names);
        Assert.DoesNotContain(names, n => n.StartsWith("docx_"));
    }

    [Fact]
    public void A_docx_attachment_brings_the_docx_tools_and_nothing_else()
    {
        var path = DocxSample.Make(Path.Combine(_f.Outside, "o.docx"), b => b.Append(DocxSample.P("a")));

        var names = Framework("읽어 줘", new Attachment("file", path)).Tools.Select(t => t.Name).ToList();

        Assert.Equal(["open_document", .. _docx.Tools.Select(t => t.Name)], names);
    }

    [Fact]
    public async Task Edit_mode_docx_is_found_by_name_and_edited_through_the_framework()
    {
        Sample();
        _f.Start();
        var t = Framework("a.docx 의 서문을 고쳐 줘");
        Assert.Contains("docx_replace_text", t.Tools.Select(x => x.Name));

        var r = await t.CallAsync("docx_replace_text", new JsonObject { ["path"] = "a.docx", ["find"] = "서문", ["replace"] = "머리말" }, default);

        Assert.StartsWith("기준: ", r);
        Assert.Contains("바꾼 개수: 1", r);
        Assert.Equal(":머리말", Current(_f.Sessions.For("c1")!, "a.docx", 0));
    }

    // ---------- boundaries inside a paragraph ----------

    static W.Paragraph TabParagraph() => new(new W.Run(new W.Text("이름")), new W.Run(new W.TabChar()), new W.Run(new W.Text("날짜")));

    static string ParagraphText(EditWorkspace ws, string rel, int index)
    {
        using var doc = WordprocessingDocument.Open(ws.PathToRead(rel), false);
        return OpenXmlText.TextOf(doc.MainDocumentPart!.Document!.Body!.Elements<W.Paragraph>().ElementAt(index));
    }

    [Fact]
    public async Task Read_shows_tabs_and_line_breaks_on_one_line()
    {
        DocxSample.Make(Path.Combine(_f.Root, "a.docx"), b => b.Append(TabParagraph(),
            new W.Paragraph(new W.Run(new W.Text("윗줄")), new W.Run(new W.Break()), new W.Run(new W.Text("아랫줄")))));
        var ws = _f.Start();

        var r = await Call(_docx, "docx_read", ws, new { path = "a.docx" });

        Assert.Contains("1 [Normal] 이름\\t날짜", r);
        Assert.Contains("2 [Normal] 윗줄\\n아랫줄", r);
        Assert.Equal(3, r.Split('\n').Length); // the header and one line per paragraph
    }

    [Fact]
    public async Task A_match_across_a_tab_is_skipped_and_reported_and_nothing_is_written()
    {
        DocxSample.Make(Path.Combine(_f.Root, "a.docx"), b => b.Append(TabParagraph()));
        var ws = _f.Start();

        var r = await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "이름날짜", replace = "X" });

        Assert.Contains("바꾼 개수: 0", r);
        Assert.Contains("1곳은 건너뛰었습니다", r);
        Assert.Empty(ws.Changes());
        Assert.Equal(0, ws.Undo(1));
    }

    [Fact]
    public async Task A_match_on_one_side_of_a_tab_is_replaced_and_the_tab_survives()
    {
        DocxSample.Make(Path.Combine(_f.Root, "a.docx"), b => b.Append(TabParagraph(), TabParagraph()));
        var ws = _f.Start();

        var r = await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "이름", replace = "성명" });

        Assert.Contains("바꾼 개수: 2", r);
        Assert.Equal("성명\t날짜", ParagraphText(ws, "a.docx", 0));
        Assert.Equal("성명\t날짜", ParagraphText(ws, "a.docx", 1));
    }

    [Fact]
    public async Task Replacing_next_to_a_skipped_match_reports_both()
    {
        DocxSample.Make(Path.Combine(_f.Root, "a.docx"), b => b.Append(TabParagraph(), DocxSample.P("이름날짜")));
        var ws = _f.Start();

        var r = await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "이름날짜", replace = "X" });

        Assert.Contains("바꾼 개수: 1", r);
        Assert.Contains("1곳은 건너뛰었습니다", r);
        Assert.Equal("이름\t날짜", ParagraphText(ws, "a.docx", 0));
        Assert.Equal("X", ParagraphText(ws, "a.docx", 1));
    }

    [Fact]
    public async Task A_find_with_a_tab_says_so()
    {
        DocxSample.Make(Path.Combine(_f.Root, "a.docx"), b => b.Append(TabParagraph()));
        var ws = _f.Start();

        var r = await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "이름\t날짜", replace = "X" });

        Assert.Contains("바꾼 개수: 0", r);
        Assert.Contains("탭", r);
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public async Task A_field_between_runs_is_a_boundary()
    {
        W.Run Field(W.FieldCharValues t) => new(new W.FieldChar { FieldCharType = t });
        DocxSample.Make(Path.Combine(_f.Root, "a.docx"), b => b.Append(new W.Paragraph(new W.Run(new W.Text("총 ")), Field(W.FieldCharValues.Begin),
            new W.Run(new W.FieldCode(" PAGE ")), Field(W.FieldCharValues.Separate), new W.Run(new W.Text("3")), Field(W.FieldCharValues.End), new W.Run(new W.Text(" 쪽")))));
        var ws = _f.Start();

        Assert.Contains("총 3 쪽", await Call(_docx, "docx_read", ws, new { path = "a.docx" }));
        Assert.Contains("1곳은 건너뛰었습니다", await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "총 3", replace = "X" }));
        Assert.Empty(ws.Changes());
        Assert.Contains("바꾼 개수: 1", await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "총 ", replace = "전체 " }));
        Assert.Equal("전체 3 쪽", ParagraphText(ws, "a.docx", 0));
    }

    [Fact]
    public async Task A_text_box_copy_in_mc_fallback_is_not_read_or_replaced_twice()
    {
        DocxSample.Make(Path.Combine(_f.Root, "a.docx"), b => b.Append(new W.Paragraph(new W.Run(new W.Text("앞 ")),
            new AlternateContent(new AlternateContentChoice(new W.Run(new W.Text("상자"))) { Requires = "wps" }, new AlternateContentFallback(new W.Run(new W.Text("상자")))))));
        var ws = _f.Start();

        var r = await Call(_docx, "docx_read", ws, new { path = "a.docx" });
        Assert.Contains("1 [Normal] 앞 상자", r);
        Assert.DoesNotContain("상자상자", r);

        Assert.Contains("바꾼 개수: 1", await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "상자", replace = "박스" }));
        Assert.Equal("앞 박스", ParagraphText(ws, "a.docx", 0));
    }

    [Fact]
    public async Task Paragraphs_inside_a_text_box_are_replaced_on_their_own()
    {
        DocxSample.Make(Path.Combine(_f.Root, "a.docx"), b => b.Append(new W.Paragraph(new W.Run(new W.Text("앵커")),
            new W.Run(new W.Picture(new DocumentFormat.OpenXml.Vml.Shape(new DocumentFormat.OpenXml.Vml.TextBox(new W.TextBoxContent(new W.Paragraph(new W.Run(new W.Text("상자 안 글")))))))))));
        var ws = _f.Start();

        Assert.DoesNotContain("상자 안", await Call(_docx, "docx_read", ws, new { path = "a.docx" }));
        Assert.Contains("바꾼 개수: 1", await Call(_docx, "docx_replace_text", ws, new { path = "a.docx", find = "상자 안", replace = "박스 속" }));
        Assert.Contains("박스 속 글", DocxText(ws, "a.docx"));
    }

    // ---------- files that do not exist yet (R20) ----------

    static JsonObject Path_(string path) => new() { ["path"] = path };

    [Fact]
    public async Task Open_document_on_a_new_docx_name_activates_the_docx_tools_and_names_docx_new()
    {
        var ws = _f.Start();
        var t = Framework("만들어 줘");
        Assert.Equal(["open_document"], t.Tools.Select(x => x.Name));

        var r = await t.CallAsync("open_document", Path_("new.docx"), default);

        Assert.Contains("파일이 아직 없습니다", r);
        Assert.Contains("docx_new", r);
        Assert.DoesNotContain("start_edit_mode", r);
        Assert.Equal(["open_document", .. _docx.Tools.Select(x => x.Name)], t.Tools.Select(x => x.Name));
        Assert.Empty(ws.Changes());
        // the next question of the conversation still has them
        t.Prepare(new TurnContext("c1", "계속", []));
        Assert.Contains("docx_new", t.Tools.Select(x => x.Name));
        Assert.Contains("새 문서를 만들었습니다", await t.CallAsync("docx_new", Path_("new.docx"), default));
        Assert.Equal(ChangeKind.Added, Assert.Single(ws.Changes()).Kind);
    }

    [Fact]
    public async Task Open_document_on_a_new_docx_name_outside_edit_mode_points_to_start_edit_mode()
    {
        var t = Framework("만들어 줘");

        var r = await t.CallAsync("open_document", Path_(Path.Combine(_f.Outside, "new.docx")), default);

        Assert.Contains("docx_new", r);
        Assert.Contains("start_edit_mode", r);
        Assert.Contains("docx_new", t.Tools.Select(x => x.Name));
        Assert.Contains("start_edit_mode", await t.CallAsync("docx_new", Path_("new.docx"), default));
        Assert.False(File.Exists(Path.Combine(_f.Outside, "new.docx")));
    }

    [Fact]
    public async Task Open_document_refuses_paths_that_escape_or_cannot_be_made_and_unknown_extensions()
    {
        _f.Start();
        var t = Framework("만들어 줘");

        Assert.Contains("'..'", await t.CallAsync("open_document", Path_(@"..\x.docx"), default));
        Assert.Contains("파일이 없습니다", await t.CallAsync("open_document", Path_(Path.Combine(_f.Outside, "x.docx")), default));
        Assert.Contains("네트워크", await t.CallAsync("open_document", Path_(@"\\ql-no-such-host\share\x.docx"), default));
        Assert.Contains("파일이 없습니다", await t.CallAsync("open_document", Path_("new.xyz"), default));
        Assert.Contains("파일이 없습니다", await t.CallAsync("open_document", Path_("new.md"), default)); // no *_new tool for Markdown
        Assert.Equal(["open_document"], t.Tools.Select(x => x.Name));
    }

    [Fact]
    public async Task A_deleted_docx_name_can_be_made_again()
    {
        Sample();
        var ws = _f.Start();
        ws.Delete("a.docx");
        var t = Framework("만들어 줘");

        Assert.Contains("파일이 아직 없습니다", await t.CallAsync("open_document", Path_("a.docx"), default));
        Assert.Contains("새 문서를 만들었습니다", await t.CallAsync("docx_new", Path_("a.docx"), default));

        Assert.True(ws.Exists("a.docx"));
        Assert.Empty(DocxSample.Blocks(ws.PathToRead("a.docx")));
    }

    [Theory]
    [InlineData("보고서.docx 만들어줘")]
    [InlineData("\"보고서.docx\" 만들어줘")]
    [InlineData("보고서.docx를 만들어줘")]
    [InlineData("sub/보고서.docx 만들어줘")]
    [InlineData("워드(.docx)로 만들어줘")]
    [InlineData(".docx 파일 하나 만들어줘")]
    public void A_mentioned_docx_name_or_extension_activates_docx_before_the_file_exists(string text)
    {
        Assert.Equal(["open_document", .. _docx.Tools.Select(x => x.Name)], Framework(text).Tools.Select(x => x.Name));
        _f.Start();
        Assert.Equal(["open_document", .. _docx.Tools.Select(x => x.Name)], Framework(text).Tools.Select(x => x.Name));
    }

    [Theory]
    [InlineData("보고서 만들어줘")]
    [InlineData("docx 라는 말만 해도")]
    [InlineData("a.xyz 만들어줘")]
    [InlineData("README.md 만들어줘")]
    [InlineData("버전 1.2.4 에서 만들어줘")]
    [InlineData("example.com 에 접속")]
    public void Text_without_a_creatable_file_activates_nothing(string text)
    {
        Assert.Equal(["open_document"], Framework(text).Tools.Select(x => x.Name));
        _f.Start();
        Assert.Equal(["open_document"], Framework(text).Tools.Select(x => x.Name));
    }

    [Fact]
    public void A_mention_that_leaves_the_folder_or_is_a_network_path_activates_nothing_and_does_not_touch_the_disk()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var text in new[] { "\"\\\\ql-no-such-host\\share\\x.docx\" 만들어줘", "\"//ql-no-such-host/share/x.docx\" 만들어줘", "\"\\\\?\\C:\\x.docx\" 만들어줘", @"\\ql-no-such-host\share\x.docx 만들어줘" })
            Assert.Equal(["open_document"], Framework(text).Tools.Select(x => x.Name));
        _f.Start();
        foreach (var text in new[] { "\"..\\x.docx\" 만들어줘", $"\"{Path.Combine(_f.Outside, "x.docx")}\" 만들어줘", "\"\\\\ql-no-such-host\\share\\x.docx\" 만들어줘" })
            Assert.Equal(["open_document"], Framework(text).Tools.Select(x => x.Name));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3)); // a probe of the host would wait for the network
    }

    [Fact]
    public void An_attachment_that_does_not_exist_still_activates_nothing()
    {
        Assert.Equal(["open_document"], Framework("만들어 줘", new Attachment("file", Path.Combine(_f.Outside, "none.docx"))).Tools.Select(x => x.Name));
    }
}
