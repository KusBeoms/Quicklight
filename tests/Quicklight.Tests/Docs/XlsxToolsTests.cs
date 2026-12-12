using Quicklight.Core.Docs.Formats;

namespace Quicklight.Tests;

public sealed class XlsxToolsTests : IDisposable
{
    readonly DocFixture _f = new();
    readonly XlsxTools _t = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task Write_formula_and_reports_errors()
    {
        var ws = _f.Start();
        await DocFixture.Call(_t, "xlsx_new", ws, new { path = "a.xlsx" });
        var result = await DocFixture.Call(_t, "xlsx_write", ws, new { path = "a.xlsx", sheet = "Sheet1", start = "A1", rows = new[] { new object[] { 2, "=A1*3", "=1/0" } } });
        Assert.Contains("3칸", result);
        Assert.Contains("Sheet1!C1", result);
    }

    [Fact]
    public async Task Read_shows_formula_and_value()
    {
        var ws = _f.Start();
        await DocFixture.Call(_t, "xlsx_new", ws, new { path = "a.xlsx" });
        await DocFixture.Call(_t, "xlsx_write", ws, new { path = "a.xlsx", sheet = "Sheet1", start = "A1", rows = new[] { new object[] { 2, "=A1*3" } } });
        Assert.Contains("=A1*3 → 6", await DocFixture.Call(_t, "xlsx_read", ws, new { path = "a.xlsx", sheet = "Sheet1" }));
    }

    [Fact]
    public async Task Unknown_sheet_lists_names()
    {
        var ws = _f.Start();
        await DocFixture.Call(_t, "xlsx_new", ws, new { path = "a.xlsx" });
        Assert.Contains("Sheet1", await DocFixture.Call(_t, "xlsx_read", ws, new { path = "a.xlsx", sheet = "없음" }));
    }

    [Fact]
    public async Task Number_strings_become_numbers()
    {
        var ws = _f.Start();
        await DocFixture.Call(_t, "xlsx_new", ws, new { path = "a.xlsx" });
        await DocFixture.Call(_t, "xlsx_write", ws, new { path = "a.xlsx", sheet = "Sheet1", start = "A1", rows = new[] { new[] { "12.5", "007" } } });
        using var wb = new ClosedXML.Excel.XLWorkbook(ws.PathToRead("a.xlsx"));
        Assert.True(wb.Worksheet(1).Cell("A1").Value.IsNumber);
        Assert.Equal("007", wb.Worksheet(1).Cell("B1").Value.GetText());
    }
}
