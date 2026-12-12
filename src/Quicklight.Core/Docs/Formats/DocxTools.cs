using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Quicklight.Core.Ai;
using static Quicklight.Core.Docs.Formats.FormatKit;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Quicklight.Core.Docs.Formats;

/// <summary>
/// Word (.docx): read and outline, insert paragraphs and tables, replace text across runs, delete, set a style, make a new document.
/// Blocks are the body-level paragraphs and tables, numbered 1..N in order (a table takes one number); every address in a tool
/// is such a number, the same ones docx_read and docx_outline print. Headers, footers, notes and text boxes are not addressed.
/// An edit is made on a copy of the file in memory and written (atomically) only when it succeeded.
/// </summary>
public sealed partial class DocxTools : IFormatTools
{
    const int MaxBytes = 50 * 1024 * 1024, MaxUnpacked = 300 * 1024 * 1024;
    const int MaxTableRows = 500, MaxTableColumns = 50, MaxNewParagraphs = 200, MaxListedStyles = 60;
    const int ReadChars = 4000, LineChars = 800, PreviewChars = 1500, MaxOutline = 300;

    const string Numbering = "Blocks are numbered 1..N in document order: every top-level paragraph and every table (shown as [표 n: rows×cols]) takes one number, the same numbers docx_read and docx_outline print. Numbers shift after every insert or delete: read again.";
    const string PathDesc = "File path (relative to the edit-mode folder; absolute outside edit mode)";
    const string EditPathDesc = "File path relative to the edit-mode folder";

