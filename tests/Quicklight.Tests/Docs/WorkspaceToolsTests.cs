using System.Text.Json.Nodes;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs;

namespace Quicklight.Tests;

public class WorkspaceToolsTests : IDisposable
{
    readonly string _base = Path.Combine(Path.GetTempPath(), "ql-wst-" + Guid.NewGuid().ToString("N"));
    string RootDir => Path.Combine(_base, "root");

    public WorkspaceToolsTests() => Directory.CreateDirectory(RootDir);
    public void Dispose() => Directory.Delete(_base, true);

    sealed class Consent(bool answer) : IConsent
    {
        public List<ConsentRequest> Requests { get; } = [];
        public Task<bool> ConfirmAsync(ConsentRequest request, CancellationToken ct) { Requests.Add(request); return Task.FromResult(answer); }
    }

    // Never the real sandbox folder or recycle bin: a temp base and a plain delete.
    (WorkspaceTools Tools, EditSessions Sessions, Consent Consent) Create(bool answer = true)
    {
        var sessions = new EditSessions(Path.Combine(_base, "sb"), _base, File.Delete);
        var consent = new Consent(answer);
        var tools = new WorkspaceTools(sessions, consent);
        tools.Prepare(new TurnContext("c1", "고쳐 줘", []));
        return (tools, sessions, consent);
    }

    static Task<string> Call(WorkspaceTools t, string name, JsonObject? args = null) => t.CallAsync(name, args ?? [], default);

    async Task<(WorkspaceTools, EditSessions, Consent)> Started()
    {
        var x = Create();
        Assert.Contains("시작", await Call(x.Tools, "start_edit_mode", new() { ["folder"] = RootDir }));
        return x;
    }

    [Fact]
    public void Only_start_visible_without_workspace()
    {
        var (tools, _, _) = Create();
        Assert.Equal(["start_edit_mode"], tools.Tools.Select(t => t.Name));
    }

    [Fact]
    public async Task Relative_paths_after_start()
    {
        var (tools, sessions, _) = await Started();
        Assert.NotNull(sessions.For("c1"));
        Assert.DoesNotContain("start_edit_mode", tools.Tools.Select(t => t.Name));
        Assert.Contains("ws_list", tools.Tools.Select(t => t.Name));
        Assert.Equal(sessions.For("c1")!.Root, tools.PathBase);

        await Call(tools, "ws_create", new() { ["path"] = "a/b.txt", ["text"] = "안녕" });
        var list = await Call(tools, "ws_list", new() { ["recursive"] = true });

        Assert.StartsWith("기준: root\n", list);
        Assert.Contains(@"a\b.txt", list);
        Assert.False(File.Exists(Path.Combine(RootDir, "a", "b.txt")));
        Assert.Contains("안녕", await Call(tools, "ws_read", new() { ["path"] = "a/b.txt" }));
    }

    [Fact]
    public async Task Finish_apply_writes_original()
    {
        File.WriteAllText(Path.Combine(RootDir, "a.txt"), "old");
        var (tools, sessions, consent) = await Started();
        await Call(tools, "ws_write_text", new() { ["path"] = "a.txt", ["text"] = "new" });
        Assert.Equal("old", File.ReadAllText(Path.Combine(RootDir, "a.txt")));
        Assert.Contains("+new", await Call(tools, "ws_diff"));

        var result = await Call(tools, "ws_finish", new() { ["mode"] = "apply" });

        Assert.Equal("new", File.ReadAllText(Path.Combine(RootDir, "a.txt")));
        Assert.Equal(ToolRisk.Irreversible, consent.Requests[^1].Risk);
        Assert.Null(sessions.For("c1"));
        Assert.Contains("반영", result);
        Assert.Equal(["start_edit_mode"], tools.Tools.Select(t => t.Name));
    }

    [Fact]
    public async Task Finish_discard_leaves_original()
    {
        File.WriteAllText(Path.Combine(RootDir, "a.txt"), "old");
        var (tools, sessions, consent) = await Started();
        var sandbox = sessions.For("c1")!.Sandbox;
        await Call(tools, "ws_write_text", new() { ["path"] = "a.txt", ["text"] = "new" });

        await Call(tools, "ws_finish", new() { ["mode"] = "discard" });

        Assert.Equal("old", File.ReadAllText(Path.Combine(RootDir, "a.txt")));
        Assert.Equal(ToolRisk.Write, consent.Requests[^1].Risk);
        Assert.False(Directory.Exists(sandbox));
        Assert.Null(sessions.For("c1"));
    }

    [Fact]
    public async Task Delete_is_irreversible_risk()
    {
        var (tools, _, _) = await Started();
        Assert.Equal(ToolRisk.Irreversible, tools.Tools.Single(t => t.Name == "ws_delete").Risk);
        Assert.True(tools.Tools.Single(t => t.Name == "ws_finish").AsksItself);
        Assert.Equal(ToolRisk.Read, tools.Tools.Single(t => t.Name == "ws_read").Risk);
    }

    [Fact]
    public async Task Declined_finish_changes_nothing()
    {
        File.WriteAllText(Path.Combine(RootDir, "a.txt"), "old");
        var (tools, sessions, _) = Create(answer: true);
        await Call(tools, "start_edit_mode", new() { ["folder"] = RootDir });
        await Call(tools, "ws_write_text", new() { ["path"] = "a.txt", ["text"] = "new" });
        var no = new WorkspaceTools(sessions, new Consent(false));
        no.Prepare(new TurnContext("c1", "", []));

        Assert.Contains("거절", await Call(no, "ws_finish", new() { ["mode"] = "apply" }));
        Assert.Equal("old", File.ReadAllText(Path.Combine(RootDir, "a.txt")));
        Assert.NotNull(sessions.For("c1"));
    }

    [Fact]
    public async Task Start_refuses_a_sensitive_folder_without_asking()
    {
        var ssh = Directory.CreateDirectory(Path.Combine(RootDir, ".ssh")).FullName;
        var (tools, sessions, consent) = Create();

        var result = await Call(tools, "start_edit_mode", new() { ["folder"] = ssh });

        Assert.Contains("민감", result);
        Assert.Empty(consent.Requests);
        Assert.Null(sessions.For("c1"));
    }

    [Fact]
    public async Task Workspaces_are_per_conversation_and_changes_are_announced()
    {
        var (tools, sessions, _) = Create();
        var changed = new List<string>();
        sessions.Changed += changed.Add;
        await Call(tools, "start_edit_mode", new() { ["folder"] = RootDir });
        await Call(tools, "ws_create", new() { ["path"] = "n.txt" });

        tools.Prepare(new TurnContext("c2", "", []));

        Assert.Equal(["start_edit_mode"], tools.Tools.Select(t => t.Name));
        Assert.Null(tools.PathBase);
        Assert.Equal(["c1", "c1"], changed);
    }
}
