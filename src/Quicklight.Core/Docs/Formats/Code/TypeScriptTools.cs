using Quicklight.Core.Ai;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>
/// TypeScript (.ts .tsx), from <see cref="JavaScriptTools"/>: ts_check = <c>npx --no-install tsc --noEmit -p .</c> when the run copy
/// has a tsconfig.json at its top, else <c>… tsc --noEmit &lt;file&gt;</c>; ts_run = <c>npx --no-install tsx &lt;file&gt; args</c>.
/// Nothing is downloaded: a compiler that is neither in the project (node_modules\.bin) nor on PATH is explained instead.
/// </summary>
public class TypeScriptTools(IConsent? consent = null, Func<PermissionLevel>? level = null, Func<string, string?>? find = null) : JavaScriptTools(consent, level, find)
{
    static readonly DocFormat[] Ts = [DocFormat.TypeScript];

    protected override string Prefix => "ts";

    public override IReadOnlyList<DocFormat> Formats => Ts;

    /// <summary>The tsc that runs is the project's own node_modules\.bin\tsc.cmd: a program of the folder, so a check asks like a run.</summary>
    protected override ToolRisk CheckRisk => ToolRisk.Irreversible;

    protected override string CheckDescription => "Type-checks TypeScript with the project's tsc (tsc --noEmit: the whole project when there is a tsconfig.json at the top of the folder, else this file).";

    protected override string RunDescription => "Runs a TypeScript file with tsx (npx --no-install tsx file args).";

    protected override Task<string> CheckAsync(string fullPath, EditWorkspace? ws, CancellationToken ct)
    {
        if (Find("npx") is not { } npx) return Task.FromResult(NoNode);
        if (!Installed(ws!, "tsc"))
            return Task.FromResult("TypeScript 컴파일러(tsc)가 없습니다. 프로젝트에 typescript 패키지를 설치하거나(npm install -D typescript) 전역으로 설치한 뒤 다시 시도하세요. 내려받아 설치하지는 않습니다.");
        var run = RunCopy.Dir(ws!);
        string[] args = File.Exists(Path.Combine(run, "tsconfig.json"))
            ? ["--no-install", "tsc", "--noEmit", "-p", "."]
            : ["--no-install", "tsc", "--noEmit", Local(ws!, fullPath)];
        var job = BuildCheckJob with { Note = "타입 검사는 프로젝트의 node_modules 에 든 프로그램(tsc)을 실행합니다. 그 프로그램은 컴퓨터의 다른 파일에도 접근할 수 있습니다." };
        return ExecuteAsync(ws!, job, ct, new Step(npx, args));
    }

    protected override Task<string> RunAsync(string rel, string? args, EditWorkspace ws, CancellationToken ct)
    {
        if (Find("npx") is not { } npx) return Task.FromResult(NoNode);
        if (!Installed(ws, "tsx"))
            return Task.FromResult("tsx 가 없습니다. 프로젝트에 tsx 패키지를 설치하거나(npm install -D tsx) 전역으로 설치한 뒤 다시 시도하세요. 내려받아 설치하지는 않습니다.");
        return ExecuteAsync(npx, ["--no-install", "tsx", ".\\" + rel, .. SplitArgs(args)], ws, runsCode: true, ct);
    }

    /// <summary>What npx --no-install would find: the project's node_modules\.bin (through the run copy's junction), then PATH.</summary>
    bool Installed(EditWorkspace ws, string bin) =>
        File.Exists(Path.Combine(RunCopy.Dir(ws), "node_modules", ".bin", bin + ".cmd")) || Find(bin) is not null;
}
