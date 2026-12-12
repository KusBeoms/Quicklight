using System.Text.Json.Nodes;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Quicklight.Core.Ai;
using static Quicklight.Core.Docs.Formats.FormatKit;

namespace Quicklight.Core.Docs.Formats;

/// <summary>PDF page operations: info, merge, split, rotate, delete pages. Reading the text is read_file's job. Encrypted files are refused.</summary>
public sealed class PdfTools : IFormatTools
{
    const int MaxBytes = 100 * 1024 * 1024, MaxFiles = 20, MaxParts = 50;

    const string EditPathDesc = "File path relative to the edit-mode folder";
    const string PagesDesc = "Page numbers from 1, e.g. 1-3,5";

    static readonly AgentTool[] All =
    [
        new("pdf_info", "Page count and page sizes of a PDF. (Read its text with read_file.)",
            Schema(new() { ["path"] = Prop("string", "File path (relative to the edit-mode folder; absolute outside edit mode)") }, "path"), ToolRisk.Read),
        new("pdf_merge", "Joins PDF files, in the given order, into a new PDF. Never overwrites. Works in the edit-mode folder.",
            Schema(new()
            {
                ["paths"] = new JsonObject { ["type"] = "array", ["description"] = "PDF files to join", ["items"] = new JsonObject { ["type"] = "string" } },
                ["output"] = Prop("string", "New file path relative to the edit-mode folder"),
            }, "paths", "output"), ToolRisk.Write),
        new("pdf_split", "Makes one new PDF per comma-separated part of ranges, named <output_prefix>-1.pdf, -2.pdf, …. Never overwrites. Works in the edit-mode folder.",
            Schema(new() { ["path"] = Prop("string", EditPathDesc), ["ranges"] = Prop("string", PagesDesc), ["output_prefix"] = Prop("string", "Path and name start of the new files") }, "path", "ranges", "output_prefix"), ToolRisk.Write),
        new("pdf_rotate", "Turns pages of a PDF clockwise by 90, 180 or 270 degrees. Works on the edit-mode copy.",
            Schema(new() { ["path"] = Prop("string", EditPathDesc), ["pages"] = Prop("string", PagesDesc), ["degrees"] = Prop("integer", "90, 180 or 270") }, "path", "pages", "degrees"), ToolRisk.Write),
        new("pdf_delete_pages", "Removes pages from a PDF. Works on the edit-mode copy.",
            Schema(new() { ["path"] = Prop("string", EditPathDesc), ["pages"] = Prop("string", PagesDesc) }, "path", "pages"), ToolRisk.Irreversible),
    ];

    public IReadOnlyList<DocFormat> Formats { get; } = [DocFormat.Pdf];

    public IReadOnlyList<AgentTool> Tools => All;

    public string Describe(string name, JsonObject args)
    {
        string S(string key) => AgentDesktopTools.Clean(Opt(args, key) ?? "", 60);
        return name switch
        {
            "pdf_info" => "PDF 정보: " + S("path"),
            "pdf_merge" => "PDF 합치기 → " + S("output"),
            "pdf_split" => $"PDF 나누기: {S("path")} {S("ranges")}",
            "pdf_rotate" => $"PDF 쪽 회전: {S("path")} {S("pages")}쪽",
            "pdf_delete_pages" => $"PDF 쪽 삭제: {S("path")} {S("pages")}쪽",
            _ => name,
        };
    }

    public Task<string> CallAsync(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct) => Task.FromResult(Guard(() => name switch
    {
        "pdf_info" => Info(args, ws),
        "pdf_merge" => Merge(args, ws),
        "pdf_split" => Split(args, ws),
        "pdf_rotate" => Rotate(args, ws),
        "pdf_delete_pages" => Delete(args, ws),
        _ => "알 수 없는 도구: " + name,
    }));

    static PdfDocument Open(string physical, PdfDocumentOpenMode mode)
    {
        var file = Path.GetFileName(physical);
        if (new FileInfo(physical).Length > MaxBytes) throw new InvalidDataException($"파일이 너무 커서 다룰 수 없습니다: {file}");
        try { return PdfReader.Open(new MemoryStream(File.ReadAllBytes(physical)), mode); }
        catch (Exception ex) when (ex is not (OutOfMemoryException or IOException or UnauthorizedAccessException)) // a third-party parser throws all kinds
        {
            throw new InvalidDataException($"PDF 를 열 수 없습니다 (암호가 걸렸거나 깨진 파일): {file}");
        }
    }

