using System.Text;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs;
using Quicklight.Core.Docs.Formats;
using static Quicklight.Tests.DocFixture;

namespace Quicklight.Tests;

public class HtmlCssToolsTests : IDisposable
{
    readonly DocFixture _f = new();
    readonly HtmlTools _html = new();
    readonly CssTools _css = new();

    public void Dispose() => _f.Dispose();

    // Odd spacing, quotes, casing and entities: a re-serialized document would change all of them.
    const string Page = "<!DOCTYPE html>\n<HTML lang=ko>\n<head>\n  <meta  charset='utf-8'/>\n  <title>t &amp; u</title>\n</head>\n<body>\n  <!-- keep <div> -->\n"
        + "  <DIV id=main  class='a b'\n       data-x=\"1>0\">\n    <p>first &nbsp;</p>\n    <ul>\n      <li>one\n      <li class=two>two\n    </ul>\n  </Div>\n</body>\n</html>\n";

    async Task<(EditWorkspace Ws, string Result)> Edit(string text, string tool, object args)
    {
        _f.Write("p.html", text);
        var ws = _f.Start(Guid.NewGuid().ToString("N"));
        return (ws, await Call(_html, tool, ws, args));
    }

    async Task<string> Set(string text, string selector, string html, string mode, int? index = null)
    {
        var (ws, r) = await Edit(text, "html_set", new { path = "p.html", selector, html, mode, index });
        Assert.False(r.StartsWith("오류"), r);
        return Current(ws, "p.html");
    }

    /// <summary>A refusal says why and leaves no overlay copy and no undo step.</summary>
    async Task<string> Refused(IFormatTools tools, string file, string text, string tool, object args)
    {
        _f.Write(file, text);
        var ws = _f.Start(Guid.NewGuid().ToString("N"));
        var r = await Call(tools, tool, ws, args);
        Assert.Empty(ws.Changes());
        Assert.Equal(0, ws.Undo(1));
        return r;
    }

    Task<string> Refused(string text, string tool, object args) => Refused(_html, "p.html", text, tool, args);

    // ---------- the list ----------

    [Fact]
    public void Tools_are_the_line_tools_then_own_ones_and_no_run()
    {
        Assert.Equal(["html_read", "html_replace_lines", "html_insert", "html_find_replace", "html_query", "html_set", "html_set_attr", "html_check"],
            _html.Tools.Select(t => t.Name));
        Assert.Equal(["css_read", "css_replace_lines", "css_insert", "css_find_replace", "css_rules", "css_set", "css_check"], _css.Tools.Select(t => t.Name));
        foreach (var check in new[] { _html.Tools[^1], _css.Tools[^1] }) Assert.Equal((ToolRisk.Read, false), (check.Risk, check.AsksItself)); // nothing is started
        Assert.Equal(ToolRisk.Write, _html.Tools.Single(t => t.Name == "html_set").Risk);
        Assert.Equal(ToolRisk.Write, _css.Tools.Single(t => t.Name == "css_set").Risk);
        Assert.Same(_html.Tools, _html.Tools);
        Assert.Equal([DocFormat.Html], _html.Formats);
        Assert.Equal([DocFormat.Css], _css.Formats);
    }

    // ---------- html_set ----------

    [Fact]
    public async Task Set_inner_keeps_rest_of_file_byte_identical()
    {
        Assert.Equal(Page.Replace("<p>first &nbsp;</p>", "<p>새 <b>글</b></p>"), await Set(Page, "p", "새 <b>글</b>", "inner"));
    }

    [Fact]
    public async Task Each_mode_changes_only_its_span()
    {
        Assert.Equal(Page.Replace("<p>first &nbsp;</p>", "<h2>x</h2>"), await Set(Page, "#main p", "<h2>x</h2>", "replace"));
        Assert.Equal(Page.Replace("first &nbsp;</p>", "first &nbsp;<i>end</i></p>"), await Set(Page, "p", "<i>end</i>", "append"));
        Assert.Equal(Page.Replace("<p>first", "<p><i>start</i>first"), await Set(Page, "p", "<i>start</i>", "prepend"));
        Assert.Equal(Page.Replace("<p>first &nbsp;</p>", ""), await Set(Page, "p", "", "remove"));
        Assert.Equal(Page.Replace("<p>first &nbsp;</p>", "<p></p>"), await Set(Page, "p", "", "inner"));
    }

