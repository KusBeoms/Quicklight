using System.Diagnostics;
using System.Text.Json.Nodes;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs;

namespace Quicklight.Tests;

public class TerminalToolsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("ql-term-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    Task<string> Run(PermissionLevel level, string command) =>
        new TerminalTools(() => _dir, () => level).CallAsync("run_command", new JsonObject { ["command"] = command }, default);

    [Fact]
    public void Is_one_irreversible_tool_late_in_the_list()
    {
        var t = new TerminalTools(() => _dir, () => PermissionLevel.Read);
        Assert.Equal(80, ((IAgentTools)t).Priority);
        Assert.Equal(("run_command", ToolRisk.Irreversible), t.Tools.Select(x => (x.Name, x.Risk)).Single());
    }

    [Fact]
    public async Task Autonomous_sensitive_command_is_stopped()
    {
        var result = await Run(PermissionLevel.Autonomous, "echo x> made.txt & type .env");

        Assert.Contains("실행을 멈췄습니다", result);
        Assert.Contains("허락", result);
        Assert.False(File.Exists(Path.Combine(_dir, "made.txt"))); // nothing ran
    }

    [Fact]
    public void Other_levels_mark_the_request_sensitive_for_the_gate()
    {
        IAgentTools ask = new TerminalTools(() => _dir, () => PermissionLevel.Auto);
        IAgentTools stop = new TerminalTools(() => _dir, () => PermissionLevel.Autonomous);
        var args = new JsonObject { ["command"] = "type .env" };
        Assert.NotNull(ask.SensitiveTarget("run_command", args));
        Assert.Null(stop.SensitiveTarget("run_command", args)); // stopped inside instead of asked
        Assert.Null(ask.SensitiveTarget("run_command", new JsonObject { ["command"] = "dir" }));
    }

    [Fact]
    public async Task Runs_in_workdir()
    {
        var result = await Run(PermissionLevel.Read, "cd");
        Assert.Contains(_dir, result);
        Assert.Contains("종료 코드 0", result);
    }

    [Fact]
    public async Task Timeout_kills_tree()
    {
        var watch = Stopwatch.StartNew();
        var r = await ProcessRunner.ShellAsync("ping -n 30 127.0.0.1", _dir, TimeSpan.FromSeconds(1), default);
        Assert.True(r.TimedOut);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString()); // ping (a child of cmd) died too: its pipe closed
    }

    [Fact]
    public async Task Output_is_capped()
    {
        var r = await ProcessRunner.RunAsync("cmd.exe", ["/d", "/c", "for /l %i in (1,1,2000) do @echo 0123456789"], _dir, TimeSpan.FromSeconds(20), default, maxOutputChars: 1000);
        Assert.False(r.TimedOut);
        Assert.Equal(0, r.ExitCode);
        Assert.True(r.Output.Length <= 1100, r.Output.Length.ToString());
    }
}