    static readonly AgentTool[] All =
    [
        new("docx_outline", "Lists the headings (styles Heading1..Heading9) of a Word document with their level and block number. " + Numbering,
            Schema(new() { ["path"] = Prop("string", PathDesc) }, "path"), ToolRisk.Read),
        new("docx_read", "Reads a Word document: block number, style and text of each paragraph, a tab shows as \\t and a line break as \\n, tables as [표 n: rows×cols]. About 100 blocks or 4000 characters at a time. " + Numbering,
            Schema(new() { ["path"] = Prop("string", PathDesc), ["from"] = Prop("integer", "First block number (default 1)"), ["count"] = Prop("integer", "How many blocks (default 100)") }, "path"), ToolRisk.Read),
        new("docx_insert_paragraph", "Inserts a paragraph after block number after (0: at the top) of a Word document. A text with line breaks becomes one paragraph per line. style is a style id or name of the document, e.g. Heading1 or 'Heading 1', Normal, ListBullet (default Normal); an unknown style returns the styles the document has. " + Numbering + " Works on the edit-mode copy.",
            Schema(new() { ["path"] = Prop("string", EditPathDesc), ["after"] = Prop("integer", "Block number to insert after; 0 for the top"), ["text"] = Prop("string", "Paragraph text"), ["style"] = Prop("string", "Paragraph style id or name") }, "path", "after", "text"), ToolRisk.Write),
        new("docx_replace_text", "Replaces text in the body of a Word document (tables included, headers and footers not) and says how many places changed. Finds the text even when it is split over several runs of different formatting; the replacement keeps the formatting of the run the text starts in. Exact, case-sensitive; a match cannot cross a tab, line break, field or picture (such matches are skipped and reported: search the text on one side), and find cannot contain \\t or \\n; the replacement cannot contain a line break. Works on the edit-mode copy.",
            Schema(new() { ["path"] = Prop("string", EditPathDesc), ["find"] = Prop("string", "Text to find (within one paragraph)"), ["replace"] = Prop("string", "Replacement (empty deletes)"), ["count"] = Prop("integer", "Replace only the first N (default all)") }, "path", "find", "replace"), ToolRisk.Write),
        new("docx_delete_paragraphs", "Deletes the blocks from..to (inclusive; paragraphs and tables) of a Word document. " + Numbering + " Works on the edit-mode copy.",
            Schema(new() { ["path"] = Prop("string", EditPathDesc), ["from"] = Prop("integer", "First block number"), ["to"] = Prop("integer", "Last block number") }, "path", "from", "to"), ToolRisk.Write),
        new("docx_insert_table", "Inserts a table after block number after (0: at the top) of a Word document. rows is an array of rows, each an array of strings; header (default true) makes the first row a bold header row. A newline in a cell makes a second paragraph in it. " + Numbering + " Works on the edit-mode copy.",
            Schema(new()
            {
                ["path"] = Prop("string", EditPathDesc), ["after"] = Prop("integer", "Block number to insert after; 0 for the top"),
                ["rows"] = new JsonObject { ["type"] = "array", ["description"] = "Rows of cell texts", ["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } } },
                ["header"] = Prop("boolean", "First row is a header (default true)"),
            }, "path", "after", "rows"), ToolRisk.Write),
        new("docx_set_style", "Gives paragraph number paragraph (a block number, not a table) of a Word document the style, an id or name such as Heading1, 'Heading 1', Normal, ListBullet; an unknown style returns the styles the document has. " + Numbering + " Works on the edit-mode copy.",
            Schema(new() { ["path"] = Prop("string", EditPathDesc), ["paragraph"] = Prop("integer", "Block number of the paragraph"), ["style"] = Prop("string", "Style id or name") }, "path", "paragraph", "style"), ToolRisk.Write),
        new("docx_new", "Creates a new empty Word document (A4, default styles Normal, Heading1..Heading9, Title, ListBullet, ListNumber) with an optional title paragraph, then use docx_insert_paragraph with after 0 to fill it. Never overwrites an existing file. Works in the edit-mode folder.",
            Schema(new() { ["path"] = Prop("string", "New file path relative to the edit-mode folder, ending in .docx"), ["title"] = Prop("string", "Title paragraph (style Title)") }, "path"), ToolRisk.Write),
    ];

    public IReadOnlyList<DocFormat> Formats { get; } = [DocFormat.Docx];

    public IReadOnlyList<AgentTool> Tools => All;

    public string Describe(string name, JsonObject args)
    {
        string S(string key) => AgentDesktopTools.Clean(Opt(args, key) ?? "", 60);
        return name switch
        {
            "docx_outline" => "Word 제목 보기: " + S("path"),
            "docx_read" => "Word 읽기: " + S("path"),
            "docx_insert_paragraph" => $"Word 문단 넣기: {S("path")} {Int(args, "after")}번 뒤",
            "docx_replace_text" => $"Word 찾아 바꾸기: {S("path")} · '{S("find")}' → '{S("replace")}'",
            "docx_delete_paragraphs" => $"Word 문단 지우기: {S("path")} {Int(args, "from")}~{Int(args, "to")}번",
            "docx_insert_table" => $"Word 표 넣기: {S("path")} {Int(args, "after")}번 뒤",
            "docx_set_style" => $"Word 스타일 바꾸기: {S("path")} {Int(args, "paragraph")}번 · {S("style")}",
            "docx_new" => "Word 새 문서 만들기: " + S("path"),
            _ => name,
        };
    }

    public Task<string> CallAsync(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct) => Task.FromResult(Guard(() => name switch
    {
        "docx_outline" => Outline(args, ws),
        "docx_read" => Read(args, ws),
        "docx_insert_paragraph" => InsertParagraph(args, ws),
        "docx_replace_text" => ReplaceText(args, ws),
        "docx_delete_paragraphs" => DeleteParagraphs(args, ws),
        "docx_insert_table" => InsertTable(args, ws),
        "docx_set_style" => SetStyle(args, ws),
        "docx_new" => New(args, ws),
        _ => "알 수 없는 도구: " + name,
    }));

    // ---------- the document ----------

    /// <summary>A .docx held in memory: nothing on disk changes until the caller writes <see cref="Close"/>'s bytes.</summary>
    sealed class Doc : IDisposable
    {
        readonly MemoryStream _ms = new();
        WordprocessingDocument? _doc;

        public W.Body Body { get; private set; } = null!;
        public W.Styles? Styles { get; private set; }

        public static Doc Open(string physical, bool editable)
        {
            var name = Path.GetFileName(physical);
            var info = new FileInfo(physical);
            if (info.Length > MaxBytes) throw new InvalidDataException($"파일이 너무 커서 다룰 수 없습니다 ({info.Length / 1024 / 1024}MB, 최대 {MaxBytes / 1024 / 1024}MB): {name}");
            var d = new Doc();
            try
            {
                using (var fs = new FileStream(physical, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) fs.CopyTo(d._ms);
                d._ms.Position = 0;
                long unpacked;
                try { using var zip = new ZipArchive(d._ms, ZipArchiveMode.Read, leaveOpen: true); unpacked = zip.Entries.Sum(e => e.Length); }
                catch (InvalidDataException) { throw Unreadable(name); }
                if (unpacked > MaxUnpacked) throw new InvalidDataException($"펼친 크기가 너무 커서 다룰 수 없습니다: {name}");
                d._ms.Position = 0;
                try
                {
                    d._doc = WordprocessingDocument.Open(d._ms, editable);
                    d.Body = d._doc.MainDocumentPart?.Document?.Body ?? throw new InvalidDataException();
                    d.Styles = d._doc.MainDocumentPart!.StyleDefinitionsPart?.Styles;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { throw Unreadable(name); }
                return d;
            }
            catch
            {
                d.Dispose();
                throw;
            }
        }

        static InvalidDataException Unreadable(string name) => new($"Word 문서(.docx)로 읽을 수 없습니다 (깨졌거나 Word 파일이 아님): {name}");

        /// <summary>The document as bytes, after the changes made to it.</summary>
        public byte[] Close()
        {
            try { _doc?.Dispose(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { throw new InvalidDataException("문서를 저장 형식으로 만들지 못했습니다: " + ex.Message); }
            _doc = null;
            return _ms.ToArray();
        }

        public void Dispose()
        {
            try { _doc?.Dispose(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            _doc = null;
            _ms.Dispose();
        }
    }

    /// <summary>Opens the file for a change, runs <paramref name="edit"/> on the copy in memory, and only then writes it into the edit-mode folder: a refused or failed edit leaves no overlay copy and no undo step.</summary>
    static string Edit(EditWorkspace? ws, string? path, Func<Doc, (bool Save, string Message)> edit)
    {
        if (ws is null) throw new InvalidOperationException(NoWorkspace);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("'path'가 필요합니다.");
        var rel = ws.Resolve(path);
        byte[] bytes;
        string message;
        using (var doc = Doc.Open(Locate(ws, rel).Physical, editable: true))
        {
            bool save;
            (save, message) = edit(doc);
            if (!save) return message;
            FixTail(doc.Body);
            bytes = doc.Close();
        }
        WriteAtomic(ws.PathToWrite(rel), bytes);
        return message;
    }

    // ---------- blocks and styles ----------

    static List<OpenXmlElement> Blocks(W.Body body) => [.. body.ChildElements.Where(e => e is W.Paragraph or W.Table)];

    /// <summary>Word wants a paragraph after a table at the end of the body.</summary>
    static void FixTail(W.Body body)
    {
        if (Blocks(body).LastOrDefault() is W.Table last) last.InsertAfterSelf(new W.Paragraph());
    }

    sealed record StyleInfo(string Id, string Name);

    static List<StyleInfo> ParagraphStyles(W.Styles? styles) => styles is null ? [] : [.. styles.Elements<W.Style>()
        .Where(s => (s.Type?.Value ?? W.StyleValues.Paragraph) == W.StyleValues.Paragraph && s.StyleId?.Value is { Length: > 0 })
        .Select(s => new StyleInfo(s.StyleId!.Value!, s.StyleName?.Val?.Value ?? ""))];

    static string Norm(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();

    /// <summary>The id of the style a user wrote as id or name (spaces and case ignored), or an error that lists what the document has.</summary>
    static string ResolveStyle(W.Styles? styles, string wanted)
    {
        var all = ParagraphStyles(styles);
        var key = Norm(wanted);
        var hit = all.FirstOrDefault(s => Norm(s.Id) == key) ?? all.FirstOrDefault(s => Norm(s.Name) == key);
        if (hit is not null) return hit.Id;
        var list = all.Count == 0 ? "(없음)" : string.Join(", ", all.Take(MaxListedStyles).Select(s => s.Name.Length == 0 || s.Name == s.Id ? s.Id : $"{s.Id} ({s.Name})"))
            + (all.Count > MaxListedStyles ? $" … 외 {all.Count - MaxListedStyles}개" : "");
        throw new ArgumentException($"알 수 없는 스타일 '{AgentDesktopTools.Clean(wanted, 60)}'. 문서에 있는 스타일: {list}");
    }

    static string StyleOf(W.Paragraph p) => p.ParagraphProperties?.ParagraphStyleId?.Val?.Value is { Length: > 0 } id ? id : "Normal";

    [GeneratedRegex(@"^heading\s*([1-9])$", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingName();

    /// <summary>1..9 for a Heading1..Heading9 paragraph (by style id, or by the style's name), else 0.</summary>
    static int HeadingLevel(W.Paragraph p, List<StyleInfo> styles)
    {
        var id = StyleOf(p);
        var m = HeadingName().Match(id);
        if (!m.Success && styles.FirstOrDefault(s => s.Id == id) is { } info) m = HeadingName().Match(info.Name);
        return m.Success ? m.Groups[1].Value[0] - '0' : 0;
    }

    // ---------- showing ----------

    /// <summary>A paragraph's text on one line: a tab shows as \t and a line break as \n.</summary>
    static string OneLine(string s) => s.Replace("\t", "\\t").Replace("\n", "\\n");

    static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + $"…(+{s.Length - max}자)";

    static (int Rows, int Cols) Size(W.Table t)
    {
        var rows = t.Elements<W.TableRow>().ToList();
        return (rows.Count, rows.Count == 0 ? 0 : rows.Max(r => r.Elements<W.TableCell>().Count()));
    }

    /// <summary>The blocks <paramref name="from"/>.. as lines "number [style] text", stopping before <paramref name="maxChars"/>; returns the last number shown.</summary>
    static (string Text, int Last) Render(List<OpenXmlElement> blocks, int from, int count, int maxChars)
    {
        int tableNo = blocks.Take(from - 1).Count(b => b is W.Table);
        var sb = new StringBuilder();
        int last = from - 1;
        for (int n = from; n <= Math.Min(blocks.Count, from + count - 1); n++)
        {
            string line;
            if (blocks[n - 1] is W.Table t)
            {
                var (r, c) = Size(t);
                var first = t.Elements<W.TableRow>().FirstOrDefault();
                var cells = first is null ? "" : " " + Shorten(string.Join(" | ", first.Elements<W.TableCell>().Select(x => x.InnerText)), 100);
                line = $"{n} [표 {++tableNo}: {r}×{c}]{cells}";
            }
            else
            {
                var p = (W.Paragraph)blocks[n - 1];
                var text = OneLine(OpenXmlText.TextOf(p));
                line = $"{n} [{StyleOf(p)}] {(text.Length == 0 ? "(빈 문단)" : Shorten(text, LineChars))}";
            }
            if (sb.Length > 0 && sb.Length + line.Length + 1 > maxChars) break;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
            last = n;
        }
        return (sb.ToString(), last);
    }

    // ---------- reading ----------

    static string Outline(JsonObject args, EditWorkspace? ws)
    {
        using var doc = Doc.Open(Locate(ws, Str(args, "path")).Physical, editable: false);
        var blocks = Blocks(doc.Body);
        var styles = ParagraphStyles(doc.Styles);
        var headings = new List<(int N, int Level, string Text)>();
        for (int i = 0; i < blocks.Count; i++)
            if (blocks[i] is W.Paragraph p && HeadingLevel(p, styles) is > 0 and var level)
                headings.Add((i + 1, level, OneLine(OpenXmlText.TextOf(p))));
        if (headings.Count == 0) return $"제목(Heading1~9 스타일)이 없습니다 (전체 {blocks.Count}개).";
        var sb = new StringBuilder($"제목 {headings.Count}개 (전체 {blocks.Count}개)\n");
        foreach (var h in headings.Take(MaxOutline)) sb.Append(h.N).Append("\tH").Append(h.Level).Append('\t').AppendLine(Shorten(h.Text, 200));
        if (headings.Count > MaxOutline) sb.AppendLine($"… 외 {headings.Count - MaxOutline}개");
        return sb.ToString().TrimEnd();
    }

    static string Read(JsonObject args, EditWorkspace? ws)
    {
        using var doc = Doc.Open(Locate(ws, Str(args, "path")).Physical, editable: false);
        var blocks = Blocks(doc.Body);
        if (blocks.Count == 0) return "빈 문서입니다 (문단 0개).";
        int from = Int(args, "from") ?? 1, count = Math.Clamp(Int(args, "count") ?? 100, 1, 500);
        if (from < 1 || from > blocks.Count) throw new ArgumentException($"from {from} 이 범위를 벗어났습니다: 1~{blocks.Count} 사이여야 합니다.");
        var (text, last) = Render(blocks, from, count, ReadChars);
        var head = $"전체 {blocks.Count}개 (문단과 표)\n";
        return head + text + (last < blocks.Count ? $"\n… {last}번까지 보였습니다. 이어 읽으려면 from={last + 1}" : "");
    }

    // ---------- changing ----------

    static string InsertParagraph(JsonObject args, EditWorkspace? ws)
    {
        int after = RequiredInt(args, "after");
        var lines = OpenXmlText.XmlSafe(Text(args, "text")).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (lines.Length > MaxNewParagraphs) throw new ArgumentException($"한 번에 {MaxNewParagraphs}개 문단까지 넣을 수 있습니다 (지금 {lines.Length}개).");
        var style = Opt(args, "style");
        return Edit(ws, Opt(args, "path"), d =>
        {
            var blocks = Blocks(d.Body);
            if (after < 0 || after > blocks.Count) throw new ArgumentException($"삽입 위치(문단 {after})가 범위를 벗어났습니다: 0~{blocks.Count} 사이여야 합니다.");
            var id = style is null ? null : ResolveStyle(d.Styles, style);
            var made = lines.Select(l => NewParagraph(l, id)).ToList();
            if (after == 0) for (int i = made.Count - 1; i >= 0; i--) d.Body.InsertAt(made[i], 0);
            else
            {
                OpenXmlElement prev = blocks[after - 1];
                foreach (var p in made) { prev.InsertAfterSelf(p); prev = p; }
            }
            var now = Blocks(d.Body);
            return (true, $"문단 {after} 뒤에 {made.Count}개를 넣었습니다 (이제 전체 {now.Count}개). 넣은 곳:\n{Render(now, after + 1, made.Count, PreviewChars).Text}");
        });
    }

    static W.Paragraph NewParagraph(string text, string? styleId)
    {
        var p = new W.Paragraph();
        if (styleId is not null) p.Append(new W.ParagraphProperties(new W.ParagraphStyleId { Val = styleId }));
        if (text.Length > 0) p.Append(new W.Run(new W.Text(text) { Space = SpaceProcessingModeValues.Preserve }));
        return p;
    }

    static string ReplaceText(JsonObject args, EditWorkspace? ws)
    {
        var find = Str(args, "find");
        var replace = OpenXmlText.XmlSafe(Text(args, "replace"));
        if (replace.Contains('\n') || replace.Contains('\r')) throw new ArgumentException("replace 에는 줄바꿈을 넣을 수 없습니다. 문단을 나누려면 docx_insert_paragraph 를 쓰세요.");
        var count = Int(args, "count");
        if (count is <= 0) throw new ArgumentException("count 는 1 이상이어야 합니다.");
        return Edit(ws, Opt(args, "path"), d =>
        {
            int left = count ?? int.MaxValue, done = 0, skipped = 0;
            // Text boxes hold paragraphs of their own (the paragraph that anchors one does not include them); the second copy of a box (mc:Fallback) is not touched.
            foreach (var p in d.Body.Descendants<W.Paragraph>().Where(p => !p.Ancestors<AlternateContentFallback>().Any()).ToList())
            {
                if (left <= 0) break;
                int n = OpenXmlText.Replace(p, find, replace, left, out var skip);
                done += n;
                left -= n;
                skipped += skip;
            }
            var note = skipped == 0 ? "" : $" 탭·줄바꿈·필드·그림 같은 것으로 끊긴 곳에 걸친 {skipped}곳은 건너뛰었습니다. 끊긴 곳 앞뒤의 글을 따로 찾아 바꾸세요.";
            if (done > 0) return (true, $"바꾼 개수: {done}{(note.Length == 0 ? "" : " (" + note.Trim() + ")")}");
            var hint = find.Contains('\t') || find.Contains('\n') || find.Contains('\r') ? " find 의 탭·줄바꿈은 글자로 찾을 수 없습니다. 그 앞이나 뒤의 글만 쓰세요." : "";
            return (false, $"바꾼 개수: 0 (찾지 못해 문서는 그대로입니다.{note}{hint})");
        });
    }

    static string DeleteParagraphs(JsonObject args, EditWorkspace? ws)
    {
        int from = RequiredInt(args, "from"), to = RequiredInt(args, "to");
        return Edit(ws, Opt(args, "path"), d =>
        {
            var blocks = Blocks(d.Body);
            if (from < 1 || to < from || to > blocks.Count) throw new ArgumentException($"지울 범위(from={from}, to={to})가 범위를 벗어났습니다: 1~{blocks.Count} 사이이고 from 이 to 보다 크지 않아야 합니다.");
            var doomed = blocks.Skip(from - 1).Take(to - from + 1).ToList();
            if (doomed.OfType<W.Paragraph>().FirstOrDefault(p => p.ParagraphProperties?.SectionProperties is not null) is { } section)
                throw new ArgumentException($"문단 {blocks.IndexOf(section) + 1} 에 구역 나누기가 있어 지울 수 없습니다.");
            foreach (var b in doomed) b.Remove();
            return (true, $"문단 {from}~{to} ({doomed.Count}개)를 지웠습니다 (이제 전체 {Blocks(d.Body).Count}개).");
        });
    }

    static string SetStyle(JsonObject args, EditWorkspace? ws)
    {
        int number = RequiredInt(args, "paragraph");
        var style = Str(args, "style");
        return Edit(ws, Opt(args, "path"), d =>
        {
            var blocks = Blocks(d.Body);
            if (number < 1 || number > blocks.Count) throw new ArgumentException($"문단 번호 {number} 이 범위를 벗어났습니다: 1~{blocks.Count} 사이여야 합니다.");
            if (blocks[number - 1] is not W.Paragraph p) throw new ArgumentException($"{number}번은 표입니다. 문단의 스타일만 바꿀 수 있습니다.");
            var id = ResolveStyle(d.Styles, style);
            if (p.ParagraphProperties is null) p.PrependChild(new W.ParagraphProperties());
            p.ParagraphProperties!.ParagraphStyleId = new W.ParagraphStyleId { Val = id };
            return (true, $"문단 {number} 의 스타일을 {id} 로 바꿨습니다:\n{Render(Blocks(d.Body), number, 1, PreviewChars).Text}");
        });
    }

    static string InsertTable(JsonObject args, EditWorkspace? ws)
    {
        int after = RequiredInt(args, "after");
        if (args["rows"] is not JsonArray { Count: > 0 } rows) throw new ArgumentException("'rows'(문자열 배열의 배열, 첫 줄이 머리)가 필요합니다.");
        if (rows.Count > MaxTableRows) throw new ArgumentException($"표는 {MaxTableRows}줄까지입니다.");
        var grid = rows.Select(r => r is JsonArray a ? a.Select(c => OpenXmlText.XmlSafe(c?.ToString() ?? "")).ToList() : throw new ArgumentException("rows 의 각 줄은 배열이어야 합니다.")).ToList();
        int cols = grid.Max(r => r.Count);
        if (cols == 0 || cols > MaxTableColumns) throw new ArgumentException($"표의 열은 1~{MaxTableColumns}개여야 합니다.");
        bool header = args["header"] is null || Bool(args, "header");
        return Edit(ws, Opt(args, "path"), d =>
        {
            var blocks = Blocks(d.Body);
            if (after < 0 || after > blocks.Count) throw new ArgumentException($"삽입 위치(문단 {after})가 범위를 벗어났습니다: 0~{blocks.Count} 사이여야 합니다.");
            var table = NewTable(grid, cols, header);
            if (after == 0) d.Body.InsertAt(table, 0); else blocks[after - 1].InsertAfterSelf(table);
            // two tables with nothing between them would merge into one in Word
            if (table.PreviousSibling() is W.Table) table.InsertBeforeSelf(new W.Paragraph());
            if (table.NextSibling() is W.Table) table.InsertAfterSelf(new W.Paragraph());
            var now = Blocks(d.Body);
            return (true, $"문단 {after} 뒤에 표를 넣었습니다 (이제 전체 {now.Count}개). 넣은 곳:\n{Render(now, now.IndexOf(table) + 1, 1, PreviewChars).Text}");
        });
    }

    static W.Table NewTable(List<List<string>> grid, int cols, bool header)
    {
        var width = Math.Max(300, 9000 / cols).ToString();
        var table = new W.Table(
            new W.TableProperties(new W.TableWidth { Width = "5000", Type = W.TableWidthUnitValues.Pct }, DocxTemplate.GridBorders()),
            new W.TableGrid(Enumerable.Range(0, cols).Select(_ => new W.GridColumn { Width = width })));
        for (int r = 0; r < grid.Count; r++)
        {
            bool head = header && r == 0;
            var row = new W.TableRow();
            if (head) row.Append(new W.TableRowProperties(new W.TableHeader()));
            for (int c = 0; c < cols; c++)
            {
                var text = c < grid[r].Count ? grid[r][c] : "";
                var cell = new W.TableCell(new W.TableCellProperties(new W.TableCellWidth { Width = width, Type = W.TableWidthUnitValues.Dxa }));
                foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                {
                    var p = NewParagraph(line, null);
                    if (head && line.Length > 0) p.GetFirstChild<W.Run>()!.PrependChild(new W.RunProperties(new W.Bold()));
                    cell.Append(p);
                }
                row.Append(cell);
            }
            table.Append(row);
        }
        return table;
    }

    static string New(JsonObject args, EditWorkspace? ws)
    {
        if (ws is null) throw new InvalidOperationException(NoWorkspace);
        var path = Str(args, "path");
        var rel = ws.Resolve(path);
        if (!rel.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException($"새 Word 문서의 이름은 .docx 로 끝나야 합니다: {path}");
        if (ws.Exists(rel)) throw new ArgumentException($"이미 있습니다: {path} (덮어쓰지 않습니다)");
        var title = Opt(args, "title");
        ws.Create(rel, DocxTemplate.Build(title)); // built in memory first: a failure leaves nothing behind
        return $"새 문서를 만들었습니다: {rel}" + (title is null ? " (빈 문서)" : $" (제목 문단 1개)") + ". docx_insert_paragraph 로 내용을 넣으세요 (after 0 은 맨 위).";
    }
}