    [Fact]
    public async Task Implied_end_tags()
    {
        Assert.Equal(Page.Replace("<li>one\n", "<li>1\n"), await Set(Page, "li", "1", "inner", 0));
        Assert.Equal(Page.Replace("<li class=two>two\n", "<li>2</li>\n"), await Set(Page, "li.two", "<li>2</li>", "replace"));
        Assert.Equal(Page.Replace("<li class=two>two", "<li class=two>two!"), await Set(Page, ".two", "!", "append"));
        Assert.Equal("<div>\n<p>a<p>B</div>", await Set("<div>\n<p>a<p>b</div>", "p + p", "B", "inner"));
        Assert.Equal("<p>a\n<div>x</div>", await Set("<p>b\n<div>x</div>", "p", "a", "inner"));
        Assert.Equal("<table><tbody><tr><td>1<td>2</table>", await Set("<table><tbody><tr><td>1<td>9</table>", "td + td", "2", "inner"));
    }

    [Fact]
    public async Task Table_rows_and_templates()
    {
        const string table = "<table>\n  <tr><td>1</td></tr>\n</table>\n";
        Assert.Equal(table.Replace("</tr>", "</tr><tr><td>2</td></tr>"), await Set(table, "tr", "<tr><td>1</td></tr><tr><td>2</td></tr>", "replace"));
        const string template = "<body>\n<template id=t><ul><li>a</li></ul></template>\n</body>";
        Assert.Equal(template.Replace("<li>a</li>", "<li>b</li>"), await Set(template, "li", "<li>b</li>", "replace"));
        Assert.Equal(template.Replace("<ul><li>a</li></ul>", "<p>z</p>"), await Set(template, "#t", "<p>z</p>", "inner"));
        Assert.Equal(template.Replace("</ul>", "</ul><p>z</p>"), await Set(template, "#t", "<p>z</p>", "append"));
    }

    [Fact]
    public async Task Synthesised_elements_are_refused()
    {
        foreach (var (text, selector) in new[] { ("<table><tr><td>1</td></tr></table>", "tbody"), ("<p>x</p>", "body"), ("<p>x</p>", "head"), ("<p>x</p>", "html"), ("a</p>b", "p") })
        {
            var r = await Refused(text, "html_set", new { path = "p.html", selector, html = "<i>y</i>", mode = "inner" });
            Assert.Contains("원문에 없는 요소라 직접 바꿀 수 없습니다", r);
        }
        Assert.Contains("원문에 없는 요소", await Refused("<p>x</p>", "html_set_attr", new { path = "p.html", selector = "body", name = "class", value = "a" }));
    }

    [Fact]
    public async Task Broken_or_misplaced_fragments_are_refused()
    {
        const string text = "<div id=a><p>x</p></div>\n<p>after</p>\n";
        foreach (var (mode, selector, html) in new[]
        {
            ("inner", "#a", "</div><div>"), ("inner", "#a", "<div>"), ("replace", "#a", "<span>x"), ("append", "#a", "x</p>"),
            ("replace", "#a", "<b><i>x</b></i>"), ("inner", "#a", "a <!-- open"), ("inner", "#a", "<a href=\"x>y</a>"), ("inner", "#a", "<script>x"),
            ("inner", "#a p", "<div>block in p</div>"), ("append", "#a", "<td>cell</td>"), ("inner", "#a", "<div/>"),
        })
        {
            var r = await Refused(text, "html_set", new { path = "p.html", selector, html, mode });
            Assert.True(r.StartsWith("오류"), $"{mode} {html} => {r}");
        }
        Assert.StartsWith("오류", await Refused("<script>var a;</script>", "html_set", new { path = "p.html", selector = "script", html = "x</script><p>", mode = "inner" }));
    }

    [Fact]
    public async Task Misnested_source_is_refused_not_corrupted()
    {
        var r = await Refused("<b><p>x</b>y</p>", "html_set", new { path = "p.html", selector = "p", html = "", mode = "remove" });
        Assert.StartsWith("오류", r);
    }

