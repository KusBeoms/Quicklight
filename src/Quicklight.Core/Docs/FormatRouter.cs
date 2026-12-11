using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using Microsoft.Win32;

namespace Quicklight.Core.Docs;

public enum DocFormat { Unknown, Txt, Markdown, Docx, Json, Html, Css, JavaScript, Java, Python,
    TypeScript, C, Cpp, CSharp, Rust, Xlsx, Pdf, Png, Jpeg, Gif, Webp, Svg, Mp3, M4a, Mp4, Mov, Pptx }

[Flags] public enum DocPurpose { Read = 1, Write = 2, Run = 4, Media = 8 }

/// <summary>Project files near a document; they settle formats an extension leaves open (.h).</summary>
public sealed record ProjectHints(bool TsConfig, bool PythonProject, bool CppSources, bool Cargo, bool CsProject, bool PackageJson)
{
    /// <summary>Looks in <paramref name="folder"/> and up to 3 folders above it, never above <paramref name="stopAt"/>. Reads names only.</summary>
    public static ProjectHints Scan(string folder, string? stopAt)
    {
        bool ts = false, py = false, cpp = false, cargo = false, cs = false, pkg = false;
        var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var stop = stopAt == null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(stopAt));
        for (int level = 0; ; level++)
        {
            ts |= Has(dir, "tsconfig.json");
            py |= Has(dir, "pyproject.toml") || Has(dir, "setup.py") || Has(dir, "setup.cfg") || Has(dir, "requirements.txt") || Has(dir, "Pipfile");
            cpp |= Has(dir, "*.cpp") || Has(dir, "*.cc") || Has(dir, "*.cxx") || Has(dir, "*.hpp");
            cargo |= Has(dir, "Cargo.toml");
            cs |= Has(dir, "*.csproj") || Has(dir, "*.sln");
            pkg |= Has(dir, "package.json");
            var up = Path.GetDirectoryName(dir);
            if (level == 3 || up == null || stop != null && !SafePaths.Under(up, stop)) break;
            dir = up;
        }
        return new(ts, py, cpp, cargo, cs, pkg);
    }

    static bool Has(string dir, string pattern)
    {
        try { return Directory.EnumerateFiles(dir, pattern).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
}

public sealed record DocRoute(DocFormat Format, string Mime, DocPurpose Purpose, string Reason);

/// <summary>Decides which format (and so which tool) a file is before the model sees it.</summary>
public static class FormatRouter
{
    const int HeadSize = 4096;

    static readonly Dictionary<string, DocFormat> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".txt"] = DocFormat.Txt, [".log"] = DocFormat.Txt, [".md"] = DocFormat.Markdown, [".markdown"] = DocFormat.Markdown,
        [".docx"] = DocFormat.Docx, [".xlsx"] = DocFormat.Xlsx, [".pptx"] = DocFormat.Pptx, [".pdf"] = DocFormat.Pdf,
        [".json"] = DocFormat.Json, [".html"] = DocFormat.Html, [".htm"] = DocFormat.Html, [".css"] = DocFormat.Css,
        [".js"] = DocFormat.JavaScript, [".mjs"] = DocFormat.JavaScript, [".cjs"] = DocFormat.JavaScript,
        [".ts"] = DocFormat.TypeScript, [".tsx"] = DocFormat.TypeScript, [".java"] = DocFormat.Java, [".py"] = DocFormat.Python,
        [".c"] = DocFormat.C, [".h"] = DocFormat.C, [".cpp"] = DocFormat.Cpp, [".cc"] = DocFormat.Cpp, [".cxx"] = DocFormat.Cpp,
        [".hpp"] = DocFormat.Cpp, [".hh"] = DocFormat.Cpp, [".hxx"] = DocFormat.Cpp, [".cs"] = DocFormat.CSharp, [".rs"] = DocFormat.Rust,
        [".png"] = DocFormat.Png, [".jpg"] = DocFormat.Jpeg, [".jpeg"] = DocFormat.Jpeg, [".gif"] = DocFormat.Gif,
        [".webp"] = DocFormat.Webp, [".svg"] = DocFormat.Svg, [".mp3"] = DocFormat.Mp3, [".m4a"] = DocFormat.M4a,
        [".mp4"] = DocFormat.Mp4, [".m4v"] = DocFormat.Mp4, [".mov"] = DocFormat.Mov,
    };

    static readonly HashSet<string> Platform = new(StringComparer.OrdinalIgnoreCase) { ".pages", ".numbers", ".key", ".gdoc", ".gsheet", ".gslides" };

    static readonly Dictionary<DocFormat, (string Mime, string Name)> Info = new()
    {
        [DocFormat.Unknown] = ("application/octet-stream", "알 수 없는 형식"),
        [DocFormat.Txt] = ("text/plain", "텍스트"),
        [DocFormat.Markdown] = ("text/markdown", "Markdown"),
        [DocFormat.Docx] = ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "Microsoft Word"),
        [DocFormat.Xlsx] = ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Microsoft Excel"),
        [DocFormat.Pptx] = ("application/vnd.openxmlformats-officedocument.presentationml.presentation", "Microsoft PowerPoint"),
        [DocFormat.Pdf] = ("application/pdf", "PDF"),
        [DocFormat.Json] = ("application/json", "JSON"),
        [DocFormat.Html] = ("text/html", "HTML"),
        [DocFormat.Css] = ("text/css", "CSS"),
        [DocFormat.JavaScript] = ("text/javascript", "JavaScript"),
        [DocFormat.TypeScript] = ("application/typescript", "TypeScript"),
        [DocFormat.Java] = ("text/x-java-source", "Java"),
        [DocFormat.Python] = ("text/x-python", "Python"),
        [DocFormat.C] = ("text/x-c", "C"),
        [DocFormat.Cpp] = ("text/x-c++", "C++"),
        [DocFormat.CSharp] = ("text/x-csharp", "C#"),
        [DocFormat.Rust] = ("text/x-rust", "Rust"),
        [DocFormat.Png] = ("image/png", "PNG 이미지"),
        [DocFormat.Jpeg] = ("image/jpeg", "JPEG 이미지"),
        [DocFormat.Gif] = ("image/gif", "GIF 이미지"),
        [DocFormat.Webp] = ("image/webp", "WebP 이미지"),
        [DocFormat.Svg] = ("image/svg+xml", "SVG 이미지"),
        [DocFormat.Mp3] = ("audio/mpeg", "MP3 오디오"),
        [DocFormat.M4a] = ("audio/mp4", "M4A 오디오"),
        [DocFormat.Mp4] = ("video/mp4", "MP4 동영상"),
        [DocFormat.Mov] = ("video/quicktime", "QuickTime 동영상"),
    };

    static readonly (DocPurpose Purpose, string[] Words)[] PurposeWords =
    [
        (DocPurpose.Run, ["실행", "돌려", "테스트", "빌드", "컴파일", "run", "build", "test"]),
        (DocPurpose.Media, ["이미지", "사진", "그림", "영상", "동영상", "소리", "음악", "크기", "변환", "캡션", "image", "resize", "convert"]),
        (DocPurpose.Write, ["써", "작성", "고쳐", "수정", "바꿔", "추가", "넣어", "지워", "만들어", "write", "edit", "add"]),
        (DocPurpose.Read, ["읽어", "요약", "보여", "찾아", "read", "summarize"]),
    ];

    /// <summary>The format the first bytes show: binary signatures, then (for text) shebang, JSON, SVG, HTML, plain UTF-8. Unknown for ZIP; <see cref="Route"/> opens those.</summary>
    public static DocFormat Sniff(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith("%PDF"u8)) return DocFormat.Pdf;
        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return DocFormat.Png;
        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return DocFormat.Jpeg;
        if (head.StartsWith("GIF8"u8)) return DocFormat.Gif;
        if (head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8)) return DocFormat.Webp;
        // MPEG audio frame sync: 11 set bits and layer III only (FF FB/F3/E3); FF FE is a UTF-16 LE BOM, ADTS AAC has layer 00.
        if (head.StartsWith("ID3"u8) || head.Length >= 2 && head[0] == 0xFF && (head[1] & 0xE0) == 0xE0 && (head[1] & 0x06) == 0x02) return DocFormat.Mp3;
        if (head.Length >= 12 && head[4..8].SequenceEqual("ftyp"u8))
        {
            var brand = Encoding.ASCII.GetString(head[8..12]);
            if (brand is "M4A ") return DocFormat.M4a;
            if (brand is "qt  ") return DocFormat.Mov;
            // HEIC/AVIF photos are ISO BMFF too: not a certain signature, the extension decides.
            if (brand is "heic" or "heix" or "mif1" or "msf1" or "avif" or "avis") return DocFormat.Unknown;
            return DocFormat.Mp4;
        }
        if (head.StartsWith("PK\u0003\u0004"u8)) return DocFormat.Unknown;
        return SniffText(head.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? head[3..] : head);
    }

    static DocFormat SniffText(ReadOnlySpan<byte> head)
    {
        if (head.IsEmpty || head.Contains((byte)0)) return DocFormat.Unknown;
        // isFinalBlock: false lets the 4KB cut end inside a character.
        if (Utf8.ToUtf16(head, new char[head.Length], out _, out _, replaceInvalidSequences: false, isFinalBlock: false) == System.Buffers.OperationStatus.InvalidData) return DocFormat.Unknown;
        var text = Encoding.UTF8.GetString(head).TrimStart();
        if (text.StartsWith("#!"))
        {
            var line = text.Split('\n')[0];
            if (line.Contains("python")) return DocFormat.Python;
            if (line.Contains("node")) return DocFormat.JavaScript;
        }
        if (text.StartsWith('{') || text.StartsWith('[')) if (ReadsAsJson(head)) return DocFormat.Json;
        if (text.StartsWith('<') && text.Contains("<svg", StringComparison.OrdinalIgnoreCase)
            && !text.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("<html", StringComparison.OrdinalIgnoreCase)) return DocFormat.Svg;
        if (text.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) || text.StartsWith("<html", StringComparison.OrdinalIgnoreCase)) return DocFormat.Html;
        return DocFormat.Txt;
    }

    /// <summary>Every token in the head is valid JSON (the head may stop mid-document).</summary>
    static bool ReadsAsJson(ReadOnlySpan<byte> head)
    {
        var reader = new Utf8JsonReader(head, isFinalBlock: false, default);
        try { while (reader.Read()) { } return reader.TokenType != JsonTokenType.None; }
        catch (JsonException) { return false; }
    }

    public static DocFormat FromExtension(string path) => Extensions.GetValueOrDefault(Path.GetExtension(path), DocFormat.Unknown);

    /// <summary>HKCR\.ext "Content Type", otherwise the internal table.</summary>
    public static string MimeOf(string path)
    {
        var ext = Path.GetExtension(path);
        if (ext.Length > 1)
        {
            try
            {
                using var key = Registry.ClassesRoot.OpenSubKey(ext);
                if (key?.GetValue("Content Type") is string { Length: > 0 } mime) return mime;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return Info[FromExtension(path)].Mime;
    }

    /// <summary>Purposes whose words appear in <paramref name="userText"/>; Read|Write when none do.</summary>
    public static DocPurpose PurposeOf(string userText)
    {
        DocPurpose p = 0;
        foreach (var (purpose, words) in PurposeWords)
            if (words.Any(w => userText.Contains(w, StringComparison.OrdinalIgnoreCase))) p |= purpose;
        return p == 0 ? DocPurpose.Read | DocPurpose.Write : p;
    }

    public static string DisplayName(DocFormat f) => Info[f].Name;

    /// <summary>Content signature, then extension, then a text guess; never throws for a missing or broken file.</summary>
    public static DocRoute Route(string path, string userText, ProjectHints hints)
    {
        var purpose = PurposeOf(userText);
        var extension = Path.GetExtension(path);
        if (Platform.Contains(extension))
            return new(DocFormat.Unknown, MimeOf(path), purpose, $"Apple/Google 형식({extension})이라 열 수 없습니다.");

        var byName = FromExtension(path);
        var head = ReadHead(path);
        DocFormat format;
        string reason;
        if (head == null)
            (format, reason) = (byName, "파일을 읽지 못해 확장자로 판단했습니다.");
        else
        {
            var content = head.AsSpan().StartsWith("PK\u0003\u0004"u8) ? FromZip(path) : Sniff(head);
            // A generic ISO brand (isom, mp42) is also what many .m4a/.mov files carry.
            if (content == DocFormat.Mp4 && byName is DocFormat.M4a or DocFormat.Mov) content = byName;
            if (IsSigned(content))
                (format, reason) = (content, byName == DocFormat.Unknown || byName == content
                    ? "내용 서명으로 판단했습니다."
                    : $"확장자는 {DisplayName(byName)}이지만 내용이 {DisplayName(content)}라 내용을 따랐습니다.");
            else if (byName != DocFormat.Unknown)
                (format, reason) = (byName, "확장자로 판단했습니다.");
            else
                (format, reason) = (content, content == DocFormat.Unknown ? "형식을 알 수 없습니다." : "확장자가 없어 내용으로 판단했습니다.");
        }
        if (format == DocFormat.C && extension.Equals(".h", StringComparison.OrdinalIgnoreCase) && hints.CppSources)
            (format, reason) = (DocFormat.Cpp, reason + " C++ 소스가 있는 프로젝트라 .h 를 C++ 로 봅니다.");
        return new(format, format == DocFormat.Unknown ? MimeOf(path) : Info[format].Mime, purpose, reason);
    }

    static bool IsSigned(DocFormat f) => f is DocFormat.Pdf or DocFormat.Png or DocFormat.Jpeg or DocFormat.Gif or DocFormat.Webp
        or DocFormat.Mp3 or DocFormat.M4a or DocFormat.Mp4 or DocFormat.Mov or DocFormat.Docx or DocFormat.Xlsx or DocFormat.Pptx;

    static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    static byte[]? ReadHead(string path)
    {
        try
        {
            using var fs = Open(path);
            var buf = new byte[HeadSize];
            return buf[..fs.ReadAtLeast(buf, HeadSize, throwOnEndOfStream: false)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>OOXML by entry names (word/, xl/, ppt/) once [Content_Types].xml is there; Unknown for any other or broken ZIP.</summary>
    static DocFormat FromZip(string path)
    {
        try
        {
            using var fs = Open(path);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            if (zip.GetEntry("[Content_Types].xml") == null) return DocFormat.Unknown;
            foreach (var e in zip.Entries)
            {
                if (e.FullName.StartsWith("word/", StringComparison.Ordinal)) return DocFormat.Docx;
                if (e.FullName.StartsWith("xl/", StringComparison.Ordinal)) return DocFormat.Xlsx;
                if (e.FullName.StartsWith("ppt/", StringComparison.Ordinal)) return DocFormat.Pptx;
            }
            return DocFormat.Unknown;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return DocFormat.Unknown; }
    }
}