    static byte[] Bytes(PdfDocument doc)
    {
        var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    /// <summary>"1-3,5" as lists of page indexes (from 0), one list per part.</summary>
    static List<List<int>> Ranges(string text, int count)
    {
        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is 0 or > MaxParts) throw new ArgumentException($"쪽 범위는 1개에서 {MaxParts}개까지입니다 (예: 1-3,5).");
        return parts.Select(part =>
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || !int.TryParse(ends[0], out var from) || !int.TryParse(ends[^1], out var to) || from < 1 || to < from || to > count)
                throw new ArgumentException($"잘못된 쪽 범위: {AgentDesktopTools.Clean(part, 40)} (전체 {count}쪽)");
            return Enumerable.Range(from - 1, to - from + 1).ToList();
        }).ToList();
    }

    static string NewFile(EditWorkspace ws, string path)
    {
        var rel = ws.Resolve(path);
        if (!rel.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("파일 이름은 .pdf 로 끝나야 합니다.");
        return ws.Exists(rel) ? throw new ArgumentException("이미 있는 파일입니다: " + rel) : rel;
    }

    static string Info(JsonObject args, EditWorkspace? ws)
    {
        using var doc = Open(Locate(ws, Str(args, "path")).Physical, PdfDocumentOpenMode.Import);
        var sizes = Enumerable.Range(0, doc.PageCount)
            .GroupBy(i => $"{doc.Pages[i].Width.Millimeter:0}×{doc.Pages[i].Height.Millimeter:0}mm")
            .Select(g => $"{g.Key} {g.Count()}쪽");
        return $"{doc.PageCount}쪽 ({string.Join(", ", sizes.Take(10))})";
    }

    static string Merge(JsonObject args, EditWorkspace? ws)
    {
        if (ws is null) throw new InvalidOperationException(NoWorkspace);
        var paths = (args["paths"] as JsonArray)?.Select(p => p is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).ToList();
        if (paths is null || paths.Count is < 2 or > MaxFiles || paths.Contains(null)) throw new ArgumentException($"'paths'에 PDF 2개에서 {MaxFiles}개를 주세요.");
        var rel = NewFile(ws, Str(args, "output"));
        using var output = new PdfDocument();
        foreach (var path in paths)
        {
            using var input = Open(Locate(ws, path).Physical, PdfDocumentOpenMode.Import);
            foreach (var page in input.Pages) output.AddPage(page);
        }
        int pages = output.PageCount;
        var bytes = Bytes(output);
        WriteAtomic(ws.PathToWrite(rel), bytes);
        return $"{rel} 에 {pages}쪽으로 합쳤습니다.";
    }

    static string Split(JsonObject args, EditWorkspace? ws)
    {
        if (ws is null) throw new InvalidOperationException(NoWorkspace);
        var prefix = Str(args, "output_prefix");
        using var input = Open(Locate(ws, Str(args, "path")).Physical, PdfDocumentOpenMode.Import);
        var parts = Ranges(Str(args, "ranges"), input.PageCount);
        // every name is checked before the first file is written
        var names = parts.Select((_, i) => NewFile(ws, $"{prefix}-{i + 1}.pdf")).ToList();
        for (int i = 0; i < parts.Count; i++)
        {
            using var output = new PdfDocument();
            foreach (var p in parts[i]) output.AddPage(input.Pages[p]);
            var bytes = Bytes(output);
            WriteAtomic(ws.PathToWrite(names[i]), bytes);
        }
        return "만든 파일: " + string.Join(", ", names);
    }

    static string Change(EditWorkspace? ws, JsonObject args, Func<PdfDocument, List<int>, string> change)
    {
        if (ws is null) throw new InvalidOperationException(NoWorkspace);
        var rel = ws.Resolve(Str(args, "path"));
        using var doc = Open(Locate(ws, rel).Physical, PdfDocumentOpenMode.Modify);
        var pages = Ranges(Str(args, "pages"), doc.PageCount).SelectMany(p => p).Distinct().Order().ToList();
        var message = change(doc, pages);
        var bytes = Bytes(doc);
        WriteAtomic(ws.PathToWrite(rel), bytes);
        return message;
    }

    static string Rotate(JsonObject args, EditWorkspace? ws)
    {
        var degrees = RequiredInt(args, "degrees");
        if (degrees is not (90 or 180 or 270)) throw new ArgumentException("degrees 는 90, 180, 270 중 하나입니다.");
        return Change(ws, args, (doc, pages) =>
        {
            foreach (var p in pages) doc.Pages[p].Rotate = (doc.Pages[p].Rotate + degrees) % 360;
            return $"{pages.Count}쪽을 {degrees}도 돌렸습니다.";
        });
    }

    static string Delete(JsonObject args, EditWorkspace? ws) => Change(ws, args, (doc, pages) =>
    {
        if (pages.Count == doc.PageCount) throw new ArgumentException("모든 쪽은 지울 수 없습니다.");
        for (int i = pages.Count - 1; i >= 0; i--) doc.Pages.RemoveAt(pages[i]);
        return $"{pages.Count}쪽을 지웠습니다. 남은 {doc.PageCount}쪽.";
    });
}
