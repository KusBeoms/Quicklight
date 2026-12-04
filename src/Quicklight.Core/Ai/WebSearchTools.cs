using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Quicklight.Core.Everything;

namespace Quicklight.Core.Ai;

/// <summary>
/// Web search for Qutra through browper (https://github.com/KusBeoms/browper), a C++ MCP server that travels inside
/// Quicklight: no browser, nothing to install. It searches and reads the top pages; the model gives only search words,
/// so every page read is an address the search itself returned.
/// </summary>
public sealed class WebSearchTools(Func<bool> enabled, Func<string?>? server = null) : IAgentTools
{
    const string ToolName = "web_search";
    const string ExeResource = "Quicklight.browper.exe";
    const string NoticesResource = "Quicklight.browper.THIRD_PARTY_NOTICES.md";
    const string Failed = "오류: 웹 검색을 실행하지 못했습니다.";
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(40); // two search sites and the pages, 8 s each at most
    const int MaxChars = 4700; // under AiSession's limit for one tool result (5000)

    static readonly AgentTool Search = new(ToolName,
        "Search the web and read the top pages. Use it for anything that needs information from the web (news, facts, prices); never open a browser or a search URL to look something up.",
        new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["query"] = new JsonObject { ["type"] = "string", ["description"] = "Search words." },
                ["maxAge"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("1d", "7d", "1m", "1y"), ["description"] = "Only recent results." },
            },
            ["required"] = new JsonArray("query"),
        }, ReadOnly: true);

    // Offered even when it cannot work: the model then says why instead of looking for another way.
    public IReadOnlyList<AgentTool> Tools => enabled() ? [Search] : [];

    public int Priority => 0;

    public string Describe(string name, JsonObject args) => "웹 검색";

    public async Task<string> CallAsync(string name, JsonObject args, CancellationToken ct)
    {
        if (args["query"] is not JsonValue q || !q.TryGetValue<string>(out var query) || string.IsNullOrWhiteSpace(query)) return "오류: 'query'가 필요합니다.";
        var call = new JsonObject { ["query"] = query, ["maxChars"] = MaxChars };
        if (args["maxAge"] is JsonValue a && a.TryGetValue<string>(out var age) && age is "1d" or "7d" or "1m" or "1y") call["maxAge"] = age;

        Process process;
        try
        {
            if ((server ?? Extract)() is not { } exe) return "오류: 이 빌드에는 웹 검색이 들어 있지 않습니다.";
            var utf8 = new UTF8Encoding(false);
            process = Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
                WorkingDirectory = Environment.SystemDirectory,
            }) ?? throw new InvalidOperationException("browper did not start");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Error("web search did not start", ex);
            return Failed + " " + ex.Message; // e.g. Windows blocking an unsigned program
        }

        using var _ = process;
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            // Killing the process ends the pending read; a token alone does not interrupt a pipe read.
            using var kill = timeout.Token.Register(() => Kill(process));
            var result = await ExchangeAsync(process.StandardInput, process.StandardOutput, call);
            ct.ThrowIfCancellationRequested();
            if (result is not null) return result;
            if (timeout.IsCancellationRequested) return "오류: 웹 검색이 너무 오래 걸려 중단했습니다.";
            Kill(process);
            Log.Error($"browper gave no answer: {await errors}");
            return Failed;
        }
        catch (IOException) when (!ct.IsCancellationRequested) // the process ended while we were writing
        {
            return Failed;
        }
        finally { Kill(process); }
    }

    static void Kill(Process p)
    {
        try { p.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>The embedded browper.exe on disk, written when missing or different; null in a build without it.</summary>
    static string? Extract()
    {
        var assembly = typeof(WebSearchTools).Assembly;
        if (assembly.GetManifestResourceInfo(ExeResource) is null) return null;
        var bytes = EverythingBootstrap.ReadResource(ExeResource);
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quicklight", "browper");
        // Named by content: a new version never has to overwrite one that is running.
        var exe = Path.Combine(dir, $"browper-{Convert.ToHexString(SHA256.HashData(bytes))[..12]}.exe");
        if (File.Exists(exe) && File.ReadAllBytes(exe).AsSpan().SequenceEqual(bytes)) return exe;

        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir, "browper-*.exe"))
        {
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        File.WriteAllBytes(exe, bytes);
        if (assembly.GetManifestResourceInfo(NoticesResource) is not null)
            File.WriteAllBytes(Path.Combine(dir, "THIRD_PARTY_NOTICES.md"), EverythingBootstrap.ReadResource(NoticesResource));
        return exe;
    }

    /// <summary>MCP over stdio: initialize, then one tools/call. Null when the server's output ends without an answer.</summary>
    internal static async Task<string?> ExchangeAsync(TextWriter input, TextReader output, JsonObject arguments)
    {
        async Task Send(JsonObject message)
        {
            message["jsonrpc"] = "2.0";
            await input.WriteAsync(message.ToJsonString() + "\n");
            await input.FlushAsync();
        }

        async Task<JsonObject?> Receive(int id)
        {
            while (await output.ReadLineAsync() is { } line)
            {
                try
                {
                    // Other lines are notifications or logs.
                    if (JsonNode.Parse(line) is JsonObject o && o["id"] is JsonValue v && v.TryGetValue<int>(out var got) && got == id && o["method"] is null) return o;
                }
                catch (JsonException) { }
            }
            return null;
        }

        await Send(new JsonObject
        {
            ["id"] = 1, ["method"] = "initialize",
            ["params"] = new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "quicklight", ["version"] = "1" } },
        });
        if (await Receive(1) is null) return null;
        await Send(new JsonObject { ["method"] = "notifications/initialized" });
        await Send(new JsonObject { ["id"] = 2, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = ToolName, ["arguments"] = arguments.DeepClone() } });
        if (await Receive(2) is not { } response) return null;

        if (response["error"] is { } error) return "오류: " + error["message"]?.GetValue<string>();
        // browper's own error texts already start with "오류:".
        return string.Join("\n", (response["result"]?["content"] as JsonArray ?? []).Select(c => c?["text"]?.GetValue<string>()).Where(s => s is not null));
    }
}
