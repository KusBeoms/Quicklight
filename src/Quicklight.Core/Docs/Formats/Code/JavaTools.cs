using Quicklight.Core.Ai;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>
/// Java (.java): java_check = <c>javac -d &lt;sandbox&gt;\javac\out &lt;file&gt;</c>, java_run = <c>java &lt;file&gt; args</c> (single file, JDK 11+).
/// A Maven or Gradle project is only told to use its build tool. A check runs nothing of the folder: <c>-proc:none</c> alone
/// still loads javac plugins found on the class path (the folder), so the processor path is an empty folder.
/// </summary>
public class JavaTools(IConsent? consent = null, Func<PermissionLevel>? level = null, Func<string, string?>? find = null) : CodeTools(consent, level, find)
{
    public const string NoJdk = "JDK 가 설치되어 있지 않습니다 (javac, java). https://adoptium.net 에서 JDK 를 설치한 뒤 다시 시도하세요.";
    const string BuildTool = "Maven/Gradle 프로젝트는 빌드 도구로 실행하세요. 이 도구는 파일 하나만 컴파일·실행합니다.";

    static readonly DocFormat[] Java = [DocFormat.Java];

    protected override string Prefix => "java";

    public override IReadOnlyList<DocFormat> Formats => Java;

    protected override string CheckDescription => "Compiles one Java file to report errors without running it (javac). Not for Maven or Gradle projects.";

    protected override string RunDescription => "Runs a single Java file (java File.java args). Not for Maven or Gradle projects.";

    static bool Built(EditWorkspace ws, string fullPath) => Nearest(ws, fullPath, "pom.xml", "build.gradle", "build.gradle.kts") is not null;

    protected override async Task<string> CheckAsync(string fullPath, EditWorkspace? ws, CancellationToken ct)
    {
        if (Built(ws!, fullPath)) return BuildTool;
        if (Find("javac") is not { } javac) return NoJdk;
        var temp = Path.Combine(ws!.Sandbox, "javac");
        var none = Directory.CreateDirectory(Path.Combine(temp, "none")).FullName;
        var result = await ExecuteAsync(javac, ["-proc:none", "-processorpath", none, "-d", Path.Combine(temp, "out"), Local(ws, fullPath)], ws, runsCode: false, ct);
        return CodeDiagnostics.Tidy(result, RunCopy.Dir(ws));
    }

    protected override Task<string> RunAsync(string rel, string? args, EditWorkspace ws, CancellationToken ct)
    {
        if (Built(ws, Path.Combine(RunCopy.Dir(ws), rel))) return Task.FromResult(BuildTool);
        return Find("java") is { } java ? ExecuteAsync(java, [".\\" + rel, .. SplitArgs(args)], ws, runsCode: true, ct) : Task.FromResult(NoJdk);
    }
}
