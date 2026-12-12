using System.Text;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs.Formats.Code;
using static Quicklight.Tests.DocFixture;

namespace Quicklight.Tests;

public class JsonToolsTests : IDisposable
{
    readonly DocFixture _f = new();
    readonly JsonTools _json = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public void Tools_are_the_line_tools_then_json_ones_and_no_run()
    {
        Assert.Equal(["json_read", "json_replace_lines", "json_insert", "json_find_replace", "json_get", "json_set", "json_delete", "json_format", "json_check"],
            _json.Tools.Select(t => t.Name));
        var check = _json.Tools.Single(t => t.Name == "json_check");
        Assert.Equal((ToolRisk.Read, false), (check.Risk, check.AsksItself)); // nothing is started
        Assert.Same(_json.Tools, _json.Tools);
    }

    [Fact]
    public async Task Json_set_keeps_indent()
    {
        var bom = new byte[] { 0xEF, 0xBB, 0xBF };
        _f.Write("four.json", [.. bom, .. Encoding.UTF8.GetBytes("{\r\n    \"a\": 1,\r\n    \"list\": [\r\n        true\r\n    ]\r\n}\r\n")]);
        _f.Write("tab.json", "{\n\t\"a\": {\n\t\t\"b\": 1\n\t}\n}");
        _f.Write("line.json", "{\"a\":1}");
        var ws = _f.Start();

        var r = await Call(_json, "json_set", ws, new { path = "four.json", pointer = "/b", value_json = "{\"이름\": \"값\"}" });
        Assert.Contains("키를 더했습니다", r);
        var bytes = File.ReadAllBytes(ws.PathToRead("four.json"));
        Assert.Equal(bom, bytes[..3]);
        Assert.Equal("{\r\n    \"a\": 1,\r\n    \"list\": [\r\n        true\r\n    ],\r\n    \"b\": {\r\n        \"이름\": \"값\"\r\n    }\r\n}\r\n", Encoding.UTF8.GetString(bytes[3..]));

        await Call(_json, "json_set", ws, new { path = "tab.json", pointer = "/a/b", value_json = "2" });
        Assert.Equal("{\n\t\"a\": {\n\t\t\"b\": 2\n\t}\n}", Current(ws, "tab.json"));

        await Call(_json, "json_set", ws, new { path = "line.json", pointer = "/a", value_json = "[1, 2]" });
        Assert.Equal("{\"a\":[1,2]}", Current(ws, "line.json"));
    }

    [Fact]
    public async Task Json_pointer_escapes()
    {
        _f.Write("p.json", "{\n  \"a/b\": 1,\n  \"m~n\": 2,\n  \"\": 3\n}\n");
        var ws = _f.Start();

        Assert.Equal("1", await Call(_json, "json_get", ws, new { path = "p.json", pointer = "/a~1b" }));
        Assert.Equal("2", await Call(_json, "json_get", ws, new { path = "p.json", pointer = "/m~0n" }));
        Assert.Equal("3", await Call(_json, "json_get", ws, new { path = "p.json", pointer = "/" }));
        Assert.Contains("~", await Call(_json, "json_get", ws, new { path = "p.json", pointer = "/a~2b" }));
        Assert.Contains("'/' 로 시작", await Call(_json, "json_get", ws, new { path = "p.json", pointer = "a" }));

        await Call(_json, "json_set", ws, new { path = "p.json", pointer = "/m~0n", value_json = "5" });
        Assert.Equal("{\n  \"a/b\": 1,\n  \"m~n\": 5,\n  \"\": 3\n}\n", Current(ws, "p.json"));
    }

    [Fact]
    public async Task Json_check_reports_line()
    {
        _f.Write("bad.json", "{\n  \"a\": 1,\n  \"b\": \n}\n");
        _f.Write("ko.json", "{\"이름\": x}");
        _f.Write("dup.json", "{\n  \"a\": 1,\n  \"a\": 2\n}");
        _f.Write("comment.json", "{\n  // note\n  \"a\": 1\n}");
        _f.Write("good.json", "[1, 2]");
        var ws = _f.Start();

        Assert.Contains("줄 4, 열 1", await Call(_json, "json_check", ws, new { path = "bad.json" }));
        Assert.Contains("줄 1, 열 8", await Call(_json, "json_check", ws, new { path = "ko.json" })); // 이름 counts as 2 characters, not 6 bytes
        var dup = await Call(_json, "json_check", ws, new { path = "dup.json" });
        Assert.Contains("줄 3, 열 3", dup);
        Assert.Contains("두 번", dup);
        Assert.Contains("줄 2", await Call(_json, "json_check", ws, new { path = "comment.json" }));
        Assert.Contains("올바른 JSON", await Call(_json, "json_check", ws, new { path = "good.json" }));
    }

    [Fact]
    public async Task Check_works_outside_edit_mode()
    {
        var path = Path.Combine(_f.Outside, "a.json");
        File.WriteAllText(path, "{\"a\": [1, 2]}");
        Assert.Contains("올바른 JSON", await Call(_json, "json_check", null, new { path }));
        Assert.Equal("[\n  1,\n  2\n]", await Call(_json, "json_get", null, new { path, pointer = "/a" }));
        Assert.Contains("start_edit_mode", await Call(_json, "json_set", null, new { path, pointer = "/a", value_json = "1" }));
    }

