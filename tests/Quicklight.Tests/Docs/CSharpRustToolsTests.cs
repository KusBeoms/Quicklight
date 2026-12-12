using Quicklight.Core.Ai;
using Quicklight.Core.Docs.Formats.Code;
using static Quicklight.Tests.DocFixture;

namespace Quicklight.Tests;

/// <summary>cs_ and rs_ tools. No real dotnet, cargo or rustc is started: the finder is faked with .cmd files in the temp folder, or the card is declined.</summary>
public class CSharpRustToolsTests : IDisposable
{
    readonly DocFixture _f = new();

    public void Dispose() => _f.Dispose();

    sealed class Card(bool answer) : IConsent
    {
        public List<ConsentRequest> Asked { get; } = [];
        public Task<bool> ConfirmAsync(ConsentRequest request, CancellationToken ct) { Asked.Add(request); return Task.FromResult(answer); }
    }

    string Cmd(string name, params string[] lines)
    {
        var path = Path.Combine(_f.Base, name);
        File.WriteAllText(path, "@echo off\r\n" + string.Join("\r\n", lines) + "\r\n");
        return path;
    }

    static CSharpTools Cs(Card card, string? dotnet) => new(card, () => PermissionLevel.Auto, name => name == "dotnet" ? dotnet : null);

    static RustTools Rs(Card card, string? cargo, string? rustc) =>
        new(card, () => PermissionLevel.Auto, name => name == "cargo" ? cargo : name == "rustc" ? rustc : null);

    [Fact]
    public void Tool_lists_and_the_risk_of_a_check_that_builds()
    {
        Assert.Equal(["cs_read", "cs_replace_lines", "cs_insert", "cs_find_replace", "cs_check", "cs_run"], new CSharpTools().Tools.Select(t => t.Name));
        Assert.Equal(["rs_read", "rs_replace_lines", "rs_insert", "rs_find_replace", "rs_check", "rs_run"], new RustTools().Tools.Select(t => t.Name));
        foreach (var tool in new CSharpTools().Tools.Concat(new RustTools().Tools).Where(t => t.Name.EndsWith("_check") || t.Name.EndsWith("_run")))
            Assert.Equal((ToolRisk.Irreversible, true), (tool.Risk, tool.AsksItself));
    }

    [Fact]
    public async Task Finds_nearest_csproj()
    {
        _f.Write("Top.csproj", "<Project/>");
        _f.Write(@"src\app\App.csproj", "<Project/>");
        _f.Write(@"src\app\Models\A.cs", "class A {}");
        _f.Write(@"other\B.cs", "class B {}");
        var ws = _f.Start();
        var card = new Card(false);
        var cs = Cs(card, @"C:\dotnet-fake\dotnet.exe");

        await Call(cs, "cs_check", ws, new { path = @"src\app\Models\A.cs" });
        await Call(cs, "cs_run", ws, new { path = @"other\B.cs", args = "one two" });

        var artifacts = Path.Combine(ws.Sandbox, "artifacts");
        Assert.Contains($@"C:\dotnet-fake\dotnet.exe build .\src\app\App.csproj --nologo -v q --artifacts-path {artifacts}", card.Asked[0].Summary);
        Assert.Contains($@"C:\dotnet-fake\dotnet.exe run --project .\Top.csproj --artifacts-path {artifacts} -- one two", card.Asked[1].Summary);
        Assert.All(card.Asked, a => Assert.Equal(ToolRisk.Irreversible, a.Risk));
        Assert.Contains("프로젝트가 정한 코드", card.Asked[0].Summary);
    }