    [Fact]
    public async Task Ambiguous_selector_refused()
    {
        var r = await Refused(Page, "html_set", new { path = "p.html", selector = "li", html = "x", mode = "inner" });
        Assert.Contains("2개", r);
        Assert.Contains("index", r);
        Assert.Contains("범위", await Refused(Page, "html_set", new { path = "p.html", selector = "li", html = "x", mode = "inner", index = 2 }));
        Assert.Contains("범위", await Refused(Page, "html_set", new { path = "p.html", selector = "li", html = "x", mode = "inner", index = -1 }));
        Assert.Contains("2개", await Refused(Page, "html_set_attr", new { path = "p.html", selector = "li", name = "id", value = "x" }));
        Assert.Contains("없습니다", await Refused(Page, "html_set", new { path = "p.html", selector = "h6", html = "x", mode = "inner" }));
        Assert.Contains("mode", await Refused(Page, "html_set", new { path = "p.html", selector = "p", html = "x", mode = "outer" }));
    }

    [Theory]
    [InlineData("div[")]
    [InlineData(">>")]
    [InlineData("p:nope")]
    [InlineData("#1")]
    public async Task Invalid_selector_is_a_korean_message(string selector)
    {
        Assert.Contains("선택자", await Refused(Page, "html_set", new { path = "p.html", selector, html = "x", mode = "inner" }));
        Assert.Contains("선택자", await Refused(Page, "html_query", new { path = "p.html", selector }));
    }

    [Fact]
    public async Task Void_and_self_closing_elements()
    {
        const string text = "<p>a<br/>b<img src=x.png alt=y>c</p>\n<svg viewBox=\"0 0 1 1\"><path d=M0 /><g/></svg>\n<div>d</div>";
        Assert.Equal(text.Replace("<br/>", "<hr>").Replace("<hr>", "<wbr>"), await Set(text, "br", "<wbr>", "replace"));
        Assert.Equal(text.Replace("<img src=x.png alt=y>", ""), await Set(text, "img", "", "remove"));
        Assert.Equal(text.Replace("<path d=M0 />", ""), await Set(text, "path", "", "remove"));
        Assert.Equal(text.Replace("<g/>", "<g><path/></g>"), await Set(text, "g", "<g><path/></g>", "replace"));
        Assert.Equal(text.Replace("<g/></svg>", "<g/><circle r=\"1\"/></svg>"), await Set(text, "svg", "<circle r=\"1\"/>", "append"));
        foreach (var (selector, mode) in new[] { ("br", "inner"), ("img", "append"), ("path", "prepend") })
            Assert.Contains("내용을 넣을 수 없", await Refused(text, "html_set", new { path = "p.html", selector, html = "x", mode }));
    }

    [Fact]
    public async Task Raw_text_elements()
    {
        const string text = "<head><style>\n  a > b { c: \"</p>\" }\n</style><script>\n  if (a < b && c) x = '<div></p>';\n</script></head><body><textarea>\n<b>&amp;</textarea><p>x</p></body>";
        Assert.Equal(text.Replace("if (a < b && c) x = '<div></p>';", "y();"), await Set(text, "script", "\n  y();\n", "inner"));
        Assert.Equal(text.Replace("c: \"</p>\" }\n", "c: \"</p>\" }\np{}\n"), await Set(text, "style", "p{}\n", "append"));
        Assert.Equal(text.Replace("<textarea>\n", "<textarea>\n<i>"), await Set(text, "textarea", "<i>", "prepend"));
        Assert.Equal(text.Replace("<p>x</p>", "<p>y</p>"), await Set(text, "p", "y", "inner"));
        Assert.Equal(text.Replace("<p>x</p>", "<script>a<b</script>"), await Set(text, "p", "<script>a<b</script>", "replace"));
    }

