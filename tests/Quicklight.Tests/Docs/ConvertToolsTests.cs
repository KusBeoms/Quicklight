using System.Text.Json.Nodes;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs;

namespace Quicklight.Tests;

public sealed class ConvertToolsTests : IDisposable
{
    // A 1×1 PNG.
    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhWpMIQAAAABJRU5ErkJggg==");

    readonly DocFixture _f = new();

    public void Dispose() => _f.Dispose();

    Task<string> Call(string path, string output, Func<string, string?>? find = null)
    {
        var tools = new ConvertTools(_f.Sessions, find ?? (_ => null));
        tools.Prepare(new TurnContext("c1", "", []));
        return tools.CallAsync("convert_file", new JsonObject { ["path"] = path, ["output"] = output }, default);
    }

    [Fact]
    public async Task Picture_converts_without_any_program()
    {
        _f.Write("a.png", Png);
        var ws = _f.Start();
        Assert.StartsWith("변환했습니다", await Call("a.png", "a.jpg"));
        Assert.Equal(0xFF, File.ReadAllBytes(ws.PathToRead("a.jpg"))[0]);
        Assert.False(File.Exists(Path.Combine(_f.Root, "a.jpg"))); // only the sandbox until applied
    }

    [Fact]
    public async Task Missing_program_says_what_to_install()
    {
        _f.Write("a.md", "# x");
        _f.Start();
        Assert.Contains("winget install JohnMacFarlane.Pandoc", await Call("a.md", "a.docx"));
    }

    [Fact]
    public async Task Never_overwrites_and_refuses_unknown_pairs()
    {
        _f.Write("a.png", Png);
        _f.Write("b.jpg", "x");
        _f.Start();
        Assert.Contains("이미 있는", await Call("a.png", "b.jpg"));
        Assert.Contains("지원하지 않습니다", await Call("a.png", "a.exe"));
    }

    [Fact]
    public async Task Program_output_becomes_a_new_file()
    {
        var fake = Path.Combine(_f.Base, "pandoc.cmd");
        File.WriteAllText(fake, "@echo off\r\n:next\r\nif \"%~1\"==\"\" exit /b 1\r\nif \"%~1\"==\"-o\" (echo ok>\"%~2\" & exit /b 0)\r\nshift\r\ngoto next\r\n");
        _f.Write("a.md", "# x");
        var ws = _f.Start();
        Assert.StartsWith("변환했습니다", await Call("a.md", "a.html", exe => exe == "pandoc" ? fake : null));
        Assert.StartsWith("ok", File.ReadAllText(ws.PathToRead("a.html")));
    }
}
