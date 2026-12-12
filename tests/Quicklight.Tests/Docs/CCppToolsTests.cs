using Quicklight.Core.Ai;
using Quicklight.Core.Docs.Formats.Code;
using static Quicklight.Tests.DocFixture;

namespace Quicklight.Tests;

/// <summary>
/// c_ and cpp_ tools. No real compiler is started: the finder is faked, and the compilers are .cmd files written into the
/// temp folder (the cl route goes through a fake VsDevCmd.bat that puts a fake cl on PATH, as the real one does).
/// </summary>
public class CCppToolsTests : IDisposable
{
    readonly DocFixture _f = new();

    public void Dispose() => _f.Dispose();

    sealed class Card(bool answer) : IConsent
    {
        public List<ConsentRequest> Asked { get; } = [];
        public Task<bool> ConfirmAsync(ConsentRequest request, CancellationToken ct) { Asked.Add(request); return Task.FromResult(answer); }
    }

    static Func<string, string?> Only(params (string Name, string Path)[] found) => name => found.FirstOrDefault(f => f.Name == name).Path;

    string Cmd(string name, params string[] lines)
    {
        var path = Path.Combine(_f.Base, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "@echo off\r\n" + string.Join("\r\n", lines) + "\r\n");
        return path;
    }

    /// <summary>A VsDevCmd.bat whose PATH has a fake cl beside it.</summary>
    string FakeVs(params string[] cl)
    {
        Cmd(@"vs\cl.cmd", cl);
        return Cmd(@"vs\VsDevCmd.bat", "set \"PATH=%~dp0;%PATH%\"");
    }

    [Fact]
    public void Tool_lists()
    {
        Assert.Equal(["c_read", "c_replace_lines", "c_insert", "c_find_replace", "c_check", "c_run"], new CTools().Tools.Select(t => t.Name));
        Assert.Equal(["cpp_read", "cpp_replace_lines", "cpp_insert", "cpp_find_replace", "cpp_check", "cpp_run"], new CppTools().Tools.Select(t => t.Name));
        Assert.Equal((ToolRisk.Write, true), new CppTools().Tools.Where(t => t.Name == "cpp_check").Select(t => (t.Risk, t.AsksItself)).Single());
        Assert.Equal((ToolRisk.Irreversible, true), new CTools().Tools.Where(t => t.Name == "c_run").Select(t => (t.Risk, t.AsksItself)).Single());
    }

    [Fact]
    public async Task Cpp_reuses_c_parser()
    {
        _f.Write(@"src\a.cpp", "int main() { return x; }");
        var ws = _f.Start();
        var run = RunCopy.Dir(ws);
        var vs = FakeVs("echo ARGS %*", $"echo {run}\\src\\a.cpp(3,5): error C2065: 'x': undeclared identifier", "echo .\\src\\a.cpp(9): warning C4101: unused", "exit /b 2");
        var gcc = Cmd("g++.cmd", "echo .\\src\\a.cpp:3:5: error: 'x' was not declared", "echo .\\src\\a.cpp:9: warning: unused", "exit /b 1");

        var cl = await Call(new CppTools(new Card(true), () => PermissionLevel.Read, Only(("VsDevCmd", vs))), "cpp_check", ws, new { path = @"src\a.cpp" });
        var g = await Call(new CppTools(new Card(true), () => PermissionLevel.Read, Only(("g++", gcc))), "cpp_check", ws, new { path = @"src\a.cpp" });

        Assert.Contains("종료 코드 2", cl);
        Assert.Contains("\"/std:c++20\" \"/Zs\" \"/TP\" \".\\src\\a.cpp\"", cl);
        Assert.Contains("\nsrc\\a.cpp:3:5: error C2065: 'x': undeclared identifier", cl);
        Assert.Contains("\nsrc\\a.cpp:9: warning C4101: unused", cl);
        Assert.Contains("\nsrc\\a.cpp:3:5: error: 'x' was not declared", g);
        Assert.Contains("\nsrc\\a.cpp:9: warning: unused", g);
    }

    [Fact]
    public void Diagnostics_of_every_compiler_have_one_shape()
    {
        const string run = @"C:\sb\run";
        Assert.Equal("a.c:3:5: error C2143: syntax error\nsub dir (x86)\\b.c:7: fatal error C1083: no file\nLINK : fatal error LNK1104: x",
            CodeDiagnostics.Tidy("C:\\sb\\run\\a.c(3,5): error C2143: syntax error\r\n.\\sub dir (x86)\\b.c(7): fatal error C1083: no file\r\nLINK : fatal error LNK1104: x", run));
        Assert.Equal("a.c:3:5: error: expected ';'\nC:\\mingw\\include\\x.h:2:1: note: here\n    3 |   int x",
            CodeDiagnostics.Tidy("C:\\sb\\run\\a.c:3:5: error: expected ';'\nC:\\mingw\\include\\x.h:2:1: note: here\n    3 |   int x", run));
    }

    [Fact]
    public void Cpp_flags_differ_only_in_std()
    {
        foreach (var name in new[] { "cl", "clang", "gcc" })
        {
            var c = new Probe().Of(new CTools.Compiler(name, "x"));
            var cpp = new ProbeCpp().Of(new CTools.Compiler(name, "x"));
            var differ = c.Zip(cpp).Where(p => p.First != p.Second).ToList();
            Assert.Equal(c.Length, cpp.Length);
            Assert.Equal(name == "cl" ? ("/std:c17", "/std:c++20") : ("-std=c17", "-std=c++20"), Assert.Single(differ));
        }
    }

    sealed class Probe : CTools { public string[] Of(Compiler c) => Flags(c); }
    sealed class ProbeCpp : CppTools { public string[] Of(Compiler c) => Flags(c); }

