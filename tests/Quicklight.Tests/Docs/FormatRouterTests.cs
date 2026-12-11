using System.IO.Compression;
using System.Text;
using Quicklight.Core.Docs;

namespace Quicklight.Tests;

public class FormatRouterTests : IDisposable
{
    static readonly ProjectHints No = new(false, false, false, false, false, false);
    readonly string _dir = Path.Combine(Path.GetTempPath(), "ql-fmt-" + Guid.NewGuid().ToString("N"));

    public FormatRouterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    string Write(string name, byte[] bytes)
    {
        var p = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    string Write(string name, string text) => Write(name, Encoding.UTF8.GetBytes(text));

    string Zip(string name, params string[] entries)
    {
        var p = Path.Combine(_dir, name);
        using var zip = ZipFile.Open(p, ZipArchiveMode.Create);
        foreach (var e in entries) using (var w = new StreamWriter(zip.CreateEntry(e).Open())) w.Write("<x/>");
        return p;
    }

    [Theory]
    [InlineData("255044462D312E37", DocFormat.Pdf)]
    [InlineData("89504E470D0A1A0A0000", DocFormat.Png)]
    [InlineData("FFD8FFE000104A46", DocFormat.Jpeg)]
    [InlineData("474946383961", DocFormat.Gif)]
    [InlineData("52494646000000005745425056503820", DocFormat.Webp)]
    [InlineData("4944330300000000", DocFormat.Mp3)]
    [InlineData("FFFB906400000000", DocFormat.Mp3)]
    [InlineData("00000018667479704D344120", DocFormat.M4a)]
    [InlineData("00000014667479707174202000000000", DocFormat.Mov)]
    [InlineData("0000001C6674797069736F6D", DocFormat.Mp4)]
    [InlineData("FFF3906400000000", DocFormat.Mp3)]
    [InlineData("FFE3906400000000", DocFormat.Mp3)]
    [InlineData("FFFE680069000A00", DocFormat.Unknown)]   // UTF-16 LE BOM + "hi\n", not an MPEG frame
    [InlineData("FFF1508000000000", DocFormat.Unknown)]   // ADTS AAC (layer 00)
    [InlineData("00000018667479706865696300000000", DocFormat.Unknown)]   // heic
    [InlineData("000000186674797061766966", DocFormat.Unknown)]           // avif
    [InlineData("00000018667479706D696631", DocFormat.Unknown)]           // mif1
    [InlineData("000102030405", DocFormat.Unknown)]
    [InlineData("", DocFormat.Unknown)]
    public void Signature(string hex, DocFormat expected) => Assert.Equal(expected, FormatRouter.Sniff(Convert.FromHexString(hex)));

    [Theory]
    [InlineData("#!/usr/bin/env python3\nprint(1)\n", DocFormat.Python)]
    [InlineData("#!/usr/bin/env node\nconsole.log(1)\n", DocFormat.JavaScript)]
    [InlineData("  {\"a\": [1, 2], \"b\": \"x\"}", DocFormat.Json)]
    [InlineData("<?xml version=\"1.0\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>", DocFormat.Svg)]
    [InlineData("<!DOCTYPE html><html></html>", DocFormat.Html)]
    [InlineData("\n<HTML><body></body></HTML>", DocFormat.Html)]
    [InlineData("안녕하세요\n그냥 글입니다", DocFormat.Txt)]
    [InlineData("#!/bin/sh\necho hi\n", DocFormat.Txt)]
    public void Text_content(string text, DocFormat expected) => Assert.Equal(expected, FormatRouter.Sniff(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Docx_named_xlsx_follows_content()
    {
        var r = FormatRouter.Route(Zip("a.xlsx", "[Content_Types].xml", "word/document.xml"), "", No);
        Assert.Equal(DocFormat.Docx, r.Format);
        Assert.Contains("내용", r.Reason);
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", r.Mime);
    }

    [Theory]
    [InlineData("xl/workbook.xml", DocFormat.Xlsx)]
    [InlineData("ppt/presentation.xml", DocFormat.Pptx)]
    public void Ooxml_by_entries(string entry, DocFormat expected) =>
        Assert.Equal(expected, FormatRouter.Route(Zip("noext", "[Content_Types].xml", entry), "", No).Format);

    [Fact]
    public void Zip_without_content_types_falls_back_to_extension() =>
        Assert.Equal(DocFormat.Pptx, FormatRouter.Route(Zip("a.pptx", "word/document.xml"), "", No).Format);

    [Fact]
    public void Corrupt_zip_falls_back_to_extension()
    {
        var r = FormatRouter.Route(Write("a.docx", "PK\u0003\u0004 not really a zip"), "", No);
        Assert.Equal(DocFormat.Docx, r.Format);
    }

    [Fact]
    public void Header_is_cpp_in_cpp_project()
    {
        var h = Write("a.h", "int x;\n");
        Assert.Equal(DocFormat.Cpp, FormatRouter.Route(h, "", No with { CppSources = true }).Format);
        Assert.Equal(DocFormat.C, FormatRouter.Route(h, "", No).Format);
    }

    [Fact]
    public void Js_stays_javascript_in_ts_project() =>
        Assert.Equal(DocFormat.JavaScript, FormatRouter.Route(Write("a.js", "let x = 1;"), "", No with { TsConfig = true }).Format);

    [Fact]
    public void Extensionless_python_script() =>
        Assert.Equal(DocFormat.Python, FormatRouter.Route(Write("script", "#!/usr/bin/env python3\n"), "", No).Format);

    [Fact]
    public void Mov_brand()
    {
        var r = FormatRouter.Route(Write("a.mp4", Convert.FromHexString("00000014667479707174202000000000")), "", No);
        Assert.Equal(DocFormat.Mov, r.Format);
        Assert.Contains("내용", r.Reason);
    }

    [Fact]
    public void Generic_mp4_brand_keeps_m4a_extension() =>
        Assert.Equal(DocFormat.M4a, FormatRouter.Route(Write("a.m4a", Convert.FromHexString("0000001C667479706D703432")), "", No).Format);

    [Theory]
    [InlineData("a.txt", DocFormat.Txt)]
    [InlineData("a.json", DocFormat.Json)]
    [InlineData("a.cs", DocFormat.CSharp)]
    public void Utf16_text_routes_by_extension(string name, DocFormat expected)
    {
        var r = FormatRouter.Route(Write(name, Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("{\"a\": 1}")).ToArray()), "", No);
        Assert.Equal(expected, r.Format);
        Assert.Contains("확장자", r.Reason);
    }

    [Fact]
    public void Heic_photo_is_not_mp4()
    {
        var r = FormatRouter.Route(Write("a.heic", Convert.FromHexString("00000018667479706865696300000000")), "", No);
        Assert.NotEqual(DocFormat.Mp4, r.Format);
        Assert.Equal(DocFormat.Unknown, r.Format);
    }

    [Fact]
    public void Extension_wins_over_text_guess() =>
        Assert.Equal(DocFormat.Python, FormatRouter.Route(Write("a.py", "{\"a\": 1}"), "", No).Format);

    [Theory]
    [InlineData("a.pages")]
    [InlineData("a.key")]
    [InlineData("a.numbers")]
    [InlineData("a.gdoc")]
    [InlineData("a.gsheet")]
    [InlineData("a.gslides")]
    public void Unsupported_platform_formats_are_unknown(string name)
    {
        var r = FormatRouter.Route(Write(name, "{\"url\": \"https://docs.google.com/x\"}"), "", No);
        Assert.Equal(DocFormat.Unknown, r.Format);
        Assert.Contains("Apple/Google", r.Reason);
    }

    [Fact]
    public void Missing_file_uses_extension()
    {
        var r = FormatRouter.Route(Path.Combine(_dir, "nope.py"), "", No);
        Assert.Equal(DocFormat.Python, r.Format);
        Assert.Contains("확장자", r.Reason);
    }

    [Theory]
    [InlineData("A.DOCX", DocFormat.Docx)]
    [InlineData(@"C:\x\b.tsx", DocFormat.TypeScript)]
    [InlineData("c.hpp", DocFormat.Cpp)]
    [InlineData("d.cs", DocFormat.CSharp)]
    [InlineData("e.rs", DocFormat.Rust)]
    [InlineData("f.markdown", DocFormat.Markdown)]
    [InlineData("g.jpg", DocFormat.Jpeg)]
    [InlineData("h.pages", DocFormat.Unknown)]
    [InlineData("noext", DocFormat.Unknown)]
    public void Extension(string path, DocFormat expected) => Assert.Equal(expected, FormatRouter.FromExtension(path));

    [Fact]
    public void Mime()
    {
        Assert.Equal("image/png", FormatRouter.Route(Write("a.png", Convert.FromHexString("89504E470D0A1A0A")), "", No).Mime);
        Assert.Equal("application/octet-stream", FormatRouter.MimeOf("a.qlnosuchext"));
        Assert.False(string.IsNullOrEmpty(FormatRouter.MimeOf("a.pdf")));
    }

    [Fact]
    public void Display_names()
    {
        Assert.Equal("Microsoft Word", FormatRouter.DisplayName(DocFormat.Docx));
        Assert.Equal("Python", FormatRouter.DisplayName(DocFormat.Python));
        Assert.All(Enum.GetValues<DocFormat>(), f => Assert.False(string.IsNullOrEmpty(FormatRouter.DisplayName(f))));
    }

    [Theory]
    [InlineData("이 스크립트 실행해봐", DocPurpose.Run)]
    [InlineData("보고서에 사진 넣어줘", DocPurpose.Write | DocPurpose.Media)]
    [InlineData("이 문서 요약해줘", DocPurpose.Read)]
    [InlineData("Build and TEST it", DocPurpose.Run)]
    [InlineData("이거", DocPurpose.Read | DocPurpose.Write)]
    public void Purpose(string text, DocPurpose expected) => Assert.Equal(expected, FormatRouter.PurposeOf(text));

    [Fact]
    public void Route_carries_purpose() =>
        Assert.Equal(DocPurpose.Run, FormatRouter.Route(Write("a.py", "print(1)"), "테스트 돌려줘", No).Purpose);

    [Fact]
    public void Project_hints_walk_up_three_levels_and_stop()
    {
        Write("package.json", "{}");                 // 4 levels above the start: out of reach
        Write(@"r\Cargo.toml", "");
        Write(@"r\p\tsconfig.json", "{}");
        Write(@"r\p\a.cpp", "");
        var start = Path.Combine(_dir, "r", "p", "s", "d");
        Directory.CreateDirectory(start);

        Assert.Equal(new ProjectHints(true, false, true, true, false, false), ProjectHints.Scan(start, null));
        Assert.Equal(new ProjectHints(true, false, true, false, false, false), ProjectHints.Scan(start, Path.Combine(_dir, "r", "p")));
    }

    [Fact]
    public void Project_hints_markers()
    {
        Write(@"m\pyproject.toml", "");
        Write(@"m\x.csproj", "");
        Assert.Equal(new ProjectHints(false, true, false, false, true, false), ProjectHints.Scan(Path.Combine(_dir, "m"), Path.Combine(_dir, "m")));
        Assert.Equal(No, ProjectHints.Scan(Path.Combine(_dir, "missing"), _dir));
    }
}
