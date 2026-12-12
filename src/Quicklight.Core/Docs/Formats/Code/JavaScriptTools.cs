using Quicklight.Core.Ai;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>JavaScript (.js .mjs .cjs): the code frame with js_check = <c>node --check</c> and js_run = <c>node &lt;file&gt; args</c>, node.exe started directly.</summary>
public class JavaScriptTools(IConsent? consent = null, Func<PermissionLevel>? level = null, Func<string, string?>? find = null) : CodeTools(consent, level, find)
{
    public const string NoNode = "Node.js 가 설치되어 있지 않습니다. https://nodejs.org 에서 설치한 뒤 다시 시도하세요.";

    static readonly DocFormat[] Js = [DocFormat.JavaScript];

    protected override string Prefix => "js";

    public override IReadOnlyList<DocFormat> Formats => Js;

    protected override string CheckDescription => "Checks a JavaScript file for syntax errors without running it (node --check).";

    protected override string RunDescription => "Runs a JavaScript file with Node.js (node file args).";

    protected override Task<string> CheckAsync(string fullPath, EditWorkspace? ws, CancellationToken ct) =>
        Find("node") is { } node ? ExecuteAsync(node, ["--check", Local(ws!, fullPath)], ws!, runsCode: false, ct) : Task.FromResult(NoNode);

    protected override Task<string> RunAsync(string rel, string? args, EditWorkspace ws, CancellationToken ct) =>
        Find("node") is { } node ? ExecuteAsync(node, [".\\" + rel, .. SplitArgs(args)], ws, runsCode: true, ct) : Task.FromResult(NoNode);
}