    [Theory]
    [InlineData("CMakeLists.txt")]
    [InlineData("compile_commands.json")]
    public async Task Cmake_project_noted(string project)
    {
        _f.Write(@"lib\" + project, "x");
        _f.Write(@"lib\src\a.c", "int main(){}");
        _f.Write("b.c", "int main(){}");
        var ws = _f.Start();
        var c = new CTools(new Card(false), () => PermissionLevel.Read, Only(("gcc", @"C:\gcc-fake\gcc.exe")));
        const string note = "CMake 프로젝트: 이 도구는 파일 하나만 컴파일합니다";

        Assert.StartsWith(note, await Call(c, "c_check", ws, new { path = @"lib\src\a.c" }));
        Assert.StartsWith(note, await Call(c, "c_run", ws, new { path = @"lib\src\a.c" }));
        Assert.DoesNotContain(note, await Call(c, "c_check", ws, new { path = "b.c" }));
    }

    [Fact]
    public async Task Cl_comes_first_then_clang_then_gcc()
    {
        _f.Write("a.c", "int main(){}");
        var ws = _f.Start();
        var card = new Card(false);
        (string, string)[] all = [("VsDevCmd", @"C:\vs fake\VsDevCmd.bat"), ("clang", @"C:\x\clang.exe"), ("gcc", @"C:\x\gcc.exe")];

        for (int skip = 0; skip < 3; skip++)
            await Call(new CTools(card, () => PermissionLevel.Read, Only(all[skip..])), "c_check", ws, new { path = "a.c" });

        Assert.Contains("call \"C:\\vs fake\\VsDevCmd.bat\" -arch=x64 -no_logo >nul && \"cl\" \"/nologo\"", card.Asked[0].Summary);
        Assert.Contains("\"/std:c17\" \"/Zs\" \"/TC\" \".\\a.c\"", card.Asked[0].Summary);
        Assert.Contains(@"C:\x\clang.exe -Wall -Wextra -std=c17 -fsyntax-only -x c .\a.c", card.Asked[1].Summary);
        Assert.Contains(@"C:\x\gcc.exe -Wall -Wextra -std=c17 -fsyntax-only -x c .\a.c", card.Asked[2].Summary);
        Assert.All(card.Asked, a => Assert.Equal(ToolRisk.Write, a.Risk));
        Assert.Contains("C 컴파일러가 없습니다", await Call(new CTools(card, () => PermissionLevel.Read, Only()), "c_check", ws, new { path = "a.c" }));
    }

    [Fact]
    public async Task Run_compiles_then_runs_after_one_card()
    {
        _f.Write("a.c", "int main(){}");
        var ws = _f.Start();
        var card = new Card(true);
        // The "compiler" leaves a copy of cmd.exe where the program goes: running it with /c echo shows the run step ran.
        var vs = FakeVs("echo compiled %*", "copy /y \"%SystemRoot%\\System32\\cmd.exe\" .ql-build\\main.exe >nul");
        var c = new CTools(card, () => PermissionLevel.Read, Only(("VsDevCmd", vs)));

        var r = await Call(c, "c_run", ws, new { path = "a.c", args = "/c echo ran-it" });

        var asked = Assert.Single(card.Asked);
        Assert.Equal(ToolRisk.Irreversible, asked.Risk);
        Assert.Contains("\"/Fo.ql-build\\main.obj\" \"/Fe.ql-build\\main.exe\"", asked.Summary);
        Assert.Contains("이어서: " + Path.Combine(RunCopy.Dir(ws), ".ql-build", "main.exe") + " /c echo ran-it", asked.Summary);
        Assert.Contains("종료 코드 0", r);
        Assert.Contains("compiled", r);
        Assert.Contains("ran-it", r.Split("compiled")[1]);
    }

    [Fact]
    public async Task A_failed_compile_runs_nothing()
    {
        _f.Write("a.c", "int main(){}");
        _f.Write(@".ql-build\main.exe", "planted"); // never run, never taken for this compile's output
        var ws = _f.Start();
        var gcc = Cmd("gcc.cmd", "echo .\\a.c:1:1: error: nope", "exit /b 1");
        var c = new CTools(new Card(true), () => PermissionLevel.Read, Only(("gcc", gcc)));

        var r = await Call(c, "c_run", ws, new { path = "a.c" });

        Assert.Contains("실행하지 않았습니다", r);
        Assert.Contains("a.c:1:1: error: nope", r);
        Assert.False(File.Exists(Path.Combine(RunCopy.Dir(ws), ".ql-build", "main.exe")));
    }

    [Fact]
    public async Task The_compiler_is_not_taken_from_the_folder()
    {
        _f.Write("a.c", "int main(){}");
        _f.Write("cl.bat", "@echo PLANTED");
        var ws = _f.Start();
        var vs = FakeVs("echo REAL");
        var c = new CTools(new Card(true), () => PermissionLevel.Read, Only(("VsDevCmd", vs)));

        var r = await Call(c, "c_check", ws, new { path = "a.c" });

        Assert.Contains("REAL", r);
        Assert.DoesNotContain("PLANTED", r);
    }

    [Fact]
    public async Task A_file_name_cmd_would_act_on_is_not_compiled_with_cl()
    {
        _f.Write("a&b.c", "int main(){}");
        var ws = _f.Start();
        var card = new Card(true);
        var c = new CTools(card, () => PermissionLevel.Read, Only(("VsDevCmd", FakeVs("echo REAL"))));

        Assert.Contains("쓸 수 없는 글자", await Call(c, "c_check", ws, new { path = "a&b.c" }));
        Assert.Empty(card.Asked);
    }
}
