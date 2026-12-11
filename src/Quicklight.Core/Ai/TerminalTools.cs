using System.Text.Json.Nodes;
using Quicklight.Core.Docs;

namespace Quicklight.Core.Ai;

/// <summary>
/// run_command: one cmd.exe command line in <paramref name="workDir"/>, 60 seconds at most, the whole process tree killed
/// after. Irreversible, so every level but Autonomous asks first. A command that seems to touch a sensitive file is asked
/// about as sensitive; at Autonomous, where nothing would ask, it is not run at all.
/// </summary>
public sealed class TerminalTools(Func<string> workDir, Func<PermissionLevel> level) : IAgentTools
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    static readonly AgentTool[] All =
    [
        new("run_command", "Windows 명령 프롬프트(cmd.exe)에서 명령 한 줄을 실행하고 출력을 돌려받습니다. 60초가 지나면 중단됩니다. 입력을 기다리는 명령은 쓰지 마세요.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["command"] = new JsonObject { ["type"] = "string", ["description"] = "실행할 명령 (예: dir, git status)" } },
                ["required"] = new JsonArray("command"),
            }, ToolRisk.Irreversible),
    ];

    public IReadOnlyList<AgentTool> Tools => All;

    public int Priority => 80;

    public string Describe(string name, JsonObject args) => "명령 실행: " + AgentDesktopTools.Clean(Command(args) ?? "", 200);

    public string? SensitiveTarget(string name, JsonObject args) =>
        level() != PermissionLevel.Autonomous && Command(args) is { } c ? SensitiveFiles.InCommand(c, workDir()) : null;

    public async Task<string> CallAsync(string name, JsonObject args, CancellationToken ct)
    {
        if (name != "run_command") return "알 수 없는 도구: " + name;
        if (Command(args) is not { } command) return "인자 오류: command가 필요합니다.";
        var dir = workDir();
        if (level() == PermissionLevel.Autonomous && SensitiveFiles.InCommand(command, dir) is { } hit)
            return $"보안에 민감한 파일({hit})을 건드리는 명령이라 실행을 멈췄습니다. 이 명령이 꼭 필요하면 무엇을 왜 하려는지 사용자에게 설명하고 허락을 받으세요.";
        var r = await ProcessRunner.ShellAsync(command, dir, Limit, ct);
        var head = r.TimedOut ? $"{Limit.TotalSeconds:0}초가 지나 중단했습니다" : $"종료 코드 {r.ExitCode}";
        return r.Output.Length == 0 ? head + " (출력 없음)" : head + "\n" + r.Output;
    }

    static string? Command(JsonObject a) => a["command"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : null;
}
