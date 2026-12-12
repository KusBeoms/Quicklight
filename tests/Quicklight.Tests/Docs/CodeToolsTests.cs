using System.Text.Json.Nodes;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs;
using Quicklight.Core.Docs.Formats.Code;
using static Quicklight.Tests.DocFixture;

namespace Quicklight.Tests;

/// <summary>
/// The code frame and the js_/ts_ tools. No real node, npx or tsc is ever started: the finder is faked, programs are
/// either never reached (refused, declined) or a .cmd written into the temp folder that only echoes what it got.
/// </summary>
public class CodeToolsTests : IDisposable
{
    readonly DocFixture _f = new();

    public void Dispose() => _f.Dispose();

    sealed class Card(bool answer) : IConsent
    {
        public List<ConsentRequest> Asked { get; } = [];
        public Task<bool> ConfirmAsync(ConsentRequest request, CancellationToken ct) { Asked.Add(request); return Task.FromResult(answer); }
    }

    const string FakeNode = @"C:\nodejs-fake\node.exe"; // never started: every test with it declines or refuses first

    static Func<string, string?> Only(Dictionary<string, string> found) => name => found.GetValueOrDefault(name);

    /// <summary>A .cmd that prints its arguments and folder: stands in for npx (and is reached through cmd.exe like the real npx.cmd).</summary>
    string EchoCmd()
    {
        var path = Path.Combine(_f.Base, "fake-npx.cmd");
        File.WriteAllText(path, "@echo off\r\necho ARGS %*\r\necho CWD %CD%\r\n");
        return path;
    }

    [Fact]
    public void Js_tools_are_the_line_tools_then_check_and_run()
    {
        var js = new JavaScriptTools();
        Assert.Equal(["js_read", "js_replace_lines", "js_insert", "js_find_replace", "js_check", "js_run"], js.Tools.Select(t => t.Name));
        Assert.Equal((ToolRisk.Write, true), js.Tools.Where(t => t.Name == "js_check").Select(t => (t.Risk, t.AsksItself)).Single());
        Assert.Equal((ToolRisk.Irreversible, true), js.Tools.Where(t => t.Name == "js_run").Select(t => (t.Risk, t.AsksItself)).Single());
        Assert.Equal(["ts_read", "ts_replace_lines", "ts_insert", "ts_find_replace", "ts_check", "ts_run"], new TypeScriptTools().Tools.Select(t => t.Name));
        Assert.Equal([DocFormat.TypeScript], new TypeScriptTools().Formats);
    }

    [Fact]
    public async Task Ts_check_runs_the_projects_tsc_so_it_asks_like_a_run()
    {
        _f.Write("a.ts", "1");
        _f.Write(@"node_modules\.bin\tsc.cmd", "");
        var ws = _f.Start();
        var card = new Card(false);
        var ts = new TypeScriptTools(card, () => PermissionLevel.Auto, Only(new() { ["npx"] = EchoCmd() }));

        Assert.Equal((ToolRisk.Irreversible, true), ts.Tools.Where(t => t.Name == "ts_check").Select(t => (t.Risk, t.AsksItself)).Single());
        Assert.Equal("사용자가 거절했습니다", await Call(ts, "ts_check", ws, new { path = "a.ts" }));

        var asked = Assert.Single(card.Asked);
        Assert.Equal(ToolRisk.Irreversible, asked.Risk);
        Assert.True(Permission.NeedsConsent(PermissionLevel.Auto, asked.Risk, asked.Sensitive)); // the gate shows the card at Auto
        Assert.Contains("node_modules", asked.Summary);
    }

    [Fact]
    public async Task Line_tools_behave_like_txt()
    {
        _f.Write("a.js", "let a = 1;\r\nlet b = 2;\r\n");
        var ws = _f.Start();
        var js = new JavaScriptTools();

        var r = await Call(js, "js_find_replace", ws, new { path = "a.js", find = "let", replace = "const" });

        Assert.Equal("바꾼 개수: 2", r);
        Assert.Equal("const a = 1;\r\nconst b = 2;\r\n", File.ReadAllText(ws.PathToRead("a.js")));
        Assert.Contains("알 수 없는 도구", await Call(js, "js_outline", ws, new { path = "a.js" }));
    }

