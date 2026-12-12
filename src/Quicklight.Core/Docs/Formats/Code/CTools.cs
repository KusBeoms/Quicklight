using Quicklight.Core.Ai;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>
/// C (.c .h): c_check compiles with warnings and writes nothing (cl /Zs, or -fsyntax-only), c_run compiles one file into
/// the run copy's <c>.ql-build\</c> and runs it. The compiler is Visual Studio's cl (through VsDevCmd.bat), else clang, else gcc.
/// <see cref="CppTools"/> changes only the language and the standard.
/// </summary>
public class CTools(IConsent? consent = null, Func<PermissionLevel>? level = null, Func<string, string?>? find = null) : CodeTools(consent, level, find)
{
    const string CMake = "CMake 프로젝트: 이 도구는 파일 하나만 컴파일합니다";
    const string Build = ".ql-build";

    static readonly DocFormat[] C = [DocFormat.C];

    /// <param name="Name">"cl", "clang" or "gcc".</param>
    /// <param name="Path">The program; for cl the VsDevCmd.bat that puts it on PATH.</param>
    public sealed record Compiler(string Name, string Path);

    protected override string Prefix => "c";

    public override IReadOnlyList<DocFormat> Formats => C;

    /// <summary>The language as gcc and clang name it (-x).</summary>
    protected virtual string Language => "c";

    /// <summary>The options every compile gets; C++ differs only in the standard.</summary>
    protected virtual string[] Flags(Compiler c) =>
        c.Name == "cl" ? ["/nologo", "/W4", "/utf-8", "/EHsc", "/diagnostics:column", "/std:c17"] : ["-Wall", "-Wextra", "-std=c17"];

    protected override string CheckDescription => $"Compiles one {Title} file with warnings to report errors, without building or running it.";

    protected override string RunDescription => $"Compiles one {Title} file and runs the program.";

    Compiler? FindCompiler()
    {
        bool cpp = Language == "c++";
        if (Find("VsDevCmd") is { } vs) return new("cl", vs);
        if (Find(cpp ? "clang++" : "clang") is { } clang) return new("clang", clang);
        return Find(cpp ? "g++" : "gcc") is { } gcc ? new("gcc", gcc) : null;
    }

    string NoCompiler => $"{Title} 컴파일러가 없습니다. Visual Studio Build Tools(C++), LLVM(clang), MinGW(gcc) 중 하나를 설치한 뒤 다시 시도하세요.";

    Step Compile(Compiler c, string[] rest) => c.Name == "cl"
        ? new Step("cl", [.. Flags(c), .. rest], VsDevCmd: c.Path)
        : new Step(c.Path, [.. Flags(c), .. rest]);

    /// <summary>The line before a result when the file belongs to a CMake project.</summary>
    static string Head(EditWorkspace ws, string fullPath) =>
        Nearest(ws, fullPath, "CMakeLists.txt", "compile_commands.json") is null ? "" : CMake + "\n";

    protected override async Task<string> CheckAsync(string fullPath, EditWorkspace? ws, CancellationToken ct)
    {
        if (FindCompiler() is not { } c) return NoCompiler;
        var file = Local(ws!, fullPath);
        // cl takes the language from the extension unless told (/TC, /TP): a .h would be taken for an object file.
        string[] rest = c.Name == "cl" ? ["/Zs", Language == "c++" ? "/TP" : "/TC", file] : ["-fsyntax-only", "-x", Language, file];
        var result = await ExecuteAsync(ws!, CheckJob, ct, Compile(c, rest));
        return Head(ws!, fullPath) + CodeDiagnostics.Tidy(result, RunCopy.Dir(ws!));
    }

    protected override async Task<string> RunAsync(string rel, string? args, EditWorkspace ws, CancellationToken ct)
    {
        if (FindCompiler() is not { } c) return NoCompiler;
        var run = RunCopy.Dir(ws);
        var build = Directory.CreateDirectory(Path.Combine(run, Build)).FullName;
        var exe = Path.Combine(build, "main.exe");
        File.Delete(exe); // one the folder brought along is never run as this compile's program
        string[] rest = c.Name == "cl"
            ? [Language == "c++" ? "/TP" : "/TC", $@"/Fo{Build}\main.obj", $@"/Fe{Build}\main.exe", ".\\" + rel]
            : ["-o", $@"{Build}\main.exe", "-x", Language, ".\\" + rel];
        var result = await ExecuteAsync(ws, RunJob, ct, Compile(c, rest), new Step(exe, SplitArgs(args)));
        return Head(ws, Path.Combine(run, rel)) + CodeDiagnostics.Tidy(result, run);
    }
}
