using System.Text.Json.Nodes;
using Quicklight.Core.Ai;

namespace Quicklight.Tests;

public class WebSearchToolsTests
{
    [Fact]
    public void Offered_read_only_and_first_unless_switched_off()
    {
        var on = new WebSearchTools(() => true);
        Assert.True(Assert.Single(on.Tools).ReadOnly);
        Assert.Equal(0, on.Priority);
        Assert.Empty(new WebSearchTools(() => false).Tools);
    }

    [Fact]
    public async Task A_build_without_the_server_or_one_that_cannot_start_says_so()
    {
        var args = new JsonObject { ["query"] = "날씨" };
        Assert.Equal("오류: 이 빌드에는 웹 검색이 들어 있지 않습니다.", await new WebSearchTools(() => true, () => null).CallAsync("web_search", args, default));
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".exe");
        Assert.StartsWith("오류: 웹 검색을 실행하지 못했습니다.", await new WebSearchTools(() => true, () => missing).CallAsync("web_search", args, default));
        Assert.StartsWith("오류", await new WebSearchTools(() => true).CallAsync("web_search", new JsonObject(), default));
    }

    [Fact]
    public async Task Exchange_skips_other_lines_and_returns_the_text()
    {
        var output = new StringReader(
            "starting\n" +
            """{"jsonrpc":"2.0","id":1,"result":{}}""" + "\n" +
            """{"jsonrpc":"2.0","method":"notifications/message","params":{}}""" + "\n" +
            """{"jsonrpc":"2.0","id":2,"result":{"content":[{"type":"text","text":"[1] 날씨"}]}}""" + "\n");
        var input = new StringWriter();
        Assert.Equal("[1] 날씨", await WebSearchTools.ExchangeAsync(input, output, new JsonObject { ["query"] = "날씨" }));
        Assert.Contains("\"web_search\"", input.ToString());
    }

    [Fact]
    public async Task Exchange_reports_errors_and_an_early_end()
    {
        var failed = new StringReader("""{"id":1,"result":{}}""" + "\n" + """{"id":2,"error":{"code":-32602,"message":"unknown tool"}}""");
        Assert.Equal("오류: unknown tool", await WebSearchTools.ExchangeAsync(new StringWriter(), failed, new JsonObject()));
        Assert.Null(await WebSearchTools.ExchangeAsync(new StringWriter(), new StringReader(""), new JsonObject()));
    }
}
