using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Quicklight.Core;
using Quicklight.Core.Ai;

namespace Quicklight.Tests;

public class OpenRouterTests
{
    sealed class Capture(HttpStatusCode status, params string[] bodies) : HttpMessageHandler
    {
        public List<(string Url, string? Auth, JsonObject Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), (JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!));
            return new HttpResponseMessage(status) { Content = new StringContent(bodies[Math.Min(Requests.Count, bodies.Length) - 1], Encoding.UTF8, "application/json") };
        }
    }

    sealed class Look : IAgentTools
    {
        public IReadOnlyList<AgentTool> Tools { get; } = [new("look", "읽기", new JsonObject { ["type"] = "object" }, ToolRisk.Read)];
        public Task<string> CallAsync(string name, JsonObject args, CancellationToken ct) => Task.FromResult("결과");
        public string Describe(string name, JsonObject args) => name;
    }

    const string Done = """{"choices":[{"message":{"role":"assistant","content":"안녕하세요"}}]}""";

    static async Task<ChatMessage> Ask(Capture handler, RemoteModel? remote)
    {
        var store = new ConversationStore(null);
        using var session = new AiSession(store, [new Look()], null, handler, () => remote);
        return await session.AskAsync(store.Create(), "안녕", null, default);
    }

    [Fact]
    public async Task Asks_openrouter_with_the_key_and_model()
    {
        const string call = """{"choices":[{"message":{"role":"assistant","content":null,"reasoning_details":[{"type":"reasoning.encrypted","data":"x"}],"tool_calls":[{"id":"c1","type":"function","function":{"name":"look","arguments":"{}"}}]}}]}""";
        var handler = new Capture(HttpStatusCode.OK, call, Done);

        var reply = await Ask(handler, new RemoteModel("sk-test", "vendor/model"));

        Assert.Equal("안녕하세요", reply.Text);
        var (url, auth, body) = handler.Requests[0];
        Assert.Equal("https://openrouter.ai/api/v1/chat/completions", url);
        Assert.Equal("Bearer sk-test", auth);
        Assert.Equal("vendor/model", body["model"]!.GetValue<string>());
        Assert.Null(body["chat_template_kwargs"]); // llama-server's own switch
        Assert.DoesNotContain("only on this PC", body["messages"]![0]!["content"]!.GetValue<string>());
        var asked = handler.Requests[1].Body["messages"]!.AsArray()[^2]!;
        Assert.NotNull(asked["reasoning_details"]);
    }

    [Fact]
    public async Task Local_requests_carry_no_openrouter_fields()
    {
        var handler = new Capture(HttpStatusCode.OK, Done);

        await Ask(handler, null);

        var (url, auth, body) = handler.Requests[0];
        Assert.EndsWith("/v1/chat/completions", url);
        Assert.DoesNotContain("openrouter", url);
        Assert.Null(auth);
        Assert.Null(body["model"]);
        Assert.Contains("only on this PC", body["messages"]![0]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task Shows_why_openrouter_refused()
    {
        var reply = await Ask(new Capture(HttpStatusCode.Unauthorized, """{"error":{"code":401,"message":"No auth credentials found"}}"""), new RemoteModel("bad", "m"));

        Assert.True(reply.IsError);
        Assert.Equal("OpenRouter 오류 401: No auth credentials found", reply.Text);
    }

    [Fact]
    public async Task Without_a_key_nothing_is_sent()
    {
        var handler = new Capture(HttpStatusCode.OK, Done);

        var reply = await Ask(handler, new RemoteModel("", "m"));

        Assert.True(reply.IsError);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Openrouter_needs_no_local_model_only_a_key_and_a_model()
    {
        var s = new QuicklightSettings { AiProvider = "openrouter" };
        Assert.False(s.AiReady);
        s.OpenRouterKey = "stored";
        Assert.True(s.AiReady);
        s.AiEnabled = false;
        Assert.False(s.AiReady);
    }
}