    [Fact]
    public async Task Numbers_keep_their_text_and_keys_their_order()
    {
        _f.Write("n.json", "{\n  \"z\": 12345678901234567890,\n  \"a\": 1.0,\n  \"m\": 1e400,\n  \"s\": \"x\"\n}\n");
        var ws = _f.Start();

        await Call(_json, "json_set", ws, new { path = "n.json", pointer = "/s", value_json = "1.50" });
        await Call(_json, "json_set", ws, new { path = "n.json", pointer = "/new", value_json = "98765432109876543210.000" });

        Assert.Equal("{\n  \"z\": 12345678901234567890,\n  \"a\": 1.0,\n  \"m\": 1e400,\n  \"s\": 1.50,\n  \"new\": 98765432109876543210.000\n}\n", Current(ws, "n.json"));
    }

    [Fact]
    public async Task Arrays_append_replace_and_delete()
    {
        _f.Write("a.json", "{\"l\": [1, 2]}");
        var ws = _f.Start();

        await Call(_json, "json_set", ws, new { path = "a.json", pointer = "/l/-", value_json = "3" });
        await Call(_json, "json_set", ws, new { path = "a.json", pointer = "/l/3", value_json = "4" });
        await Call(_json, "json_set", ws, new { path = "a.json", pointer = "/l/0", value_json = "\"first\"" });
        Assert.Contains("범위", await Call(_json, "json_set", ws, new { path = "a.json", pointer = "/l/9", value_json = "1" }));
        Assert.Contains("배열 번호가 아닙니다", await Call(_json, "json_set", ws, new { path = "a.json", pointer = "/l/01", value_json = "1" }));
        await Call(_json, "json_delete", ws, new { path = "a.json", pointer = "/l/1" });
        Assert.Equal("{\"l\":[\"first\",3,4]}", Current(ws, "a.json"));
        Assert.Contains("없는 키", await Call(_json, "json_delete", ws, new { path = "a.json", pointer = "/nope" }));
        Assert.Contains("문서 전체", await Call(_json, "json_delete", ws, new { path = "a.json", pointer = "" }));
    }

    [Fact]
    public async Task A_refused_edit_leaves_no_copy_and_no_undo_step()
    {
        _f.Write("c.json", "{\n  // comment\n  \"a\": 1\n}");
        _f.Write("ok.json", "{\"a\": 1}");
        _f.Write("dup.json", "{\"a\": 1, \"a\": 2}");
        var ws = _f.Start();

        Assert.Contains("줄 2", await Call(_json, "json_set", ws, new { path = "c.json", pointer = "/a", value_json = "2" }));
        Assert.Contains("value_json", await Call(_json, "json_set", ws, new { path = "ok.json", pointer = "/a", value_json = "{oops" }));
        Assert.Contains("value_json", await Call(_json, "json_set", ws, new { path = "ok.json", pointer = "/a", value_json = "" }));
        Assert.Contains("없는 키", await Call(_json, "json_set", ws, new { path = "ok.json", pointer = "/x/y", value_json = "1" }));
        Assert.Contains("두 번", await Call(_json, "json_format", ws, new { path = "dup.json" }));
        Assert.Contains("indent", await Call(_json, "json_format", ws, new { path = "ok.json", indent = "wide" }));

        Assert.Empty(ws.Changes());
        Assert.Equal(0, ws.Undo(1));
        Assert.Equal("{\n  // comment\n  \"a\": 1\n}", File.ReadAllText(Path.Combine(_f.Root, "c.json")));
    }

    [Fact]
    public async Task Format_changes_the_indent()
    {
        _f.Write("f.json", "{\"a\": {\"b\": [1]}, \"c\": []}\n");
        var ws = _f.Start();

        Assert.Contains("탭", await Call(_json, "json_format", ws, new { path = "f.json", indent = "tab" }));
        Assert.Equal("{\n\t\"a\": {\n\t\t\"b\": [\n\t\t\t1\n\t\t]\n\t},\n\t\"c\": []\n}\n", Current(ws, "f.json"));
        await Call(_json, "json_format", ws, new { path = "f.json", indent = 0 });
        Assert.Equal("{\"a\":{\"b\":[1]},\"c\":[]}\n", Current(ws, "f.json"));
        Assert.Contains("이미 그 모양", await Call(_json, "json_format", ws, new { path = "f.json" }));
    }

    [Fact]
    public async Task Line_tools_work_like_txt_and_a_deleted_file_is_missing()
    {
        _f.Write("l.json", "{\n  \"a\": 1\n}\n");
        var ws = _f.Start();

        Assert.Contains("2\t  \"a\": 1", await Call(_json, "json_read", ws, new { path = "l.json" }));
        Assert.Contains("줄 2~2 를 바꿨습니다", await Call(_json, "json_replace_lines", ws, new { path = "l.json", from_line = 2, to_line = 2, text = "  \"a\": 2" }));
        Assert.Equal("{\n  \"a\": 2\n}\n", Current(ws, "l.json"));

        ws.Delete("l.json");
        Assert.Contains("파일이 없습니다", await Call(_json, "json_check", ws, new { path = "l.json" }));
        Assert.Contains("파일이 없습니다", await Call(_json, "json_get", ws, new { path = "l.json", pointer = "" }));
    }
}
