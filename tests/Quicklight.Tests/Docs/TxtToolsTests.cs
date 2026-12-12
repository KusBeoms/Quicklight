using System.Text;
using Quicklight.Core.Docs.Formats;
using static Quicklight.Tests.DocFixture;

namespace Quicklight.Tests;

public class TxtToolsTests : IDisposable
{
    readonly DocFixture _f = new();
    readonly TxtTools _txt = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task Edit_keeps_encoding_and_line_endings()
    {
        var cp949 = Encoding.GetEncoding(949);
        _f.Write("a.txt", cp949.GetBytes("안녕\r\n세계\r\n"));
        var ws = _f.Start();

        var r = await Call(_txt, "txt_insert", ws, new { path = "a.txt", after_line = 1, text = "추가" });

        Assert.Contains("1줄을 넣었습니다", r);
        Assert.Equal(cp949.GetBytes("안녕\r\n추가\r\n세계\r\n"), File.ReadAllBytes(ws.PathToRead("a.txt")));
        Assert.Equal(cp949.GetBytes("안녕\r\n세계\r\n"), File.ReadAllBytes(Path.Combine(_f.Root, "a.txt"))); // the original is untouched
    }

    [Fact]
    public async Task Replace_lines_range()
    {
        _f.Write("a.txt", "a\nb\nc\nd\n");
        var ws = _f.Start();

        await Call(_txt, "txt_replace_lines", ws, new { path = "a.txt", from_line = 2, to_line = 3, text = "X\nY\nZ" });
        Assert.Equal("a\nX\nY\nZ\nd\n", Current(ws, "a.txt"));

        await Call(_txt, "txt_replace_lines", ws, new { path = "a.txt", from_line = 1, to_line = 2, text = "" });
        Assert.Equal("Y\nZ\nd\n", Current(ws, "a.txt"));
    }