    [Fact]
    public async Task Without_a_csproj_or_dotnet_it_says_so()
    {
        _f.Write("A.cs", "class A {}");
        var ws = _f.Start();
        var card = new Card(true);

        foreach (var tool in new[] { "cs_check", "cs_run" })
        {
            Assert.Contains("프로젝트 파일(.csproj)이 필요합니다", await Call(Cs(card, @"C:\x\dotnet.exe"), tool, ws, new { path = "A.cs" }));
            Assert.Contains(CSharpTools.NoDotnet, await Call(Cs(card, null), tool, ws, new { path = "A.cs" }));
        }
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task Parses_msbuild_error_line()
    {
        _f.Write("p.csproj", "<Project/>");
        _f.Write("Program.cs", "x");
        var ws = _f.Start();
        var run = RunCopy.Dir(ws);
        var line = $"echo {run}\\Program.cs(3,9): error CS1002: ; expected [{run}\\p.csproj]";
        var dotnet = Cmd("dotnet.cmd", line, line, "echo SOURCES %RestoreSources%", "echo ARTIFACTS %ArtifactsPath%", "exit /b 1");

        var r = await Call(Cs(new Card(true), dotnet), "cs_check", ws, new { path = "Program.cs" });

        Assert.Contains("\nProgram.cs:3:9: error CS1002: ; expected\n", r);
        Assert.Equal(r.IndexOf("CS1002", StringComparison.Ordinal), r.LastIndexOf("CS1002", StringComparison.Ordinal)); // MSBuild prints it twice
        // restore never downloads: its only source is an empty folder
        Assert.Contains("SOURCES " + Path.Combine(ws.Sandbox, "nuget-offline"), r);
        // dotnet run finds the program only with the variable too: without it the original's bin is started
        Assert.Contains("ARTIFACTS " + Path.Combine(ws.Sandbox, "artifacts"), r);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(ws.Sandbox, "nuget-offline")));
    }

    [Fact]
    public async Task A_dotnet_build_starts_from_an_empty_output_folder()
    {
        _f.Write("p.csproj", "<Project/>");
        _f.Write("Program.cs", "x");
        var ws = _f.Start();
        var old = Path.Combine(ws.Sandbox, "artifacts", "obj", "old.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.WriteAllText(old, "x"); // MSBuild would take it as up to date after an undo gives a source its older time back

        await Call(Cs(new Card(true), Cmd("dotnet.cmd", "echo ok")), "cs_run", ws, new { path = "Program.cs" });

        Assert.False(File.Exists(old));
    }

    [Fact]
    public async Task A_dotnet_build_writes_into_no_folder_of_the_original()
    {
        var originals = new[] { @"p\bin\custom\app.dll", @"p\obj\x.txt", @"p\build\Own.props", @"p\dist\d.txt", @"bin\root.txt" };
        foreach (var f in originals) _f.Write(f, "original");
        _f.Write(@"p\p.csproj", "<Project/>");
        _f.Write(@"p\Program.cs", "x");
        var ws = _f.Start();
        // What a project's own OutputPath, OutDir or IntermediateOutputPath would do: write under these names, whatever we ask.
        var dotnet = Cmd("dotnet.cmd", "for %%D in (p\\bin\\custom p\\obj p\\build p\\dist bin) do (mkdir %%D 2>nul & echo built> %%D\\app.dll & echo built> %%D\\x.txt)",
            "type p\\build\\Own.props");

        var r = await Call(Cs(new Card(true), dotnet), "cs_check", ws, new { path = @"p\Program.cs" });

        Assert.Contains("original", r); // what the project reads from build\ is there
        foreach (var f in originals) Assert.Equal("original", File.ReadAllText(Path.Combine(_f.Root, f)));
        Assert.Equal(originals.Length + 2, Directory.GetFiles(_f.Root, "*", SearchOption.AllDirectories).Length);

        // the next ordinary run copy links them again, and takes the build's files with it
        var run = RunCopy.Materialize(ws);
        Assert.True(new DirectoryInfo(Path.Combine(run, @"p\bin")).Attributes.HasFlag(FileAttributes.ReparsePoint));
        foreach (var f in originals) Assert.Equal("original", File.ReadAllText(Path.Combine(_f.Root, f)));
    }

    [Fact]
    public void A_copy_with_its_own_outputs_skips_cargos_target_and_copies_another_one()
    {
        _f.Write(@"rust\target\CACHEDIR.TAG", "x");
        _f.Write(@"Models\target\A.cs", "class A {}");
        _f.Write(@"node_modules\a.js", "1");
        var ws = _f.Start();
        RunCopy.Materialize(ws);

        var run = RunCopy.Materialize(ws, out _, ownOutputs: true);

        Assert.False(Directory.Exists(Path.Combine(run, @"rust\target")));
        Assert.False(new DirectoryInfo(Path.Combine(run, @"Models\target")).Attributes.HasFlag(FileAttributes.ReparsePoint));
        Assert.True(File.Exists(Path.Combine(run, @"Models\target\A.cs")));
        Assert.True(new DirectoryInfo(Path.Combine(run, "node_modules")).Attributes.HasFlag(FileAttributes.ReparsePoint));
        Assert.True(File.Exists(Path.Combine(_f.Root, @"rust\target\CACHEDIR.TAG")));
    }

    [Fact]
    public async Task Sources_the_command_does_not_name_are_looked_at_for_sensitive_files()
    {
        _f.Write("p.csproj", "<Project/>");
        _f.Write("A.cs", "class A {}");
        _f.Write("Program.cs", "File.ReadAllText(@\"C:\\Users\\x\\.ssh\\id_rsa\");");
        _f.Write(@"r\Cargo.toml", "[package]");
        _f.Write(@"r\src\lib.rs", "pub fn a() {}");
        _f.Write(@"r\src\main.rs", "fn main() { std::fs::read(\"~/.aws/credentials\"); }");
        var ws = _f.Start();
        var card = new Card(true);
        var cs = new CSharpTools(card, () => PermissionLevel.Autonomous, _ => @"C:\x\dotnet.exe");
        var rs = new RustTools(card, () => PermissionLevel.Autonomous, _ => @"C:\x\cargo.exe");

        foreach (var tool in new[] { "cs_check", "cs_run" })
            Assert.Contains("실행을 멈췄습니다", await Call(cs, tool, ws, new { path = "A.cs" }));
        foreach (var tool in new[] { "rs_check", "rs_run" })
            Assert.Contains("실행을 멈췄습니다", await Call(rs, tool, ws, new { path = @"r\src\lib.rs" }));
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task Vswhere_is_asked_for_any_product_with_the_cpp_compiler()
    {
        var found = Cmd("VsDevCmd.bat", "rem");
        var asked = Path.Combine(_f.Base, "asked.txt");
        var vswhere = Cmd("vswhere.cmd", $"echo %*> \"{asked}\"", $"echo {found}");

        Assert.Equal(found, await Task.Run(() => Toolchain.VsDevCmd(vswhere)));
        Assert.Contains("-latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find", File.ReadAllText(asked));
    }

    [Fact]
    public async Task Rust_uses_cargo_when_present()
    {
        _f.Write(@"app\Cargo.toml", "[package]");
        _f.Write(@"app\src\main.rs", "fn main() {}");
        _f.Write("single.rs", "fn main() {}");
        var ws = _f.Start();
        var cargo = Cmd("cargo.cmd", "echo ARGS %*", "echo TARGET %CARGO_TARGET_DIR%", "echo AUTO %RUSTUP_AUTO_INSTALL%");
        var card = new Card(true);
        var rs = Rs(card, cargo, @"C:\rust-fake\rustc.exe");

        var check = await Call(rs, "rs_check", ws, new { path = @"app\src\main.rs" });
        var run = await Call(rs, "rs_run", ws, new { path = @"app\src\main.rs", args = "x" });
        var single = await Call(Rs(new Card(false), cargo, @"C:\rust-fake\rustc.exe"), "rs_check", ws, new { path = "single.rs" });

        Assert.Contains("ARGS \"check\" \"--offline\" \"--manifest-path\" \".\\app\\Cargo.toml\"", check);
        Assert.Contains("ARGS \"run\" \"--offline\" \"--manifest-path\" \".\\app\\Cargo.toml\" \"--\" \"x\"", run);
        Assert.Contains("TARGET " + Path.Combine(ws.Sandbox, "target"), check);
        Assert.Contains("AUTO 0", check);
        Assert.All(card.Asked, a => Assert.Equal(ToolRisk.Irreversible, a.Risk));
        Assert.Equal("사용자가 거절했습니다", single); // no Cargo.toml: rustc, not cargo
    }

    [Fact]
    public async Task Without_cargo_toml_rustc_builds_into_ql_build()
    {
        _f.Write("a.rs", "fn main() {}");
        var ws = _f.Start();
        var card = new Card(false);
        var rs = Rs(card, null, @"C:\rust-fake\rustc.exe");

        await Call(rs, "rs_check", ws, new { path = "a.rs" });
        await Call(rs, "rs_run", ws, new { path = "a.rs", args = "x" });

        Assert.Equal(ToolRisk.Write, card.Asked[0].Risk);
        Assert.Contains(@"rustc.exe --edition 2021 --error-format short --crate-name main --emit=metadata --out-dir .ql-build .\a.rs", card.Asked[0].Summary);
        Assert.Equal(ToolRisk.Irreversible, card.Asked[1].Risk);
        Assert.Contains(@"--crate-name main -o .ql-build\main.exe .\a.rs", card.Asked[1].Summary);
        Assert.Contains("이어서: " + Path.Combine(RunCopy.Dir(ws), ".ql-build", "main.exe") + " x", card.Asked[1].Summary);
        Assert.Contains(RustTools.NoRust, await Call(Rs(card, null, null), "rs_check", ws, new { path = "a.rs" }));
    }

    [Theory]
    [InlineData("rust-toolchain")]
    [InlineData("rust-toolchain.toml")]
    public async Task A_folder_that_picks_its_own_toolchain_makes_the_rustc_check_a_run(string file)
    {
        _f.Write(file, "[toolchain]");
        _f.Write("a.rs", "fn main() {}");
        var ws = _f.Start();
        var card = new Card(false);

        await Call(Rs(card, null, @"C:\rust-fake\rustc.exe"), "rs_check", ws, new { path = "a.rs" });

        Assert.Equal(ToolRisk.Irreversible, Assert.Single(card.Asked).Risk);
    }

    [Fact]
    public async Task Cargo_sees_sources_as_new_and_the_original_keeps_its_times()
    {
        _f.Write("Cargo.toml", "[package]");
        var source = _f.Write(@"src\main.rs", "fn main() {}");
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, old);
        var ws = _f.Start();

        await Call(Rs(new Card(true), Cmd("cargo.cmd", "echo ok"), null), "rs_check", ws, new { path = @"src\main.rs" });

        Assert.True(File.GetLastWriteTimeUtc(Path.Combine(RunCopy.Dir(ws), @"src\main.rs")) > old.AddYears(1));
        Assert.Equal(old, File.GetLastWriteTimeUtc(source));
    }
}
