using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Quicklight.Core.Ai;
using static Quicklight.Core.Docs.Formats.FormatKit;

namespace Quicklight.Core.Docs.Formats;

/// <summary>Excel (.xlsx): list sheets, read and write cells and formulas, add and delete sheets, format, make a new workbook. No charts (ClosedXML has none).</summary>
public sealed class XlsxTools : IFormatTools
{
    const int MaxBytes = 20 * 1024 * 1024, MaxUnpacked = 200 * 1024 * 1024;
    const int ReadCells = 200, MaxWriteCells = 10_000, MaxErrors = 20, CellChars = 200;

    const string PathDesc = "File path (relative to the edit-mode folder; absolute outside edit mode)";
    const string EditPathDesc = "File path relative to the edit-mode folder";

    static readonly AgentTool[] All =
    [
        new("xlsx_sheets", "Lists the sheets of an Excel workbook and the used range of each.",
            Schema(new() { ["path"] = Prop("string", PathDesc) }, "path"), ToolRisk.Read),
        new("xlsx_read", "Reads cells of an Excel sheet as a table with column letters and row numbers, at most 200 cells. A formula cell shows as =formula → value.",
            Schema(new() { ["path"] = Prop("string", PathDesc), ["sheet"] = Prop("string", "Sheet name"), ["range"] = Prop("string", "Range such as A1:D20 (default: the used range)") }, "path", "sheet"), ToolRisk.Read),
        new("xlsx_write", "Writes rows of values into an Excel sheet from cell start. A string starting with = is a formula; a string that looks like a number or a yyyy-MM-dd date is stored as one (text with a leading zero stays text); null clears the cell. Reports formula errors. Works on the edit-mode copy.",
            Schema(new()
            {
                ["path"] = Prop("string", EditPathDesc), ["sheet"] = Prop("string", "Sheet name"), ["start"] = Prop("string", "Top-left cell such as A1"),
                ["rows"] = new JsonObject { ["type"] = "array", ["description"] = "Rows of cell values", ["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject() } },
            }, "path", "sheet", "start", "rows"), ToolRisk.Write),
        new("xlsx_add_sheet", "Adds an empty sheet to an Excel workbook. Works on the edit-mode copy.",
            Schema(new() { ["path"] = Prop("string", EditPathDesc), ["name"] = Prop("string", "New sheet name") }, "path", "name"), ToolRisk.Write),
        new("xlsx_delete_sheet", "Deletes a sheet and its cells from an Excel workbook. Works on the edit-mode copy.",
            Schema(new() { ["path"] = Prop("string", EditPathDesc), ["name"] = Prop("string", "Sheet name") }, "path", "name"), ToolRisk.Irreversible),
        new("xlsx_format", "Formats a range of an Excel sheet: bold, number format, fill colour (#RRGGBB) and column width. Works on the edit-mode copy.",
            Schema(new()
            {
                ["path"] = Prop("string", EditPathDesc), ["sheet"] = Prop("string", "Sheet name"), ["range"] = Prop("string", "Range such as A1:D1"),
                ["bold"] = Prop("boolean", "Bold"), ["number_format"] = Prop("string", "Excel number format such as #,##0"), ["fill"] = Prop("string", "#RRGGBB"), ["width"] = Prop("number", "Column width in characters"),
            }, "path", "sheet", "range"), ToolRisk.Write),
        new("xlsx_new", "Creates a new Excel workbook with one empty sheet (Sheet1). Never overwrites an existing file. Works in the edit-mode folder.",
            Schema(new() { ["path"] = Prop("string", "New file path relative to the edit-mode folder, ending in .xlsx") }, "path"), ToolRisk.Write),
    ];

    public IReadOnlyList<DocFormat> Formats { get; } = [DocFormat.Xlsx];

    public IReadOnlyList<AgentTool> Tools => All;

    public string Describe(string name, JsonObject args)
    {
        string S(string key) => AgentDesktopTools.Clean(Opt(args, key) ?? "", 60);
        return name switch
        {
            "xlsx_sheets" => "Excel 시트 목록: " + S("path"),
            "xlsx_read" => $"Excel 읽기: {S("path")} · {S("sheet")} {S("range")}",
            "xlsx_write" => $"Excel 쓰기: {S("path")} · {S("sheet")} {S("start")}부터",
            "xlsx_add_sheet" => $"Excel 시트 추가: {S("path")} · {S("name")}",
            "xlsx_delete_sheet" => $"Excel 시트 삭제: {S("path")} · {S("name")}",
            "xlsx_format" => $"Excel 서식: {S("path")} · {S("sheet")} {S("range")}",
            "xlsx_new" => "Excel 새 통합 문서: " + S("path"),
            _ => name,
        };
    }

    public Task<string> CallAsync(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct) => Task.FromResult(Guard(() => name switch
    {
        "xlsx_sheets" => Sheets(args, ws),
        "xlsx_read" => Read(args, ws),
        "xlsx_write" => Write(args, ws),
        "xlsx_add_sheet" => Edit(ws, args, wb => { wb.Worksheets.Add(Str(args, "name")); return "시트를 추가했습니다."; }),
        "xlsx_delete_sheet" => Edit(ws, args, wb =>
        {
            var sheet = Sheet(wb, Str(args, "name"));
            if (wb.Worksheets.Count == 1) throw new ArgumentException("마지막 남은 시트는 지울 수 없습니다.");
            sheet.Delete();
            return "시트를 지웠습니다.";
        }),
        "xlsx_format" => Edit(ws, args, wb => Format(wb, args)),
        "xlsx_new" => New(args, ws),
        _ => "알 수 없는 도구: " + name,
    }));

    static XLWorkbook Open(string physical)
    {
        var file = Path.GetFileName(physical);
        var tooBig = new InvalidDataException($"파일이 너무 커서 다룰 수 없습니다: {file}");
        if (new FileInfo(physical).Length > MaxBytes) throw tooBig;
        try
        {
            var ms = new MemoryStream();
            using (var fs = new FileStream(physical, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) fs.CopyTo(ms);
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true))
                if (zip.Entries.Sum(e => e.Length) > MaxUnpacked) throw tooBig;
            ms.Position = 0;
            return new XLWorkbook(ms);
        }
        catch (Exception ex) when (ex != tooBig && ex is not (OutOfMemoryException or IOException or UnauthorizedAccessException))
        {
            throw new InvalidDataException($"Excel 파일(.xlsx)로 읽을 수 없습니다 (깨졌거나 Excel 파일이 아님): {file}");
        }
    }

    static byte[] Bytes(XLWorkbook wb)
    {
        var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>Changes the workbook in memory and writes it into the edit-mode folder only when <paramref name="edit"/> did not throw.</summary>
    static string Edit(EditWorkspace? ws, JsonObject args, Func<XLWorkbook, string> edit)
    {
        if (ws is null) throw new InvalidOperationException(NoWorkspace);
        var rel = ws.Resolve(Str(args, "path"));
        using var wb = Open(Locate(ws, rel).Physical);
        var message = edit(wb);
        var bytes = Bytes(wb);
        WriteAtomic(ws.PathToWrite(rel), bytes);
        return message;
    }

    static IXLWorksheet Sheet(XLWorkbook wb, string name) => wb.TryGetWorksheet(name, out var s) ? s
        : throw new ArgumentException($"'{name}' 시트가 없습니다. 있는 시트: {string.Join(", ", wb.Worksheets.Select(w => w.Name))}");

    static string Sheets(JsonObject args, EditWorkspace? ws)
    {
        using var wb = Open(Locate(ws, Str(args, "path")).Physical);
        return string.Join('\n', wb.Worksheets.Select(s => $"{s.Name}: {s.RangeUsed()?.RangeAddress.ToStringRelative() ?? "비어 있음"}"));
    }

    static string Value(IXLCell cell)
    {
        string value;
        try { value = cell.Value.ToString(CultureInfo.InvariantCulture); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { value = "(계산 못함)"; }
        var text = cell.HasFormula ? $"={cell.FormulaA1} → {value}" : value;
        if (text.Length > CellChars) text = text[..CellChars] + "…";
        return text.Replace("|", "\\|").Replace("\r", "").Replace("\n", "\\n");
    }

    static string Read(JsonObject args, EditWorkspace? ws)
    {
        using var wb = Open(Locate(ws, Str(args, "path")).Physical);
        var sheet = Sheet(wb, Str(args, "sheet"));
        var range = Opt(args, "range") is { } a ? sheet.Range(a) : sheet.RangeUsed();
        if (range is null) return "빈 시트입니다.";
        var first = range.RangeAddress.FirstAddress;
        var last = range.RangeAddress.LastAddress;
        int columns = Math.Min(last.ColumnNumber - first.ColumnNumber + 1, ReadCells);
        int allRows = last.RowNumber - first.RowNumber + 1;
        int rows = Math.Min(allRows, Math.Max(1, ReadCells / columns));
        var sb = new StringBuilder("| |");
        for (int c = 0; c < columns; c++) sb.Append(' ').Append(XLHelper.GetColumnLetterFromNumber(first.ColumnNumber + c)).Append(" |");
        sb.Append("\n|").Append(string.Concat(Enumerable.Repeat("---|", columns + 1))).Append('\n');
        for (int r = 0; r < rows; r++)
        {
            sb.Append("| ").Append(first.RowNumber + r).Append(" |");
            for (int c = 0; c < columns; c++) sb.Append(' ').Append(Value(sheet.Cell(first.RowNumber + r, first.ColumnNumber + c))).Append(" |");
            sb.Append('\n');
        }
        if (rows < allRows || columns < last.ColumnNumber - first.ColumnNumber + 1)
            sb.Append($"(전체 {range.RangeAddress.ToStringRelative()} 중 앞부분만. range 로 나눠 읽으세요)");
        return sb.ToString().TrimEnd();
    }

    static void Set(IXLCell cell, JsonNode? node)
    {
        if (node is null) { cell.Clear(XLClearOptions.Contents); return; }
        if (node.GetValueKind() == JsonValueKind.Number) { cell.Value = double.Parse(node.ToJsonString(), CultureInfo.InvariantCulture); return; }
        if (node.GetValueKind() is JsonValueKind.True or JsonValueKind.False) { cell.Value = node.GetValue<bool>(); return; }
        if (node.GetValueKind() != JsonValueKind.String) throw new ArgumentException("rows 의 값은 글자, 숫자, true/false, null 이어야 합니다.");
        var text = node.GetValue<string>();
        var t = text.Trim();
        bool leadingZero = t.TrimStart('-').Length > 1 && t.TrimStart('-')[0] == '0' && t.TrimStart('-')[1] != '.';
        if (text.StartsWith('=') && text.Length > 1) cell.FormulaA1 = text[1..];
        else if (!leadingZero && t.Length <= 15 && double.TryParse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)) cell.Value = number;
        else if (DateTime.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) cell.Value = date;
        else cell.Value = text;
    }

    static string Write(JsonObject args, EditWorkspace? ws)
    {
        var rows = args["rows"] as JsonArray ?? throw new ArgumentException("'rows'(값의 2차원 배열)가 필요합니다.");
        if (rows.Any(r => r is not JsonArray)) throw new ArgumentException("rows 의 각 줄은 배열이어야 합니다.");
        if (rows.Sum(r => ((JsonArray)r!).Count) is 0 or > MaxWriteCells) throw new ArgumentException($"한 번에 1개에서 {MaxWriteCells}개 칸까지 쓸 수 있습니다.");
        return Edit(ws, args, wb =>
        {
            var sheet = Sheet(wb, Str(args, "sheet"));
            var start = sheet.Cell(Str(args, "start")) ?? throw new ArgumentException("start 는 A1 같은 칸 주소여야 합니다.");
            int r = 0, count = 0;
            foreach (JsonArray row in rows.Cast<JsonArray>())
            {
                for (int c = 0; c < row.Count; c++, count++) Set(sheet.Cell(start.Address.RowNumber + r, start.Address.ColumnNumber + c), row[c]);
                r++;
            }
            return $"{count}칸을 썼습니다." + Errors(wb);
        });
    }

    static string Errors(XLWorkbook wb)
    {
        try { wb.RecalculateAllFormulas(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return "\n수식을 모두 계산하지 못했습니다: " + AgentDesktopTools.Clean(ex.Message, 200); }
        var bad = new List<string>();
        foreach (var sheet in wb.Worksheets)
            foreach (var cell in sheet.CellsUsed(c => c.HasFormula))
            {
                try { if (cell.Value.IsError) bad.Add($"{sheet.Name}!{cell.Address} {cell.Value}"); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { bad.Add($"{sheet.Name}!{cell.Address} (계산 못함)"); }
                if (bad.Count >= MaxErrors) break;
            }
        return bad.Count == 0 ? "" : "\n수식 오류: " + string.Join(", ", bad);
    }

    static string Format(XLWorkbook wb, JsonObject args)
    {
        var range = Sheet(wb, Str(args, "sheet")).Range(Str(args, "range"));
        if ((long)range.RowCount() * range.ColumnCount() > MaxWriteCells) throw new ArgumentException($"서식은 한 번에 {MaxWriteCells}칸까지입니다.");
        if (args["bold"] is not null) range.Style.Font.Bold = Bool(args, "bold");
        if (Opt(args, "number_format") is { } f) range.Style.NumberFormat.Format = f;
        if (Opt(args, "fill") is { } fill)
        {
            if (fill.Length != 7 || fill[0] != '#' || !fill[1..].All(Uri.IsHexDigit)) throw new ArgumentException("fill 은 #RRGGBB 형식이어야 합니다.");
            range.Style.Fill.BackgroundColor = XLColor.FromHtml(fill);
        }
        if (args["width"] is JsonValue w && w.GetValueKind() == JsonValueKind.Number)
        {
            var width = Math.Clamp(double.Parse(w.ToJsonString(), CultureInfo.InvariantCulture), 1, 255);
            foreach (var column in range.Columns()) column.WorksheetColumn().Width = width;
        }
        return "서식을 바꿨습니다.";
    }

    static string New(JsonObject args, EditWorkspace? ws)
    {
        if (ws is null) throw new InvalidOperationException(NoWorkspace);
        var rel = ws.Resolve(Str(args, "path"));
        if (!rel.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("파일 이름은 .xlsx 로 끝나야 합니다.");
        if (ws.Exists(rel)) throw new ArgumentException("이미 있는 파일입니다: " + rel);
        using var wb = new XLWorkbook();
        wb.Worksheets.Add("Sheet1");
        var bytes = Bytes(wb);
        WriteAtomic(ws.PathToWrite(rel), bytes);
        return "새 통합 문서를 만들었습니다: " + rel;
    }
}