    [Fact]
    public async Task Replace_out_of_range_changes_nothing()
    {
        _f.Write("a.txt", "a\nb\n");
        var ws = _f.Start();

        var r = await Call(_txt, "txt_replace_lines", ws, new { path = "a.txt", from_line = 2, to_line = 5, text = "x" });

        Assert.Contains("범위", r);
        Assert.Contains("1~2줄", r);
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public async Task Find_replace_counts()
    {
        _f.Write("a.txt", "foo bar foo\nfoo");
        var ws = _f.Start();

        Assert.Contains("바꾼 개수: 1", await Call(_txt, "txt_find_replace", ws, new { path = "a.txt", find = "foo", replace = "X", count = 1 }));
        Assert.Equal("X bar foo\nfoo", Current(ws, "a.txt"));
        Assert.Contains("바꾼 개수: 2", await Call(_txt, "txt_find_replace", ws, new { path = "a.txt", find = "foo", replace = "Y" }));
        Assert.Equal("X bar Y\nY", Current(ws, "a.txt"));
        Assert.Contains("바꾼 개수: 2", await Call(_txt, "txt_find_replace", ws, new { path = "a.txt", find = @"^(\w)", replace = "<$1>", regex = true }));
        Assert.Equal("<X> bar Y\n<Y>", Current(ws, "a.txt"));
        Assert.Contains("바꾼 개수: 0", await Call(_txt, "txt_find_replace", ws, new { path = "a.txt", find = "없음", replace = "x" }));
    }

    [Fact]
    public async Task Find_replace_bad_regex_is_reported()
    {
        _f.Write("a.txt", "abc");
        var ws = _f.Start();

        var r = await Call(_txt, "txt_find_replace", ws, new { path = "a.txt", find = "(", replace = "x", regex = true });

        Assert.Contains("정규식", r);
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public async Task Write_without_workspace_guides()
    {
        var path = Path.Combine(_f.Outside, "a.txt");
        File.WriteAllText(path, "a\n");

        foreach (var (tool, args) in new (string, object)[]
        {
            ("txt_insert", new { path, after_line = 0, text = "x" }),
            ("txt_replace_lines", new { path, from_line = 1, to_line = 1, text = "x" }),
            ("txt_find_replace", new { path, find = "a", replace = "b" }),
        })
            Assert.Contains("start_edit_mode", await Call(_txt, tool, null, args));
        Assert.Equal("a\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task Read_numbers_lines_in_and_out_of_edit_mode()
    {
        File.WriteAllText(Path.Combine(_f.Outside, "a.txt"), "one\ntwo\nthree\n");
        var outside = await Call(_txt, "txt_read", null, new { path = Path.Combine(_f.Outside, "a.txt"), from_line = 2 });
        Assert.Contains("2\ttwo", outside);
        Assert.Contains("3\tthree", outside);
        Assert.DoesNotContain("one", outside);

        _f.Write("b.txt", "x\ny\n");
        var ws = _f.Start();
        await Call(_txt, "txt_insert", ws, new { path = "b.txt", after_line = 2, text = "z" });
        Assert.Contains("3\tz", await Call(_txt, "txt_read", ws, new { path = "b.txt" })); // the edited copy
        Assert.Contains("3\tz", await Call(_txt, "txt_read", ws, new { path = Path.Combine(_f.Root, "b.txt") })); // an absolute path inside the folder too
    }

    [Fact]
    public async Task Read_pages_long_files()
    {
        _f.Write("long.txt", string.Concat(Enumerable.Range(1, 1000).Select(i => $"line {i}\n")));
        var r = await Call(_txt, "txt_read", _f.Start(), new { path = "long.txt" });
        Assert.Contains("from_line=201", r);
        Assert.Contains("전체 1000줄", r);
    }

    [Fact]
    public async Task Missing_file_is_reported()
    {
        var ws = _f.Start();
        Assert.Contains("파일이 없습니다", await Call(_txt, "txt_insert", ws, new { path = "none.txt", after_line = 0, text = "x" }));
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public async Task Deleted_file_is_gone_for_every_tool()
    {
        _f.Write("a.txt", "a\n");
        var ws = _f.Start();
        ws.Delete("a.txt");

        Assert.Contains("파일이 없습니다", await Call(_txt, "txt_read", ws, new { path = "a.txt" }));
        Assert.Contains("파일이 없습니다", await Call(_txt, "txt_insert", ws, new { path = "a.txt", after_line = 0, text = "x" }));
        Assert.Contains("파일이 없습니다", await Call(_txt, "txt_find_replace", ws, new { path = "a.txt", find = "a", replace = "b" }));
        var only = Assert.Single(ws.Changes());
        Assert.Equal(Quicklight.Core.Docs.ChangeKind.Deleted, only.Kind);
        Assert.False(File.Exists(Path.Combine(ws.Sandbox, "files", "a.txt")));
    }

    [Fact]
    public async Task Text_the_encoding_cannot_hold_leaves_no_copy_and_no_undo_step()
    {
        _f.Write("k.txt", Encoding.GetEncoding(949).GetBytes("가나\n"));
        var ws = _f.Start();

        var r = await Call(_txt, "txt_insert", ws, new { path = "k.txt", after_line = 1, text = "😀" });

        Assert.Contains("쓸 수 없는 글자", r);
        Assert.Empty(ws.Changes());
        Assert.Equal(0, ws.Undo(1));
        Assert.False(File.Exists(Path.Combine(ws.Sandbox, "files", "k.txt")));
    }

    // ---------- TextFile ----------

    [Fact]
    public void TextFile_round_trips_cp949_and_dominant_line_ending()
    {
        var path = _f.Write("k.txt", Encoding.GetEncoding(949).GetBytes("가나다\r\n라마\r\n바\n"));
        var file = TextFile.Load(path);
        Assert.Equal(949, file.Encoding.CodePage);
        Assert.Equal("\r\n", file.NewLine);
        Assert.False(file.Bom);
        Assert.Equal("가나다\n라마\n바\n", file.Text);
        file.Save(path);
        Assert.Equal(Encoding.GetEncoding(949).GetBytes("가나다\r\n라마\r\n바\r\n"), File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp-*"));
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    public void TextFile_keeps_bom(string kind)
    {
        Encoding enc = kind switch { "utf8" => new UTF8Encoding(true), "utf16le" => new UnicodeEncoding(false, true), _ => new UnicodeEncoding(true, true) };
        var bytes = enc.GetPreamble().Concat(enc.GetBytes("안녕\n세계")).ToArray(); // no final line break either
        var path = _f.Write("b.txt", bytes);
        var file = TextFile.Load(path);
        Assert.True(file.Bom);
        Assert.Equal("안녕\n세계", file.Text);
        file.Save(path);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void TextFile_utf8_without_bom_stays_without()
    {
        var path = _f.Write("u.txt", "é\n");
        var file = TextFile.Load(path);
        Assert.False(file.Bom);
        Assert.Equal(65001, file.Encoding.CodePage);
        file.Save(path);
        Assert.Equal([0xC3, 0xA9, 0x0A], File.ReadAllBytes(path));
    }

    [Fact]
    public void TextFile_refuses_characters_the_encoding_cannot_hold()
    {
        var path = _f.Write("k.txt", Encoding.GetEncoding(949).GetBytes("가나\n"));
        var before = File.ReadAllBytes(path);
        var file = TextFile.Load(path) with { Text = "가나😀\n" };
        Assert.Throws<InvalidOperationException>(() => file.Save(path));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void TextFile_refuses_binary()
    {
        var path = _f.Write("x.bin", [0x50, 0x4B, 0x00, 0x01]);
        Assert.Throws<InvalidDataException>(() => TextFile.Load(path));
    }

    // ---------- LineEdits ----------

    [Fact]
    public void LineEdits_replace_range_errors()
    {
        Assert.Throws<ArgumentException>(() => LineEdits.ReplaceLines("a\nb\n", 0, 1, "x"));
        Assert.Throws<ArgumentException>(() => LineEdits.ReplaceLines("a\nb\n", 2, 1, "x"));
        var ex = Assert.Throws<ArgumentException>(() => LineEdits.ReplaceLines("a\nb\n", 1, 3, "x"));
        Assert.Contains("1~2줄", ex.Message);
        Assert.Throws<ArgumentException>(() => LineEdits.ReplaceLines("", 1, 1, "x"));
    }

    [Fact]
    public void LineEdits_insert_at_top_end_and_empty()
    {
        Assert.Equal("x\na\nb\n", LineEdits.InsertAfter("a\nb\n", 0, "x"));
        Assert.Equal("a\nb\nx\n", LineEdits.InsertAfter("a\nb\n", 2, "x"));
        Assert.Equal("a\nb\nx\ny\n", LineEdits.InsertAfter("a\nb\n", 2, "x\r\ny\n")); // one trailing break ends the last line
        Assert.Equal("x\n", LineEdits.InsertAfter("", 0, "x\n"));
        Assert.Equal("x", LineEdits.InsertAfter("", 0, "x"));
        Assert.Throws<ArgumentException>(() => LineEdits.InsertAfter("a\n", 2, "x"));
        Assert.Throws<ArgumentException>(() => LineEdits.InsertAfter("a\n", -1, "x"));
        Assert.Throws<ArgumentException>(() => LineEdits.InsertAfter("a\n", 1, ""));
    }

    [Fact]
    public void LineEdits_keep_a_missing_final_newline_missing()
    {
        Assert.Equal("a\nb\nx", LineEdits.InsertAfter("a\nb", 2, "x"));
        Assert.Equal("a\nX", LineEdits.ReplaceLines("a\nb", 2, 2, "X"));
        Assert.Equal("a", LineEdits.ReplaceLines("a\nb", 2, 2, ""));
        Assert.Equal("a\nX\n", LineEdits.ReplaceLines("a\nb\n", 2, 2, "X\n"));
        Assert.Equal("", LineEdits.ReplaceLines("a\n", 1, 1, ""));
    }

    [Fact]
    public void LineEdits_find_replace_regex_timeout_and_invalid()
    {
        var slow = new string('a', 40) + "!";
        var ex = Assert.Throws<ArgumentException>(() => LineEdits.FindReplace(slow, "(a+)+$", "x", regex: true, timeout: TimeSpan.FromMilliseconds(50)));
        Assert.Contains("오래", ex.Message);
        Assert.Contains("정규식", Assert.Throws<ArgumentException>(() => LineEdits.FindReplace("a", "[", "x", regex: true)).Message);
        Assert.Throws<ArgumentException>(() => LineEdits.FindReplace("a", "", "x"));
        Assert.Equal(("b\nb", 2), LineEdits.FindReplace("a\na", "a", "b"));
        Assert.Equal(("a\na", 0), LineEdits.FindReplace("a\na", "z", "b"));
    }

    [Fact]
    public void LineEdits_numbered_stops_early_and_says_where_to_go_on()
    {
        var text = string.Concat(Enumerable.Range(1, 50).Select(i => $"{i}\n"));
        var r = LineEdits.Numbered(text, 1, 10);
        Assert.Contains("줄 1~10 / 전체 50줄", r);
        Assert.Contains("from_line=11", r);
        Assert.DoesNotContain("from_line", LineEdits.Numbered(text, 41, 10));
        Assert.Throws<ArgumentException>(() => LineEdits.Numbered(text, 51));
    }
}