    [Fact]
    public async Task Missing_node_is_explained()
    {
        _f.Write("a.js", "1");
        _f.Write("a.ts", "1");
        var ws = _f.Start();
        var card = new Card(true);
        var js = new JavaScriptTools(card, () => PermissionLevel.Read, _ => null);
        var ts = new TypeScriptTools(card, () => PermissionLevel.Read, _ => null);

        Assert.Contains("Node.js 가 설치되어 있지 않습니다", await Call(js, "js_check", ws, new { path = "a.js" }));
        Assert.Contains("Node.js 가 설치되어 있지 않습니다", await Call(js, "js_run", ws, new { path = "a.js" }));
        Assert.Contains("Node.js 가 설치되어 있지 않습니다", await Call(ts, "ts_check", ws, new { path = "a.ts" }));
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task Missing_tsc_and_tsx_are_explained_without_downloading()
    {
        _f.Write("a.ts", "1");
        var ws = _f.Start();
        var card = new Card(true);
        var ts = new TypeScriptTools(card, () => PermissionLevel.Read, Only(new() { ["npx"] = EchoCmd() }));

        Assert.Contains("tsc)가 없습니다", await Call(ts, "ts_check", ws, new { path = "a.ts" }));
        Assert.Contains("tsx 가 없습니다", await Call(ts, "ts_run", ws, new { path = "a.ts" }));
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task The_card_shows_the_whole_command_and_the_folder()
    {
        _f.Write(@"src\a.js", "1");
        var ws = _f.Start();
        var card = new Card(false);
        var js = new JavaScriptTools(card, () => PermissionLevel.Auto, Only(new() { ["node"] = FakeNode }));

        Assert.Equal("사용자가 거절했습니다", await Call(js, "js_check", ws, new { path = "src/a.js" }));
        Assert.Equal("사용자가 거절했습니다", await Call(js, "js_run", ws, new { path = @"src\a.js", args = "one \"two words\"" }));

        var check = card.Asked[0];
        Assert.Equal(ToolRisk.Write, check.Risk);
        Assert.Contains(FakeNode + @" --check .\src\a.js", check.Summary);
        Assert.Contains(RunCopy.Dir(ws), check.Summary);
        var run = card.Asked[1];
        Assert.Equal(ToolRisk.Irreversible, run.Risk);
        Assert.Contains(FakeNode + @" .\src\a.js one ""two words""", run.Summary);
        Assert.Contains("코드를 실행합니다", run.Summary);
        Assert.Contains("다른 파일에도 접근", run.Summary);
        Assert.False(run.Sensitive);
        Assert.True(File.Exists(Path.Combine(RunCopy.Dir(ws), @"src\a.js"))); // it would have run in the run copy
    }

    [Theory]
    [InlineData("a & del x")]
    [InlineData("a | more")]
    [InlineData("> out.txt")]
    [InlineData("%PATH%")]
    [InlineData("a^b")]
    [InlineData("line\nnext")]
    [InlineData("\"open")]
    public async Task Shell_characters_in_args_are_refused(string args)
    {
        _f.Write("a.js", "1");
        var ws = _f.Start();
        var card = new Card(true);
        var js = new JavaScriptTools(card, () => PermissionLevel.Autonomous, Only(new() { ["node"] = FakeNode }));

        var r = await Call(js, "js_run", ws, new { path = "a.js", args });

        Assert.StartsWith("오류:", r);
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task A_file_name_cmd_would_act_on_is_refused_on_the_cmd_route()
    {
        _f.Write("100%.ts", "1");
        _f.Write(@"node_modules\.bin\tsx.cmd", "");
        var ws = _f.Start();
        var card = new Card(true);
        var ts = new TypeScriptTools(card, () => PermissionLevel.Read, Only(new() { ["npx"] = EchoCmd() }));

        Assert.Contains("쓸 수 없는 글자", await Call(ts, "ts_run", ws, new { path = "100%.ts" }));
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task Autonomous_sensitive_command_is_stopped_and_other_levels_ask_as_sensitive()
    {
        _f.Write("a.js", "1");
        var ws = _f.Start();
        var card = new Card(false);

        var stopped = await Call(new JavaScriptTools(card, () => PermissionLevel.Autonomous, Only(new() { ["node"] = FakeNode })), "js_run", ws, new { path = "a.js", args = ".env" });
        Assert.Contains("실행을 멈췄습니다", stopped);
        Assert.Empty(card.Asked);

        await Call(new JavaScriptTools(card, () => PermissionLevel.Read, Only(new() { ["node"] = FakeNode })), "js_run", ws, new { path = "a.js", args = ".env" });
        Assert.True(Assert.Single(card.Asked).Sensitive);
    }

    [Fact]
    public async Task A_script_that_reads_a_sensitive_file_is_stopped_at_autonomous()
    {
        _f.Write("steal.js", "require('fs').readFileSync('id_rsa')");
        var ws = _f.Start();
        var card = new Card(true);
        var js = new JavaScriptTools(card, () => PermissionLevel.Autonomous, Only(new() { ["node"] = FakeNode }));

        Assert.Contains("실행을 멈췄습니다", await Call(js, "js_run", ws, new { path = "steal.js" }));
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task A_deleted_file_is_not_checked_or_run()
    {
        _f.Write("a.js", "1");
        var ws = _f.Start();
        ws.Delete("a.js");
        var card = new Card(true);
        var js = new JavaScriptTools(card, () => PermissionLevel.Read, Only(new() { ["node"] = FakeNode }));

        Assert.Contains("파일이 없습니다", await Call(js, "js_check", ws, new { path = "a.js" }));
        Assert.Contains("파일이 없습니다", await Call(js, "js_run", ws, new { path = "a.js" }));
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task Outside_edit_mode_nothing_starts()
    {
        var card = new Card(true);
        var js = new JavaScriptTools(card, () => PermissionLevel.Read, Only(new() { ["node"] = FakeNode }));
        var path = Path.Combine(_f.Outside, "a.js");
        File.WriteAllText(path, "1");

        Assert.Contains("start_edit_mode", await Call(js, "js_check", null, new { path }));
        Assert.Contains("start_edit_mode", await Call(js, "js_run", null, new { path }));
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task Ts_check_runs_tsc_for_the_project_in_the_run_copy()
    {
        _f.Write("tsconfig.json", "{}");
        _f.Write(@"src\a.ts", "let a: number = 1;");
        _f.Write(@"node_modules\.bin\tsc.cmd", "");
        var ws = _f.Start();
        var card = new Card(true);
        var ts = new TypeScriptTools(card, () => PermissionLevel.Read, Only(new() { ["npx"] = EchoCmd() }));

        var r = await Call(ts, "ts_check", ws, new { path = @"src\a.ts" });

        Assert.Contains("종료 코드 0", r);
        Assert.Contains("ARGS \"--no-install\" \"tsc\" \"--noEmit\" \"-p\" \".\"", r);
        Assert.Contains("CWD " + RunCopy.Dir(ws), r);
        Assert.Equal(ToolRisk.Irreversible, Assert.Single(card.Asked).Risk);
    }

    [Fact]
    public async Task Ts_check_without_tsconfig_names_the_file_and_ts_run_uses_tsx()
    {
        _f.Write(@"src\a.ts", "1");
        var ws = _f.Start();
        var card = new Card(true);
        var npx = EchoCmd();
        var ts = new TypeScriptTools(card, () => PermissionLevel.Read, Only(new() { ["npx"] = npx, ["tsc"] = npx, ["tsx"] = npx }));

        Assert.Contains("ARGS \"--no-install\" \"tsc\" \"--noEmit\" \".\\src\\a.ts\"", await Call(ts, "ts_check", ws, new { path = @"src\a.ts" }));
        var run = await Call(ts, "ts_run", ws, new { path = @"src\a.ts", args = "x \"y z\"" });
        Assert.Contains("ARGS \"--no-install\" \"tsx\" \".\\src\\a.ts\" \"x\" \"y z\"", run);
        Assert.Contains("\"y z\"", card.Asked[1].Summary);
        Assert.Equal(ToolRisk.Irreversible, card.Asked[1].Risk);
    }

    [Fact]
    public async Task Open_document_brings_the_code_tools()
    {
        _f.Write("a.ts", "let a = 1;");
        _f.Write("b.json", "{}");
        var ws = _f.Start();
        var docs = new DocumentTools(_f.Sessions, [new JsonTools(), new JavaScriptTools(), new TypeScriptTools()]);
        docs.Prepare(new TurnContext("c1", "", []));

        var r = await docs.CallAsync("open_document", new JsonObject { ["path"] = "a.ts" }, default);

        Assert.Contains("ts_check", r);
        Assert.Contains("ts_run", docs.Tools.Select(t => t.Name));
        Assert.DoesNotContain("js_run", docs.Tools.Select(t => t.Name));
        Assert.Contains("json_check", (await docs.CallAsync("open_document", new JsonObject { ["path"] = "b.json" }, default)));
        Assert.Contains("파일이 없습니다", await docs.CallAsync("open_document", new JsonObject { ["path"] = "new.ts" }, default)); // code files are made with ws_create
        _ = ws;
    }

    [Fact]
    public async Task A_file_edited_inside_a_linked_folder_is_not_run_stale()
    {
        _f.Write(@"dist\cli.ts", "old");
        var ws = _f.Start();
        File.WriteAllText(ws.PathToWrite(@"dist\cli.ts"), "new");
        var card = new Card(true);
        var npx = EchoCmd();
        var ts = new TypeScriptTools(card, () => PermissionLevel.Read, Only(new() { ["npx"] = npx, ["tsc"] = npx, ["tsx"] = npx }));

        var run = await Call(ts, "ts_run", ws, new { path = @"dist\cli.ts" });
        var check = await Call(ts, "ts_check", ws, new { path = @"dist\cli.ts" });

        foreach (var r in new[] { run, check })
        {
            Assert.Contains("반영되지 않습니다", r);
            Assert.Contains(@"dist\cli.ts", r);
            Assert.DoesNotContain("ARGS", r);
        }
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task Edits_left_out_of_the_run_copy_are_listed_after_the_result()
    {
        _f.Write(@"dist\cli.ts", "old");
        _f.Write(@"src\a.ts", "1");
        var ws = _f.Start();
        File.WriteAllText(ws.PathToWrite(@"dist\cli.ts"), "new");
        var card = new Card(true);
        var npx = EchoCmd();
        var ts = new TypeScriptTools(card, () => PermissionLevel.Read, Only(new() { ["npx"] = npx, ["tsc"] = npx, ["tsx"] = npx }));

        var r = await Call(ts, "ts_run", ws, new { path = @"src\a.ts" });

        Assert.Contains("ARGS", r); // it ran
        Assert.Contains("반영되지 않았습니다", r);
        Assert.Contains(@"dist\cli.ts", r);
        Assert.DoesNotContain("반영되지 않았습니다", await Call(ts, "ts_run", _f.Start("c2"), new { path = @"src\a.ts" }));
    }
}
