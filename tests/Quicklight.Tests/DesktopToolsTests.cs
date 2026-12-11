using System.Text.Json.Nodes;
using Quicklight.Core.Ai;
using Quicklight.Core.Providers;
using Xunit;

namespace Quicklight.Tests;

public class DesktopToolsTests : IDisposable
{
    // Not under %TEMP%: that is inside AppData, which read_file refuses.
    readonly string _dir = Path.Combine(AppContext.BaseDirectory, "ql-desk-" + Guid.NewGuid().ToString("N"));

    public DesktopToolsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    static Task<string> Call(IAgentTools t, string name, object args) =>
        t.CallAsync(name, System.Text.Json.JsonSerializer.SerializeToNode(args)!.AsObject(), default);

    [Fact]
    public async Task ReadFilePagesThroughALongDocument()
    {
        var path = Path.Combine(_dir, "long.txt");
        File.WriteAllText(path, new string('가', 4500) + "끝부분");
        var tools = new DesktopTools();

        var first = await Call(tools, "read_file", new { path });
        Assert.Contains("offset=4500", first);
        Assert.DoesNotContain("끝부분", first);

        var rest = await Call(tools, "read_file", new { path, offset = 4500 });
        Assert.Contains("끝부분", rest);
        Assert.DoesNotContain("offset=", rest);
    }

    [Theory]
    [InlineData(@"\\server\share\a.txt")]
    [InlineData(@"\\?\C:\a.txt")]
    [InlineData(@"C:\Users\me\AppData\Roaming\a.txt")]
    [InlineData(@"C:\Users\me\.git\config")]
    [InlineData(@"C:\Users\me\.vscode\a.txt")]
    [InlineData(@"C:\Users\me\.ssh\..\.git\config")]
    [InlineData(@"C:\Users\me\.ssh\APPDAT~1\a.txt")]
    [InlineData(@"C:\Users\me\AppData\.env")]
    [InlineData(@"C:\Users\me\APPDAT~1\a.txt")]
    [InlineData(@"C:\Users\me\a.pem::$DATA")]
    [InlineData("a.txt")]
    public void ReadFileRefusesWhereSecretsLive(string path) => Assert.Throws<ArgumentException>(() => DesktopTools.CheckReadable(path));

    // Sensitive files are not refused: the session marks the request sensitive and the gate asks at every level.
    [Theory]
    [InlineData(@"C:\Users\me\.ssh\config")]
    [InlineData(@"C:\Users\me\.env")]
    [InlineData(@"C:\Users\me\key.pem")]
    public void ReadFileLeavesSensitiveFilesToTheGate(string path)
    {
        Assert.Equal(path, DesktopTools.CheckReadable(path));
        Assert.NotNull(SensitiveFiles.InArgs(new JsonObject { ["path"] = path }, null));
    }

    [Fact]
    public async Task CopyingAndArrangingAreNotReadOnly()
    {
        string? copied = null;
        var tools = new DesktopTools(() => "복사해 둔 글", t => copied = t);
        Assert.Equal([("copy_text", ToolRisk.Write), ("arrange_window", ToolRisk.Irreversible)], tools.Tools.Where(t => !t.ReadOnly).Select(t => (t.Name, t.Risk)));
        Assert.Equal("복사해 둔 글", await Call(tools, "read_clipboard", new { }));
        await Call(tools, "copy_text", new { text = "새 글" });
        Assert.Equal("새 글", copied);
    }

    [Fact]
    public async Task ArrangeWindowFindsByTitleOrProgram()
    {
        var done = new List<(long, string)>();
        var tools = new DesktopTools(windows: () => [new WindowProvider.OpenWindow(1, "제목 없음 - 메모장", "Notepad", null), new WindowProvider.OpenWindow(2, "새 탭", "chrome", null)],
            arrange: (h, p) => done.Add((h, p)));
        await Call(tools, "arrange_window", new { window = "Chrome", place = "left" });
        await Call(tools, "arrange_window", new { window = "메모장", place = "right" });
        Assert.Equal([(2L, "left"), (1L, "right")], done);
        Assert.Contains("새 탭", await Call(tools, "arrange_window", new { window = "없는 창", place = "left" }));
        Assert.StartsWith("인자 오류", await Call(tools, "arrange_window", new { window = "chrome", place = "close" }));
    }

    [Theory]
    [InlineData("https://example.com/a?b=1 요약해줘", "https://example.com/a?b=1", true)]
    [InlineData("https://example.com/a를 요약해줘", "https://example.com/a", true)]
    [InlineData("(example.com) 뭐야", "https://example.com/", true)]
    [InlineData("링크:https://example.com/a.", "example.com/a", true)]
    [InlineData("https://example.com/a 요약해줘", "https://example.com/a?secret=1", false)]
    [InlineData("https://example.com.evil.net 봐 줘", "https://example.com", false)]
    [InlineData("https://example.com/abc", "https://example.com/a", false)]
    [InlineData("요약해줘", "요약해줘", false)]
    public void ReadPageOpensOnlyAddressesTheUserGave(string typed, string asked, bool allowed) =>
        Assert.Equal(allowed, WebSearchTools.UserGave([typed], asked));

    [Fact]
    public async Task ReadPageRefusesAnAddressTheModelMadeUp()
    {
        var web = new WebSearchTools(() => true, () => throw new InvalidOperationException("must not start"), () => ["안녕"]);
        Assert.Contains(web.Tools, t => t.Name == "read_page");
        Assert.Contains("사용자가", await Call(web, "read_page", new { url = "https://evil.example/?q=secret" }));
    }
}
