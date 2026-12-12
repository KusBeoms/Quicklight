using System.Text.Json.Nodes;
using Quicklight.Core.Docs;

namespace Quicklight.Core.Ai;

/// <summary>
/// run_command: one cmd.exe command line in <paramref name="workDir"/> (in edit mode the run copy, see RunCopy), 60 seconds at most, the whole process tree killed
/// after. Irreversible, so every level but Autonomous asks first. It asks the gate itself, after looking at the command:
/// one that seems to touch a sensitive file is asked about as sensitive, and at Autonomous, where nothing would ask, it is
/// not run at all (nor passed to the gate, which would report it as approved).
/// </summary>
public sealed class TerminalTools(IConsent consent, Func<string> workDir, Func<PermissionLevel> level) : IAgentTools
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    const int MaxCommand = 4000; // the consent card shows the whole command: one longer is refused, never shown cut

    static readonly AgentTool[] All =
    [
        new("run_command", "Windows 명령 프롬프트(cmd.exe)에서 명령 한 줄을 실행하고 출력을 돌려받습니다. 60초가 지나면 중단됩니다. 입력을 기다리는 명령은 쓰지 마세요.\n명령이 끝나면 그 명령이 띄운 백그라운드 프로그램(start …)도 함께 종료됩니다.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["command"] = new JsonObject { ["type"] = "string", ["description"] = "실행할 명령 (예: dir, git status)" } },
                ["required"] = new JsonArray("command"),
            }, ToolRisk.Irreversible, AsksItself: true),
    ];

    public IReadOnlyList<AgentTool> Tools => All;

    public int Priority => 80;

    public string Describe(string name, JsonObject args) => "명령 실행: " + AgentDesktopTools.Clean(Command(args) ?? "", MaxCommand);

    public async Task<string> CallAsync(string name, JsonObject args, CancellationToken ct)
    {
        if (name != "run_command") return "알 수 없는 도구: " + name;
        if (Command(args) is not { } command) return "인자 오류: command가 필요합니다.";
        if (command.Length > MaxCommand) return $"인자 오류: 명령이 너무 깁니다 ({command.Length}자, 최대 {MaxCommand}자). 나눠서 실행하세요.";
        string dir;
        try { dir = workDir(); } // in edit mode the run copy, built now: it can be too big or fail on the disk
        catch (InvalidOperationException ex) { return "오류: " + ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "파일 오류: 실행 사본을 만들지 못했습니다: " + ex.Message; }
        var hit = SensitiveFiles.InCommand(command, dir);
        if (hit is not null && level() == PermissionLevel.Autonomous)
            return $"보안에 민감한 파일({hit})을 건드리는 명령이라 실행을 멈췄습니다. 이 명령이 꼭 필요하면 무엇을 왜 하려는지 사용자에게 설명하고 허락을 받으세요.";
        var summary = Describe(name, args) + (hit is null ? "" : "\n" + hit);
        if (!await consent.ConfirmAsync(new ConsentRequest(summary, ToolRisk.Irreversible, Sensitive: hit is not null), ct)) return "사용자가 거절했습니다";
        var r = await ProcessRunner.ShellAsync(command, dir, Limit, ct);
        var head = r.TimedOut ? $"{Limit.TotalSeconds:0}초가 지나 중단했습니다" : $"종료 코드 {r.ExitCode}";
        return r.Output.Length == 0 ? head + " (출력 없음)" : head + "\n" + r.Output;
    }

    static string? Command(JsonObject a) => a["command"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : null;
}
