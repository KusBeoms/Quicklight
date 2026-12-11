using Quicklight.Core.Ai;

namespace Quicklight.Tests;

public class PermissionTests
{
    sealed class Ui : IConsent
    {
        public List<ConsentRequest> Asked { get; } = [];
        public Task<bool> ConfirmAsync(ConsentRequest request, CancellationToken ct) { Asked.Add(request); return Task.FromResult(false); }
    }

    [Theory]
    [InlineData(PermissionLevel.Manual, ToolRisk.Read, true)]
    [InlineData(PermissionLevel.Read, ToolRisk.Read, false)]
    [InlineData(PermissionLevel.Read, ToolRisk.Write, true)]
    [InlineData(PermissionLevel.Auto, ToolRisk.Write, false)]
    [InlineData(PermissionLevel.Auto, ToolRisk.Irreversible, true)]
    [InlineData(PermissionLevel.Autonomous, ToolRisk.Irreversible, false)]
    public void Levels(PermissionLevel l, ToolRisk r, bool asks) => Assert.Equal(asks, Permission.NeedsConsent(l, r, sensitive: false));

    [Theory]
    [InlineData(PermissionLevel.Read)]
    [InlineData(PermissionLevel.Autonomous)]
    public void Sensitive_always_asks(PermissionLevel l) => Assert.True(Permission.NeedsConsent(l, ToolRisk.Read, sensitive: true));

    [Fact]
    public async Task Gate_reports_auto_approved_irreversible()
    {
        var ui = new Ui();
        var notices = new List<string>();
        var gate = new PermissionGate(ui, () => PermissionLevel.Autonomous, notices.Add);

        Assert.True(await gate.ConfirmAsync(new("창 닫기", ToolRisk.Irreversible), default));

        Assert.Empty(ui.Asked);
        Assert.Equal(["창 닫기"], notices);
    }

    [Fact]
    public async Task Gate_does_not_report_auto_approved_write()
    {
        var ui = new Ui();
        var notices = new List<string>();
        var gate = new PermissionGate(ui, () => PermissionLevel.Autonomous, notices.Add);

        Assert.True(await gate.ConfirmAsync(new("타이머", ToolRisk.Write), default));

        Assert.Empty(ui.Asked);
        Assert.Empty(notices);
    }

    [Fact]
    public async Task Gate_asks_the_ui_when_the_level_needs_it()
    {
        var ui = new Ui();
        var gate = new PermissionGate(ui, () => PermissionLevel.Autonomous);

        Assert.False(await gate.ConfirmAsync(new(".env 읽기", ToolRisk.Read, Sensitive: true), default));

        Assert.True(Assert.Single(ui.Asked).Sensitive);
    }

    [Fact]
    public void Tools_carry_the_risk_table()
    {
        var tools = new IAgentTools[] { new LauncherTools(), new DesktopTools(), new FileOrganizerTools(new Ui()), new WebSearchTools(() => true, userTexts: () => []) }
            .SelectMany(s => s.Tools).ToDictionary(t => t.Name, t => (t.Risk, t.AsksItself));
        var expected = new Dictionary<string, (ToolRisk, bool)>
        {
            ["system_info"] = (ToolRisk.Read, false), ["process_status"] = (ToolRisk.Read, false), ["list_timers"] = (ToolRisk.Read, false),
            ["set_timer"] = (ToolRisk.Write, false), ["set_reminder"] = (ToolRisk.Write, false), ["cancel_timer"] = (ToolRisk.Irreversible, false),
            ["system_control"] = (ToolRisk.Write, true),
            ["read_file"] = (ToolRisk.Read, false), ["read_clipboard"] = (ToolRisk.Read, false), ["copy_text"] = (ToolRisk.Write, false),
            ["arrange_window"] = (ToolRisk.Irreversible, false),
            ["list_folder"] = (ToolRisk.Read, false), ["organize"] = (ToolRisk.Write, true), ["undo_last_organize"] = (ToolRisk.Write, true),
            ["web_search"] = (ToolRisk.Read, false), ["read_page"] = (ToolRisk.Read, false),
        };
        Assert.Equal(expected.OrderBy(x => x.Key), tools.OrderBy(x => x.Key));
    }

    [Fact]
    public void Unknown_setting_is_read() => Assert.Equal(PermissionLevel.Read, Permission.Parse("whatever"));

    [Theory]
    [InlineData(PermissionLevel.Manual)]
    [InlineData(PermissionLevel.Read)]
    [InlineData(PermissionLevel.Auto)]
    [InlineData(PermissionLevel.Autonomous)]
    public void Name_round_trips(PermissionLevel l) => Assert.Equal(l, Permission.Parse(Permission.Name(l)));
}
