using PdfSharp.Pdf;
using Quicklight.Core.Docs.Formats;

namespace Quicklight.Tests;

public sealed class PdfToolsTests : IDisposable
{
    readonly DocFixture _f = new();
    readonly PdfTools _t = new();

    public void Dispose() => _f.Dispose();

    byte[] Sample(int pages, string? password = null)
    {
        using var doc = new PdfDocument();
        for (int i = 0; i < pages; i++) doc.AddPage();
        if (password is not null) doc.SecuritySettings.UserPassword = password;
        var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    [Fact]
    public async Task Merge_page_count()
    {
        _f.Write("a.pdf", Sample(2));
        _f.Write("b.pdf", Sample(3));
        var ws = _f.Start();
        Assert.Contains("5쪽", await DocFixture.Call(_t, "pdf_merge", ws, new { paths = new[] { "a.pdf", "b.pdf" }, output = "c.pdf" }));
        Assert.StartsWith("5쪽", await DocFixture.Call(_t, "pdf_info", ws, new { path = "c.pdf" }));
    }

    [Fact]
    public async Task Split_ranges()
    {
        _f.Write("a.pdf", Sample(5));
        var ws = _f.Start();
        await DocFixture.Call(_t, "pdf_split", ws, new { path = "a.pdf", ranges = "1-3,5", output_prefix = "part" });
        Assert.StartsWith("3쪽", await DocFixture.Call(_t, "pdf_info", ws, new { path = "part-1.pdf" }));
        Assert.StartsWith("1쪽", await DocFixture.Call(_t, "pdf_info", ws, new { path = "part-2.pdf" }));
    }

    [Fact]
    public async Task Delete_pages_keeps_at_least_one()
    {
        _f.Write("a.pdf", Sample(3));
        var ws = _f.Start();
        Assert.Contains("남은 2쪽", await DocFixture.Call(_t, "pdf_delete_pages", ws, new { path = "a.pdf", pages = "2" }));
        Assert.Contains("모든 쪽", await DocFixture.Call(_t, "pdf_delete_pages", ws, new { path = "a.pdf", pages = "1-2" }));
    }

    [Fact]
    public async Task Encrypted_refused()
    {
        _f.Write("a.pdf", Sample(1, "secret"));
        Assert.Contains("암호", await DocFixture.Call(_t, "pdf_info", _f.Start(), new { path = "a.pdf" }));
    }
}
