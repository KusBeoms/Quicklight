using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using Quicklight.Core.Providers;
using Quicklight.Core.Shell;

namespace Quicklight.Core.Ai;

/// <summary>
/// Launcher features for the AI: timers/reminders (<see cref="TimerService"/>), quick controls (<see cref="QuickControls"/>)
/// the PC's hardware specs and what is using it right now (<see cref="ProcessStatus"/>).
/// The session asks the permission gate for each tool by its risk, except system_control: it is one tool, so it asks
/// <paramref name="confirm"/> (the gate) itself after checking the arguments, turning Bluetooth/Wi-Fi off as Irreversible.
/// </summary>
public sealed class LauncherTools(Func<ConsentRequest, CancellationToken, Task<bool>>? confirm = null, Func<DateTime>? now = null,
    Action<DateTime, string>? schedule = null, Func<IReadOnlyList<PendingTimer>>? pending = null, Action<string>? cancel = null, Action<string>? control = null) : IAgentTools
{
    static readonly CultureInfo Korean = CultureInfo.GetCultureInfo("ko-KR");
    static readonly string[] Actions = ["volume_set", "volume_change", "mute", "unmute", "dark_mode", "light_mode", "bluetooth_on", "bluetooth_off", "wifi_on", "wifi_off", "media_play", "media_pause", "media_next", "media_previous", "brightness_set", "brightness_change"];

    static JsonObject Prop(string type, string desc) => new() { ["type"] = type, ["description"] = desc };
    static JsonObject Schema(JsonObject props, params string[] required) =>
        new() { ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()) };

    static readonly AgentTool[] All =
    [
        new("system_info", "이 PC의 하드웨어 사양(CPU, 메모리, 그래픽, 저장 장치, 제조사/모델, Windows 버전)을 한 번에 읽습니다. 사양 질문에는 검색이나 화면 조작 대신 이 도구를 쓰세요.", Schema([]), ToolRisk.Read),
        new("process_status", "지금 메모리와 CPU를 많이 쓰는 프로그램, 전체 메모리 사용량, 켜 둔 시간을 읽습니다. '컴퓨터가 왜 느려?' 같은 질문에 쓰세요.", Schema([]), ToolRisk.Read),
        new("set_timer", "타이머를 시작합니다. 시간이 되면 알림이 옵니다. minutes 또는 seconds 중 하나를 주세요.",
            Schema(new() { ["minutes"] = Prop("number", "분"), ["seconds"] = Prop("number", "초"), ["label"] = Prop("string", "알림에 보일 이름 (생략하면 '타이머')") }), ToolRisk.Write),
        new("set_reminder", "지정한 시각이나 몇 분 뒤에 알림을 예약합니다. at(로컬 시각 ISO 8601) 또는 minutes_from_now 중 하나를 주세요.",
            Schema(new() { ["at"] = Prop("string", "로컬 시각, 예: 2026-01-31T15:10"), ["minutes_from_now"] = Prop("number", "지금부터 몇 분 뒤"), ["message"] = Prop("string", "알림 내용") }, "message"), ToolRisk.Write),
        new("list_timers", "예약된 타이머와 알림 목록(id, 시각, 내용)을 읽습니다.", Schema([]), ToolRisk.Read),
        new("cancel_timer", "예약된 타이머/알림을 id로 취소합니다. id는 list_timers가 알려 줍니다.", Schema(new() { ["id"] = Prop("string", "타이머 id") }, "id"), ToolRisk.Irreversible),
        new("system_control", "볼륨, 음소거, 화면 밝기, 음악/영상의 재생·일시정지·다음·이전, 다크/라이트 모드, 블루투스, Wi-Fi를 조절합니다. 볼륨과 밝기의 설정/변경에는 value(설정 0~100, 변경 -100~100)가 필요합니다.",
            Schema(new()
            {
                ["action"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(Actions.Select(a => (JsonNode)a).ToArray()), ["description"] = "수행할 동작" },
                ["value"] = Prop("number", "*_set은 0~100, *_change는 -100~100"),
            }, "action"), ToolRisk.Write, AsksItself: true),
    ];

    public IReadOnlyList<AgentTool> Tools => All;

    DateTime Now => (now ?? (() => DateTime.Now))();

    public async Task<string> CallAsync(string name, JsonObject args, CancellationToken ct)
    {
        try
        {
            switch (name)
            {
                case "system_info": return SystemInfo();
                case "process_status": return await ProcessStatus.ReadAsync(ct);
                case "set_timer":
                    double secs = Num(args, "seconds") ?? (Num(args, "minutes") is { } m ? m * 60 : throw new ArgumentException("minutes 또는 seconds가 필요합니다."));
                    return Schedule(Now.AddSeconds(Math.Round(secs)), Str(args, "label") ?? "타이머", secs);
                case "set_reminder":
                    var msg = Str(args, "message") ?? throw new ArgumentException("message가 필요합니다.");
                    if (Str(args, "at") is { } at)
                        return DateTime.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var due)
                            ? Schedule(due, msg, (due - Now).TotalSeconds) : throw new ArgumentException("at는 2026-01-31T15:10 같은 로컬 시각이어야 합니다.");
                    var mins = Num(args, "minutes_from_now") ?? throw new ArgumentException("at 또는 minutes_from_now가 필요합니다.");
                    return Schedule(Now.AddMinutes(mins), msg, mins * 60);
                case "list_timers":
                    var list = (pending ?? TimerService.Pending)().OrderBy(p => p.Due).ToList();
                    return list.Count == 0 ? "예약된 타이머가 없습니다." : string.Join("\n", list.Select(p => $"id={p.Id}: {p.Due.ToString("tt h:mm:ss", Korean)} '{p.Message}'"));
                case "cancel_timer":
                    var id = Str(args, "id") ?? throw new ArgumentException("id가 필요합니다.");
                    var target = (pending ?? TimerService.Pending)().FirstOrDefault(p => p.Id == id) ?? throw new ArgumentException("그 id의 타이머가 없습니다. list_timers로 확인하세요.");
                    (cancel ?? TimerService.Cancel)(id);
                    return $"'{target.Message}' 알림을 취소했습니다.";
                case "system_control":
                    return await ControlAsync(args, ct);
                default: return $"알 수 없는 도구: {name}";
            }
        }
        catch (ArgumentException ex) { return "인자 오류: " + ex.Message; }
        catch (Exception ex) { Log.Error("launcher tool failed: " + name, ex); return "실패했습니다: " + ex.Message; }
    }

    string Schedule(DateTime due, string message, double secs)
    {
        if (secs < 1 || secs > 7 * 86400) throw new ArgumentException("시간은 지금부터 1초 이상 7일 이하여야 합니다.");
        (schedule ?? TimerService.Schedule)(due, message);
        return $"{due.ToString("tt h:mm", Korean)}에 '{message}' 알림을 예약했습니다.";
    }

    async Task<string> ControlAsync(JsonObject args, CancellationToken ct)
    {
        var action = Str(args, "action") ?? throw new ArgumentException("action이 필요합니다.");
        var value = Num(args, "value");
        (string Id, string Done) c;
        switch (action)
        {
            case "volume_set":
                if (value is not (>= 0 and <= 100)) throw new ArgumentException("value는 0~100이어야 합니다.");
                c = ($"vol:{(int)value}", $"볼륨을 {(int)value}%로 맞췄습니다."); break;
            case "volume_change":
                if (value is not (>= -100 and <= 100) || (int)value == 0) throw new ArgumentException("value는 -100~100 (0 제외)이어야 합니다.");
                c = ($"vol:{(int)value:+0;-0}", $"볼륨을 {(int)value:+0;-0}% 조절했습니다."); break;
            case "mute": c = ("mute_on", "음소거했습니다."); break;
            case "unmute": c = ("unmute", "음소거를 해제했습니다."); break;
            case "dark_mode": c = ("dark", "다크 모드로 바꿨습니다."); break;
            case "light_mode": c = ("light", "라이트 모드로 바꿨습니다."); break;
            case "brightness_set":
                if (value is not (>= 0 and <= 100)) throw new ArgumentException("value는 0~100이어야 합니다.");
                c = ($"bright:{(int)value}", $"화면 밝기를 {(int)value}%로 맞췄습니다."); break;
            case "brightness_change":
                if (value is not (>= -100 and <= 100) || (int)value == 0) throw new ArgumentException("value는 -100~100 (0 제외)이어야 합니다.");
                c = ($"bright:{(int)value:+0;-0}", $"화면 밝기를 {(int)value:+0;-0}% 조절했습니다."); break;
            case "media_play": c = ("media:play", "재생했습니다."); break;
            case "media_pause": c = ("media:pause", "일시정지했습니다."); break;
            case "media_next": c = ("media:next", "다음 곡으로 넘겼습니다."); break;
            case "media_previous": c = ("media:previous", "이전 곡으로 돌아갔습니다."); break;
            case "bluetooth_on": c = ("bt:on", "블루투스를 켰습니다."); break;
            case "wifi_on": c = ("wifi:on", "Wi-Fi를 켰습니다."); break;
            case "bluetooth_off" or "wifi_off":
                var radio = action == "wifi_off" ? "Wi-Fi" : "블루투스";
                c = (action == "wifi_off" ? "wifi:off" : "bt:off", $"{radio}를 껐습니다."); break;
            default: throw new ArgumentException("알 수 없는 action: " + action);
        }
        var request = action is "bluetooth_off" or "wifi_off"
            ? new ConsentRequest($"{(action == "wifi_off" ? "Wi-Fi" : "블루투스")} 끄기 — 연결이 끊어질 수 있습니다", ToolRisk.Irreversible)
            : new ConsentRequest(Describe("system_control", args), ToolRisk.Write);
        if (confirm is null || !await confirm(request, ct)) return "사용자가 거절했습니다.";
        (control ?? QuickControls.Run)(QuickControls.Prefix + c.Id);
        return c.Done;
    }

    /// <summary>Read from the registry and drive list: instant, no WMI. No machine name, user name or serial numbers.</summary>
    static string SystemInfo()
    {
        const string Bios = @"HARDWARE\DESCRIPTION\System\BIOS", Nt = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        static object? Read(string key, string value)
        {
            using var k = Registry.LocalMachine.OpenSubKey(key);
            return k?.GetValue(value);
        }
        static string Text(string key, string value) => Read(key, value)?.ToString()?.Trim() ?? "알 수 없음";
        static long GB(long bytes) => (long)Math.Round(bytes / (double)(1L << 30));

        const string Display = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        var gpus = new List<(string Name, bool Physical)>();
        using (var adapters = Registry.LocalMachine.OpenSubKey(Display))
            foreach (var sub in adapters?.GetSubKeyNames() ?? [])
            {
                if (!int.TryParse(sub, out _) || Read($@"{Display}\{sub}", "DriverDesc") is not string gpu) continue; // "Properties" is not readable
                var memory = Read($@"{Display}\{sub}", "HardwareInformation.qwMemorySize") is long bytes && bytes >= 1L << 30 ? $" (전용 메모리 {GB(bytes)} GB)" : "";
                var physical = Read($@"{Display}\{sub}", "MatchingDeviceId")?.ToString()?.StartsWith("pci", StringComparison.OrdinalIgnoreCase) == true;
                gpus.Add((gpu + memory, physical));
            }

        // Remote desktop and streaming apps add virtual adapters; keep them only when there is nothing else (a VM).
        if (gpus.Any(g => g.Physical)) gpus.RemoveAll(g => !g.Physical);

        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => $"{d.Name} 전체 {GB(d.TotalSize)} GB, 여유 {GB(d.AvailableFreeSpace)} GB");
        var windows = Text(Nt, "ProductName");
        if (Environment.OSVersion.Version.Build >= 22000) windows = windows.Replace("Windows 10", "Windows 11"); // the value was never updated

        return string.Join("\n",
            $"CPU: {Text(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")} (논리 프로세서 {Environment.ProcessorCount}개)",
            $"메모리(RAM): {GB(AiModel.RamBytes)} GB",
            $"그래픽: {(gpus.Count > 0 ? string.Join(", ", gpus.Select(g => g.Name).Distinct()) : "알 수 없음")}",
            $"저장 장치: {string.Join(" / ", drives)}",
            $"제조사/모델: {Text(Bios, "SystemManufacturer")} {Text(Bios, "SystemProductName")}",
            $"메인보드: {Text(Bios, "BaseBoardManufacturer")} {Text(Bios, "BaseBoardProduct")}",
            $"운영체제: {windows} {Text(Nt, "DisplayVersion")} (빌드 {Environment.OSVersion.Version.Build})");
    }

    public string Describe(string name, JsonObject args) => name switch
    {
        "cancel_timer" => $"타이머/알림 취소 (id {Str(args, "id")})",
        "system_control" => "시스템 조절: " + Str(args, "action"),
        _ => name,
    };

    static string? Str(JsonObject a, string k) => a[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
    static double? Num(JsonObject a, string k) => a[k] is JsonValue v ? v.TryGetValue<double>(out var d) ? d : v.TryGetValue<string>(out var s) && double.TryParse(s, CultureInfo.InvariantCulture, out var p) ? p : null : null;
}
