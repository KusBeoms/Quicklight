using Quicklight.Core.Ai;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>
/// C# (.cs): cs_check = <c>dotnet build &lt;csproj&gt; --nologo -v q</c>, cs_run = <c>dotnet run --project &lt;csproj&gt; -- args</c>,
/// with the nearest .csproj at or above the file. Both run what the project says (MSBuild targets), so both are Irreversible.
/// The run copy of a C# build links no output folder to the original (a project's own OutputPath, OutDir … beat any option),
/// and the output is asked to go to <c>sandbox\artifacts</c>. The
/// ArtifactsPath variable goes with the option: dotnet run (SDK 8) looks for the program to start without the option, and
/// would start the original's old bin\….exe.
/// Restore is given an empty folder as its only source, so it takes what the computer already has and downloads nothing.
/// </summary>
public class CSharpTools(IConsent? consent = null, Func<PermissionLevel>? level = null, Func<string, string?>? find = null) : CodeTools(consent, level, find)
{
    public const string NoDotnet = ".NET SDK(dotnet)가 설치되어 있지 않습니다. https://dotnet.microsoft.com/download 에서 설치한 뒤 다시 시도하세요.";
    const string NoProject = "프로젝트 파일(.csproj)이 필요합니다. 파일과 같은 폴더나 그 위(작업 폴더까지)에 .csproj 가 있어야 합니다.";
    const string NoPackage = "\nNuGet 패키지를 내려받지 않습니다. 컴퓨터에 없는 패키지가 있으면 원본 프로젝트에서 사용자가 먼저 dotnet restore 를 해야 합니다.";

    static readonly DocFormat[] Cs = [DocFormat.CSharp];

    protected override string Prefix => "cs";

    public override IReadOnlyList<DocFormat> Formats => Cs;

    protected override ToolRisk CheckRisk => ToolRisk.Irreversible;

    protected override bool OwnBuildOutputs => true;

    protected override string CheckDescription => "Builds the C# project the file belongs to (dotnet build) to report errors. Building runs code the project defines.";

    protected override string RunDescription => "Runs the C# project the file belongs to (dotnet run).";

    protected override Task<string> CheckAsync(string fullPath, EditWorkspace? ws, CancellationToken ct) =>
        Dotnet(ws!, fullPath, BuildCheckJob, (project, output) => ["build", project, "--nologo", "-v", "q", "--artifacts-path", output], ct);

    protected override Task<string> RunAsync(string rel, string? args, EditWorkspace ws, CancellationToken ct)
    {
        var rest = SplitArgs(args);
        return Dotnet(ws, Path.Combine(RunCopy.Dir(ws), rel), RunJob, (project, output) => ["run", "--project", project, "--artifacts-path", output, "--", .. rest], ct);
    }

    async Task<string> Dotnet(EditWorkspace ws, string fullPath, Job job, Func<string, string, IReadOnlyList<string>> args, CancellationToken ct)
    {
        if (Find("dotnet") is not { } dotnet) return NoDotnet;
        if (Nearest(ws, fullPath, "*.csproj") is not { } project) return NoProject;
        var output = Path.Combine(ws.Sandbox, "artifacts");
        // Built from nothing: a source that got an older time back (undo) would pass MSBuild's up-to-date check.
        RunCopy.RemoveTree(output);
        var offline = Directory.CreateDirectory(Path.Combine(ws.Sandbox, "nuget-offline")).FullName;
        var result = await ExecuteAsync(ws, job with { Env = new Dictionary<string, string> { ["ArtifactsPath"] = output, ["RestoreSources"] = offline } }, ct,
            new Step(dotnet, args(project, output), Sources: [fullPath, .. SourcesOf(ws, project, "*.cs")]));
        result = CodeDiagnostics.Tidy(result, RunCopy.Dir(ws));
        return result.Contains("error NU110", StringComparison.Ordinal) ? result + NoPackage : result;
    }
}
