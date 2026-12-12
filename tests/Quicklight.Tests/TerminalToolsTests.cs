using System.Diagnostics;
using System.Text.Json.Nodes;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs;
using Quicklight.Core.Docs.Formats.Code;

namespace Quicklight.Tests;

public class TerminalToolsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("ql-term-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>The confirmation card behind a real <see cref="PermissionGate"/>, as in the app.</summary>
    sealed class Card(bool answer) : IConsent
    {
        public List<ConsentRequest> Asked { get; } = [];
        public Task<bool> ConfirmAsync(ConsentRequest request, CancellationToken ct) { Asked.Add(request); return Task.FromResult(answer); }
    }

    readonly Card _card = new(true);
    readonly List<string> _autoApproved = [];

    TerminalTools Tools(PermissionLevel level) => new(new PermissionGate(_card, () => level, _autoApproved.Add), () => _dir, () => level);

    Task<string> Run(PermissionLevel level, string command) =>
        Tools(level).CallAsync("run_command", new JsonObject { ["command"] = command }, default);

    [Fact]
    public void Is_one_irreversible_tool_late_in_the_list()
    {
        var t = Tools(PermissionLevel.Read);
        Assert.Equal(80, ((IAgentTools)t).Priority);
        Assert.Equal(("run_command", ToolRisk.Irreversible, true), t.Tools.Select(x => (x.Name, x.Risk, x.AsksItself)).Single());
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
    public async Task Autonomous_sensitive_command_never_reaches_the_gate()
    {
        await Run(PermissionLevel.Autonomous, "echo x> made.txt & type .env");
        Assert.Empty(_card.Asked);
        Assert.Empty(_autoApproved); // nothing is reported as approved: nothing ran
    }

    [Fact]
    public async Task Other_levels_ask_the_gate_as_sensitive()
    {
        var result = await Run(PermissionLevel.Read, "echo x> made.txt & type .env");
        var asked = Assert.Single(_card.Asked);
        Assert.True(asked.Sensitive);
        Assert.Equal(ToolRisk.Irreversible, asked.Risk);
        Assert.True(File.Exists(Path.Combine(_dir, "made.txt"))); // allowed: it ran
        Assert.DoesNotContain("실행을 멈췄습니다", result);
    }

    [Fact]
    public async Task A_plain_command_asks_once_as_irreversible()
    {
        await Run(PermissionLevel.Read, "echo hi");
        var asked = Assert.Single(_card.Asked);
        Assert.False(asked.Sensitive);
        Assert.Equal(ToolRisk.Irreversible, asked.Risk);
    }

    [Fact]
    public async Task Autonomous_runs_a_plain_command_and_reports_it()
    {
        Assert.Contains("hi", await Run(PermissionLevel.Autonomous, "echo hi"));
        Assert.Empty(_card.Asked);
        Assert.Single(_autoApproved);
    }

    [Fact]
    public async Task The_card_shows_the_whole_command()
    {
        var command = "echo " + new string('a', 300) + " & echo tail-part";
        await Run(PermissionLevel.Read, command);
        Assert.Contains("& echo tail-part", Assert.Single(_card.Asked).Summary);

        var tooLong = await Run(PermissionLevel.Read, "echo " + new string('a', 4000));
        Assert.Contains("너무 깁니다", tooLong);
        Assert.Single(_card.Asked); // refused before asking
    }

    [Fact]
    public async Task A_declined_command_does_not_run()
    {
        var tools = new TerminalTools(new Card(false), () => _dir, () => PermissionLevel.Read);
        var result = await tools.CallAsync("run_command", new JsonObject { ["command"] = "echo x> made.txt" }, default);
        Assert.Contains("거절", result);
        Assert.False(File.Exists(Path.Combine(_dir, "made.txt")));
    }

    [Fact]
    public async Task A_run_copy_that_cannot_be_made_is_explained()
    {
        var tools = new TerminalTools(_card, () => throw new InvalidOperationException(RunCopy.TooBig), () => PermissionLevel.Read);
        var result = await tools.CallAsync("run_command", new JsonObject { ["command"] = "echo hi" }, default);
        Assert.Equal("오류: 폴더가 너무 커서 실행 사본을 만들 수 없습니다", result);
        Assert.Empty(_card.Asked);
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
    public void A_utf8_sequence_cut_at_the_limit_is_still_utf8()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("한글 출력");
        Assert.Equal("한글 출", ProcessRunner.Decode(bytes[..^2])); // "력" cut after its first byte
        Assert.Equal("한글 출력", ProcessRunner.Decode(bytes));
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