    [Fact]
    public async Task Crlf_bom_and_cp949_are_preserved()
    {
        const string text = "<meta charset=euc-kr>\r\n<div>\r\n  <p>한글</p>\r\n</div>\r\n";
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp949 = Encoding.GetEncoding(949);
        _f.Write("k.html", cp949.GetBytes(text));
        _f.Write("b.html", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)]);
        var ws = _f.Start();

        await Call(_html, "html_set", ws, new { path = "k.html", selector = "p", html = "<p>새\r\n글</p>", mode = "replace" });
        await Call(_html, "html_set_attr", ws, new { path = "b.html", selector = "p", name = "title", value = "😀" });

        Assert.Equal(cp949.GetBytes(text.Replace("<p>한글</p>", "<p>새\r\n글</p>")), File.ReadAllBytes(ws.PathToRead("k.html")));
        Assert.Equal([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text.Replace("<p>", "<p title=\"😀\">"))], File.ReadAllBytes(ws.PathToRead("b.html")));
    }

    [Fact]
    public async Task Offsets_after_emoji_and_lone_cr()
    {
        const string text = "<p>😀😀</p>\r<p id=b>x</p>";
        Assert.Equal(text.Replace(">x<", ">y<"), await Set(text, "#b", "y", "inner"));
    }

    [Fact]
    public async Task Deleted_file_and_no_workspace()
    {
        var full = _f.Write("p.html", "<p>x</p>");
        var ws = _f.Start();
        ws.Delete("p.html");
        foreach (var (tool, args) in new (string, object)[] { ("html_query", new { path = "p.html", selector = "p" }), ("html_set", new { path = "p.html", selector = "p", html = "y", mode = "inner" }), ("html_check", new { path = "p.html" }) })
            Assert.Contains("파일이 없습니다", await Call(_html, tool, ws, args));
        Assert.Contains("start_edit_mode", await Call(_html, "html_set", null, new { path = full, selector = "p", html = "y", mode = "inner" }));
        Assert.Contains("start_edit_mode", await Call(_css, "css_set", null, new { path = full, selector = "p", property = "color", value = "red" }));
        Assert.Equal("<p>x</p>", File.ReadAllText(full));
    }

    // ---------- html_set_attr ----------

    async Task<string> Attr(string text, string selector, string name, string? value)
    {
        var (ws, r) = await Edit(text, "html_set_attr", new { path = "p.html", selector, name, value });
        Assert.False(r.StartsWith("오류"), r);
        return Current(ws, "p.html");
    }

    [Fact]
    public async Task Set_attribute_touches_only_its_span()
    {
        const string text = "<div  id = 'x'\n  class=a hidden data-v=\"1\" ><br /><input disabled/></div>";
        Assert.Equal(text.Replace("'x'", "'&#39;\"&amp;'"), await Attr(text, "div", "id", "'\"&"));
        Assert.Equal(text.Replace("\"1\"", "\"&quot;'&lt;\"").Replace("&lt;", "&amp;lt;"), await Attr(text, "div", "data-v", "\"'&lt;"));
        Assert.Equal(text.Replace("class=a", "class=\"b c\""), await Attr(text, "div", "CLASS", "b c"));
        Assert.Equal(text.Replace(" hidden", " hidden=\"\""), await Attr(text, "div", "hidden", ""));
        Assert.Equal(text.Replace("data-v=\"1\" >", "data-v=\"1\" title=\"t\" >"), await Attr(text, "div", "title", "t"));
        Assert.Equal(text.Replace("<br />", "<br class=\"z\" />"), await Attr(text, "br", "class", "z"));
        Assert.Equal(text.Replace("disabled/>", "disabled name=\"n\"/>"), await Attr(text, "input", "name", "n"));
        Assert.Equal(text.Replace("\n  class=a", ""), await Attr(text, "div", "class", null));
        Assert.Equal(text.Replace("  id = 'x'", ""), await Attr(text, "div", "id", null));
        Assert.Equal("<a y=\"2\">t</a>", await Attr("<a x=\"1\"y=\"2\">t</a>", "a", "x", null));
        Assert.Equal("<a onclick=\"go()\" href=\"javascript:x\">t</a>", await Attr("<a onclick=\"go()\">t</a>", "a", "href", "javascript:x"));
        Assert.Equal("<svg viewBox=\"0 0 2 2\"></svg>", await Attr("<svg viewBox=\"0 0 1 1\"></svg>", "svg", "viewbox", "0 0 2 2"));
        Assert.Equal("<P Id=\"2\">t</P>", await Attr("<P Id=\"1\">t</P>", "p", "id", "2"));
        Assert.Equal("<svg><use xlink:href=\"#b\" v-on:x=\"1\"/></svg>", await Attr("<svg><use xlink:href=\"#a\" v-on:x=\"1\"/></svg>", "use", "xlink:href", "#b"));
        Assert.Equal("<svg><use/></svg>", await Attr("<svg><use xlink:href=\"#a\"/></svg>", "use", "xlink:href", null));
        Assert.Equal("<p>t</p>", await Attr("<p id=1 id=2>t</p>", "p", "id", null)); // a second one would take over
    }

    [Fact]
    public async Task Set_attribute_refusals()
    {
        foreach (var name in new[] { "a b", "a=b", "a\"b", "a>b", "1a", "a'" })
            Assert.Contains("속성 이름", await Refused("<p>x</p>", "html_set_attr", new { path = "p.html", selector = "p", name, value = "v" }));
        Assert.Contains("없어", await Refused("<p>x</p>", "html_set_attr", new { path = "p.html", selector = "p", name = "id" }));
    }

    // ---------- html_query and html_check ----------

    [Fact]
    public async Task Query_shows_source_with_numbers()
    {
        _f.Write("p.html", Page);
        var path = Path.Combine(_f.Outside, "o.html");
        File.WriteAllText(path, string.Concat(Enumerable.Range(0, 30).Select(i => $"<i>{i}</i>\n")));
        var ws = _f.Start();

        var r = await Call(_html, "html_query", ws, new { path = "p.html", selector = "li" });
        Assert.Contains("2개", r);
        Assert.Contains("[0] 줄 13", r);
        Assert.Contains("<li class=two>two", r);
        Assert.Contains("원문에 없는 요소", await Call(_html, "html_query", null, new { path, selector = "body" }));

        var many = await Call(_html, "html_query", null, new { path, selector = "i" });
        Assert.Contains("30개", many);
        Assert.Contains("[19]", many);
        Assert.DoesNotContain("[20]", many);
        Assert.True(many.Length <= 5000);
    }

    [Fact]
    public async Task Check_reports_missing_alt()
    {
        _f.Write("there.png", "x");
        _f.Write("p.html", "<!DOCTYPE html>\n<title>t</title>\n<div id=a></div>\n<div id=a></div>\n<img src=there.png>\n<img src=gone.png alt=\"\">\n"
            + "<a href=\"https://x.invalid/\">w</a><a href=#top>t</a><a href=\"\\\\host\\share\\a\">n</a>\n<template><img src=data:,></template>\n");
        var ws = _f.Start();

        var r = await Call(_html, "html_check", ws, new { path = "p.html" });
        Assert.Contains("줄 5: alt 가 없는 img", r);
        Assert.Contains("줄 8: alt 가 없는 img", r);
        Assert.DoesNotContain("줄 6: alt", r);
        Assert.Contains("중복 id \"a\"", r);
        Assert.Contains("gone.png", r);
        Assert.DoesNotContain("없는 파일 there.png", r);
        Assert.DoesNotContain("x.invalid", r);
        Assert.Contains("확인하지 않은", r);
    }

    [Fact]
    public async Task Check_reports_parser_errors_and_passes_a_good_page()
    {
        _f.Write("good.html", "<!DOCTYPE html>\n<html><head><title>t</title></head><body><p>x</p></body></html>\n");
        _f.Write("bad.html", "<!DOCTYPE html>\n<div></span></div>\n");
        var ws = _f.Start();

        Assert.Contains("문제가 없습니다", await Call(_html, "html_check", ws, new { path = "good.html" }));
        var r = await Call(_html, "html_check", ws, new { path = "bad.html" });
        Assert.Contains("파서 오류", r);
        Assert.Contains("줄 2, 열", r);
    }

    [Fact]
    public async Task No_external_loading()
    {
        // No loader service at all: nothing can be fetched whatever the document asks for.
        Assert.Null(HtmlTools.Context.GetService<AngleSharp.Io.IDocumentLoader>());
        Assert.Null(HtmlTools.Context.GetService<AngleSharp.Io.IResourceLoader>());
        Assert.Empty(HtmlTools.Context.GetServices<AngleSharp.Io.IRequester>());
        Assert.Null(HtmlTools.Context.GetService<AngleSharp.Scripting.IScriptingService>());
        Assert.Null(CssTools.Context.GetService<AngleSharp.Io.IDocumentLoader>());
        Assert.Null(CssTools.Context.GetService<AngleSharp.Io.IResourceLoader>());
        Assert.Empty(CssTools.Context.GetServices<AngleSharp.Io.IRequester>());

        const string text = "<link rel=stylesheet href=\"http://127.0.0.1:9/x.css\"><img src=\"\\\\host\\share\\a.png\"><script src=http://127.0.0.1:9/a.js></script>"
            + "<iframe src=\"file://host/a\"></iframe><style>@import url(http://127.0.0.1:9/y.css);</style><p>x</p>";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(text.Replace(">x<", ">y<"), await Set(text, "p", "y", "inner"));
        _f.Write("e.html", text);
        _f.Write("e.css", "@import url(http://127.0.0.1:9/y.css);\na { background: url(\\\\host\\share\\a.png) }\n");
        var ws = _f.Start("check");
        await Call(_html, "html_check", ws, new { path = "e.html" });
        await Call(_css, "css_check", ws, new { path = "e.css" });
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10)); // a probe of \\host would take longer
    }

    [Fact]
    public async Task Huge_documents_are_refused_and_deep_ones_do_not_crash()
    {
        _f.Write("deep.html", string.Concat(Enumerable.Repeat("<div>", 20_000)));
        _f.Write("many.html", string.Concat(Enumerable.Repeat("<i></i>", 60_000)));
        var ws = _f.Start();
        Assert.Contains("20000개", await Call(_html, "html_query", ws, new { path = "deep.html", selector = "div" }));
        Assert.NotEmpty(await Call(_html, "html_check", ws, new { path = "deep.html" }));
        Assert.Contains("너무", await Call(_html, "html_check", ws, new { path = "many.html" }));
        Assert.Contains("선택자", await Call(_html, "html_query", ws, new { path = "deep.html", selector = new string('a', 400) }));
    }

    // ---------- css ----------

    const string Sheet = "@charset \"utf-8\";\n/* { not a rule } */\n.a {\n  color: red;   /* c; } */\n  background: url(data:image/png;base64,AA{}==);\n}\n\n"
        + "a::after { content: \"} ; {\" }\n@media (max-width: 600px) {\n  .a { color: blue !important }\n}\n@font-face { font-family: x; src: url('a;b.woff') }\n";

    async Task<string> Css(string text, object args)
    {
        _f.Write("s.css", text);
        var ws = _f.Start(Guid.NewGuid().ToString("N"));
        var r = await Call(_css, "css_set", ws, args);
        Assert.False(r.StartsWith("오류"), r);
        return Current(ws, "s.css");
    }

    [Fact]
    public async Task Css_set_creates_rule()
    {
        Assert.Equal(Sheet + "\n.new > b {\n  margin: 0 auto;\n}\n", await Css(Sheet, new { path = "s.css", selector = ".new > b", property = "margin", value = "0 auto;" }));
        Assert.Equal("a { x: 1 }\n\nb {\n  c: d;\n}\n", await Css("a { x: 1 }\n", new { path = "s.css", selector = "b", property = "c", value = "d" }));
        Assert.Equal("b {\n  c: d;\n}".ReplaceLineEndings(), await Css("", new { path = "s.css", selector = "b", property = "c", value = "d" })); // a file with no line break takes the system's
    }

    [Fact]
    public async Task Css_replace_keeps_every_other_byte()
    {
        Assert.Equal(Sheet.Replace("content: \"} ; {\"", "content: \"x\""), await Css(Sheet, new { path = "s.css", selector = "a::after", property = "CONTENT", value = "\"x\"" }));
        Assert.Equal(Sheet.Replace("color: red;", "color: #000 !important;"), await Css(Sheet, new { path = "s.css", selector = " .a ", property = "color", value = "#000 !important", index = 0 }));
        Assert.Equal(Sheet.Replace("blue !important", "green"), await Css(Sheet, new { path = "s.css", selector = ".a", property = "color", value = "green", media = "(max-width:600px)" }));
        Assert.Equal(Sheet.Replace("url(data:image/png;base64,AA{}==)", "none"), await Css(Sheet, new { path = "s.css", selector = ".a", property = "background", value = "none", index = 0 }));
        Assert.Equal(Sheet.Replace("font-family: x", "font-family: y"), await Css(Sheet, new { path = "s.css", selector = "@font-face", property = "font-family", value = "y" }));
        Assert.Equal("a{x:1;y:3}", await Css("a{x:1;y:2}", new { path = "s.css", selector = "a", property = "y", value = "3" }));
        Assert.Equal("a { x: 1; x: 9 }", await Css("a { x: 1; x: 2 }", new { path = "s.css", selector = "a", property = "x", value = "9" }));
        Assert.Equal("a { x: 9 !important; x: 2 }", await Css("a { x: 1 !important; x: 2 }", new { path = "s.css", selector = "a", property = "x", value = "9 !important" }));
        Assert.Equal("a { x: 2 /* keep */; }", await Css("a { x: 1 /* keep */; }", new { path = "s.css", selector = "a", property = "x", value = "2" }));
        Assert.Equal("h1,\nh2 { --V: { a; b }; --v: 2 }", await Css("h1,\nh2 { --V: { a; b }; --v: 1 }", new { path = "s.css", selector = "h1, h2", property = "--v", value = "2" }));
    }

    [Theory]
    [InlineData("a {\n  x: 1;\n}\n", "a {\n  x: 1;\n  y: 2;\n}\n")]
    [InlineData("a {\n    x: 1\n}\n", "a {\n    x: 1;\n    y: 2;\n}\n")]
    [InlineData("a {\n\tx: 1; /* why */\n}\n", "a {\n\tx: 1; /* why */\n\ty: 2;\n}\n")]
    [InlineData("a { x: 1 }", "a { x: 1; y: 2 }")]
    [InlineData("a { x: 1; }", "a { x: 1; y: 2; }")]
    [InlineData("a {}", "a { y: 2; }")]
    [InlineData("a {\n}\n", "a {\n  y: 2;\n}\n")]
    [InlineData("  a {\n  }\n", "  a {\n    y: 2;\n  }\n")]
    [InlineData("a {\n  &:hover { x: 1 }\n}", "a {\n  y: 2;\n  &:hover { x: 1 }\n}")]
    public async Task Css_add_property(string before, string after) =>
        Assert.Equal(after, await Css(before, new { path = "s.css", selector = "a", property = "y", value = "2" }));

    [Theory]
    [InlineData("a {\n  x: 1;\n  y: 2;\n}\n", "a {\n  x: 1;\n}\n")]
    [InlineData("a {\n  y: 2;\n  x: 1;\n}\n", "a {\n  x: 1;\n}\n")]
    [InlineData("a { y: 2; x: 1 }", "a { x: 1 }")]
    [InlineData("a { x: 1; y: 2 }", "a { x: 1; }")]
    [InlineData("a { y: 2 }", "a { }")]
    [InlineData("a { y: 1; x: 1; y: 2; }", "a { x: 1; }")]
    public async Task Css_remove_property(string before, string after) =>
        Assert.Equal(after, await Css(before, new { path = "s.css", selector = "a", property = "y" }));

    Task<string> CssRefused(string text, object args) => Refused(_css, "s.css", text, "css_set", args);

    [Fact]
    public async Task Css_ambiguity_and_refusals()
    {
        var r = await CssRefused(Sheet, new { path = "s.css", selector = ".a", property = "color", value = "x" });
        Assert.Contains("2개", r);
        Assert.Contains("[0] 줄 3", r);
        Assert.Contains("[1] 줄 10 · @media (max-width:600px)", r);
        Assert.Contains("범위", await CssRefused(Sheet, new { path = "s.css", selector = ".a", property = "color", value = "x", index = 2 }));
        Assert.Contains("@media", await CssRefused(Sheet, new { path = "s.css", selector = "a::after", property = "color", value = "x", media = "print" }));
        Assert.Contains("없습니다", await CssRefused(Sheet, new { path = "s.css", selector = ".zz", property = "color" }));
        Assert.Contains("없어", await CssRefused(Sheet, new { path = "s.css", selector = "a::after", property = "color" }));
        foreach (var value in new[] { "red; top: 0", "red}", "red /*", "\"abc", "url(x", "a) b", "{x}", "red\\" })
            Assert.StartsWith("오류", await CssRefused("a { color: blue; b: c }\n", new { path = "s.css", selector = "a", property = "color", value }));
        Assert.Contains("속성 이름", await CssRefused("a {}", new { path = "s.css", selector = "a", property = "a:b", value = "1" }));
        foreach (var selector in new[] { "b {", "b[", "@media print", "b; c", "b /*" })
            Assert.StartsWith("오류", await CssRefused("a {}\n", new { path = "s.css", selector, property = "x", value = "1" }));
        Assert.StartsWith("오류", await CssRefused("a { x: 1 }\n/* open", new { path = "s.css", selector = "b", property = "x", value = "1" }));
        Assert.StartsWith("오류", await CssRefused("@media print {\n  a { x: 1 }\n", new { path = "s.css", selector = "b", property = "x", value = "1" }));
    }

    [Fact]
    public async Task Css_crlf_bom_preserved()
    {
        var bom = new byte[] { 0xEF, 0xBB, 0xBF };
        _f.Write("s.css", [.. bom, .. Encoding.UTF8.GetBytes("a {\r\n  content: \"한\";\r\n}\r\n")]);
        var ws = _f.Start();
        await Call(_css, "css_set", ws, new { path = "s.css", selector = "a", property = "color", value = "red" });
        Assert.Equal([.. bom, .. Encoding.UTF8.GetBytes("a {\r\n  content: \"한\";\r\n  color: red;\r\n}\r\n")], File.ReadAllBytes(ws.PathToRead("s.css")));
    }

    [Fact]
    public async Task Css_rules_lists_lines_and_conditions()
    {
        _f.Write("s.css", Sheet);
        var ws = _f.Start();

        var all = await Call(_css, "css_rules", ws, new { path = "s.css" });
        Assert.Contains("줄 3 · .a { color: red; background: url(data:image/png;base64,AA{}==) }", all);
        Assert.Contains("줄 8 · a::after { content: \"} ; {\" }", all);
        Assert.Contains("줄 10 · @media (max-width:600px) › .a { color: blue !important }", all);

        var a = await Call(_css, "css_rules", ws, new { path = "s.css", selector = ".a" });
        Assert.Contains("[0] 줄 3", a);
        Assert.Contains("[1] 줄 10", a);
        Assert.DoesNotContain("after", a);
        Assert.Contains("없습니다", await Call(_css, "css_rules", ws, new { path = "s.css", selector = ".zz" }));

        _f.Write("big.css", string.Concat(Enumerable.Range(0, 1000).Select(i => $".c{i} {{ color: red }}\n")));
        var big = await Call(_css, "css_rules", ws, new { path = "big.css" });
        Assert.True(big.Length <= 5000);
        Assert.Contains("외 ", big);
    }

    [Fact]
    public async Task Css_check_reports_problems_with_positions()
    {
        _f.Write("bad.css", "a { color red; }\n}\n.empty { }\n@foo bar;\nb { c: d\n");
        _f.Write("good.css", "@charset \"utf-8\";\n:root { --gap: 4px }\n.a:has(> b) { margin: clamp(1px, var(--gap), 9px); & b { top: 0 } }\n"
            + "@container (min-width: 1px) { .a { top: 0 } }\n@layer base { a { b: c } }\n@supports (display: grid) { a { display: grid } }\n@keyframes k { from { a: b } to { a: c } }\n::-webkit-scrollbar { width: 0 }\n");
        var ws = _f.Start();

        var r = await Call(_css, "css_check", ws, new { path = "bad.css" });
        Assert.Contains("줄 1, 열", r);
        Assert.Contains("줄 2, 열 1", r);
        Assert.Contains("줄 3: 빈 규칙 .empty", r);
        Assert.Contains("@foo", r);
        Assert.Contains("닫히지 않은", r);
        var good = await Call(_css, "css_check", ws, new { path = "good.css" });
        Assert.True(good.Contains("문제가 없습니다"), good);
    }

    [Fact]
    public async Task Css_deep_nesting_does_not_overflow()
    {
        _f.Write("deep.css", string.Concat(Enumerable.Repeat("@media print {", 20_000)));
        var ws = _f.Start();
        Assert.NotEmpty(await Call(_css, "css_rules", ws, new { path = "deep.css" }));
        Assert.Contains("닫히지 않은", await Call(_css, "css_check", ws, new { path = "deep.css" }));
    }
}
