using System.Text.Json.Nodes;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs;
using Quicklight.Core.Docs.Formats;

namespace Quicklight.Tests;

public class DocumentToolsTests : IDisposable
{
    readonly DocFixture _f = new();

    public void Dispose() => _f.Dispose();

    DocumentTools Create(string text = "고쳐 줘", params Attachment[] attachments)
    {
        var tools = new DocumentTools(_f.Sessions, [new TxtTools(), new MarkdownTools()]);
        tools.Prepare(new TurnContext("c1", text, attachments));
        return tools;
    }

    static IEnumerable<string> Names(DocumentTools t) => t.Tools.Select(x => x.Name);

    string Outside(string name, string text = "x\n")
    {
        var path = Path.Combine(_f.Outside, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Nothing_active_offers_only_open_document()
    {
        var t = Create();
        Assert.Equal(["open_document"], Names(t));
        Assert.Equal(20, t.Priority);
        Assert.Equal(ToolRisk.Read, t.Tools[0].Risk);
    }

    [Fact]
    public void Attachment_activates_its_format()
    {
        var t = Create("읽어 줘", new Attachment("file", Outside("n.md")));
        var names = Names(t).ToList();
        Assert.Contains("md_outline", names);
        Assert.Contains("txt_read", names);
        Assert.DoesNotContain(names, n => n.StartsWith("docx_"));
        Assert.Equal("open_document", names[0]);
    }

    [Fact]
    public void Plain_text_attachment_gets_only_the_txt_tools()
    {
        var names = Names(Create("읽어", new Attachment("file", Outside("n.txt")))).ToList();
        Assert.Contains("txt_insert", names);
        Assert.DoesNotContain("md_outline", names);
    }

    [Fact]
    public void Attachment_that_does_not_exist_or_has_no_tools_activates_nothing()
    {
        Assert.Equal(["open_document"], Names(Create("x", new Attachment("file", Path.Combine(_f.Outside, "nope.md")))));
        var cs = Outside("a.cs", "class A {}");
        Assert.Equal(["open_document"], Names(Create("x", new Attachment("file", cs))));
    }

    [Fact]
    public void Path_in_the_text_activates_the_format()
    {
        var path = Outside("회의록.md");
        Assert.Contains("md_check", Names(Create($"{path} 를 고쳐 줘")));
        Assert.Contains("md_check", Names(Create($"\"{path}\" 고쳐 줘")));
        Assert.Contains("md_check", Names(Create($"{path}를 고쳐 줘")));     // a particle stuck to the path
        Assert.DoesNotContain("md_check", Names(Create(path.Replace(".md", ".mdx") + " 고쳐 줘")));
    }

    [Fact]
    public void Relative_path_in_the_text_counts_inside_edit_mode_only()
    {
        _f.Write("sub/보고서.md", "# a\n");
        Assert.DoesNotContain("md_check", Names(Create("sub/보고서.md 고쳐 줘")));
        _f.Start();
        var t = Create("sub/보고서.md 고쳐 줘");
        Assert.Contains("md_check", Names(t));
        Assert.Equal(_f.Sessions.For("c1")!.Root, t.PathBase);
    }

    [Fact]
    public void Edit_mode_file_is_judged_by_its_overlay_copy()
    {
        var ws = _f.Start();
        ws.Create("new.md", "# a\n"u8.ToArray());
        Assert.Contains("md_check", Names(Create("new.md 를 다듬어 줘")));
    }

    [Fact]
    public async Task Deleted_file_activates_nothing_and_cannot_be_opened()
    {
        _f.Write("a.md", "# a\n");
        var ws = _f.Start();
        ws.Delete("a.md");
        Assert.Equal(["open_document"], Names(Create("a.md 를 읽어 줘")));
        var t = Create();
        Assert.Contains("파일이 없습니다", await t.CallAsync("open_document", new JsonObject { ["path"] = "a.md" }, default));
        Assert.Equal(["open_document"], Names(t));
    }

    [Fact]
    public async Task Open_document_activates_next_step()
    {
        var path = Outside("n.md");
        var t = Create();
        Assert.DoesNotContain("md_outline", Names(t));

        var r = await t.CallAsync("open_document", new JsonObject { ["path"] = path }, default);

        Assert.Contains("Markdown (text/markdown)", r);
        Assert.Contains("확장자로 판단했습니다", r);
        Assert.Contains("md_outline", r);
        Assert.Contains("md_edit_section", Names(t));
        // the next question of the conversation still has them
        t.Prepare(new TurnContext("c1", "다음 질문", []));
        Assert.Contains("md_edit_section", Names(t));
        // another conversation does not
        t.Prepare(new TurnContext("c2", "다른 대화", []));
        Assert.Equal(["open_document"], Names(t));
    }

    [Fact]
    public async Task Open_document_without_tools_for_the_format_says_so()
    {
        var t = Create();
        var cs = Outside("a.cs", "class A {}");
        var r = await t.CallAsync("open_document", new JsonObject { ["path"] = cs }, default);
        Assert.Contains("C#", r);
        Assert.Contains("도구는 없습니다", r);
        Assert.Equal(["open_document"], Names(t));
    }

    [Fact]
    public async Task Open_document_explains_apple_and_google_formats()
    {
        var t = Create();
        var r = await t.CallAsync("open_document", new JsonObject { ["path"] = Outside("a.pages", "x") }, default);
        Assert.Contains("Windows 형식(docx/xlsx/pptx)으로 내보낸 뒤 다시 열어 주세요", r);
    }

    [Fact]
    public async Task Open_document_missing_or_refused_paths_are_text()
    {
        var t = Create();
        Assert.Contains("파일이 없습니다", await t.CallAsync("open_document", new JsonObject { ["path"] = Path.Combine(_f.Outside, "no.md") }, default));
        Assert.Contains("오류", await t.CallAsync("open_document", new JsonObject { ["path"] = "relative.md" }, default));
        Assert.Contains("오류", await t.CallAsync("open_document", new JsonObject { ["path"] = @"C:\Users\x\AppData\a.md" }, default));
    }

    [Fact]
    public async Task Tool_calls_in_edit_mode_lead_with_the_folder_and_tell_the_bar()
    {
        _f.Write("a.md", "# A\n");
        var ws = _f.Start();
        var touched = 0;
        _f.Sessions.Changed += _ => touched++;
        var t = Create("a.md 고쳐 줘");

        var read = await t.CallAsync("txt_read", new JsonObject { ["path"] = "a.md" }, default);
        Assert.StartsWith("기준: root\n", read);
        Assert.Equal(0, touched);

        await t.CallAsync("txt_insert", new JsonObject { ["path"] = "a.md", ["after_line"] = 1, ["text"] = "b" }, default);
        Assert.Equal(1, touched);
        Assert.Equal("# A\nb\n", DocFixture.Current(ws, "a.md"));
    }

    [Fact]
    public async Task Errors_come_back_as_text()
    {
        _f.Write("a.md", "# A\n");
        _f.Start();
        var t = Create("a.md 고쳐 줘");
        var r = await t.CallAsync("txt_replace_lines", new JsonObject { ["path"] = "a.md", ["from_line"] = 5, ["to_line"] = 6, ["text"] = "x" }, default);
        Assert.StartsWith("기준: root\n오류: ", r);
        Assert.Contains("범위", r);
    }

    [Fact]
    public async Task Write_tool_outside_edit_mode_answers_with_the_start_edit_mode_hint()
    {
        var t = Create("a.md 고쳐 줘", new Attachment("file", Outside("a.md")));
        var r = await t.CallAsync("txt_insert", new JsonObject { ["path"] = Path.Combine(_f.Outside, "a.md"), ["after_line"] = 0, ["text"] = "x" }, default);
        Assert.Contains("start_edit_mode", r);
        Assert.Equal("x\n", File.ReadAllText(Path.Combine(_f.Outside, "a.md")));
    }

    [Fact]
    public void Tool_list_is_byte_identical_while_nothing_changes()
    {
        var path = Outside("n.md");
        var t = Create("x", new Attachment("file", path));
        string Json() => string.Join("|", t.Tools.Select(x => x.Name + x.Description + x.Schema.ToJsonString()));
        var first = Json();
        Assert.Equal(first, Json());
        t.Prepare(new TurnContext("c1", "x", [new Attachment("file", path)]));
        Assert.Equal(first, Json());
        // txt and md together: the shared txt_* tools come once, first
        var both = Create("x", new Attachment("file", path), new Attachment("file", Outside("n.txt")));
        var names = Names(both).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Equal(Names(t), names);
    }

    [Fact]
    public void Describe_names_the_change()
    {
        var t = Create();
        Assert.Contains("a.md", t.Describe("txt_insert", new JsonObject { ["path"] = "a.md", ["after_line"] = 3 }));
        Assert.Contains("문서 열기", t.Describe("open_document", new JsonObject { ["path"] = "a.md" }));
        Assert.Equal("nope", t.Describe("nope", []));
    }

    [Fact]
    public void Sensitive_files_are_flagged_through_PathBase_like_other_edit_tools()
    {
        _f.Write("x.md", "a");
        _f.Start();
        var t = Create();
        Assert.Equal(_f.Sessions.For("c1")!.Root, t.PathBase);
        Assert.Null(SensitiveFiles.InArgs(new JsonObject { ["path"] = "x.md" }, t.PathBase));
        Assert.NotNull(SensitiveFiles.InArgs(new JsonObject { ["path"] = ".env" }, t.PathBase));
    }
}
