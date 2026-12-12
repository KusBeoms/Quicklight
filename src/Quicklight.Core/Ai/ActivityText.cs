using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Quicklight.Core.Ai;

/// <summary>What the status line says while Qutra works. Chosen by code, not by the model; the seed picks among synonyms.</summary>
public static partial class ActivityText
{
    public const int MaxChars = 22;

    static readonly string[] Think = Split("생각하는 중|고민하는 중|머리를 굴리는 중|곰곰이 따져 보는 중|정리하는 중|답을 짜는 중|궁리하는 중|헤아려 보는 중|차근차근 보는 중|실마리를 찾는 중|방법을 고르는 중|순서를 잡는 중|맥락을 살피는 중|요점을 추리는 중|가늠해 보는 중|답을 다듬는 중|다시 짚어 보는 중|이리저리 재 보는 중|흐름을 잇는 중|말을 고르는 중|내용을 엮는 중|판단하는 중|검토하는 중|마무리 짓는 중");
    static readonly string[] Load = Split("처리 대기 중|모델 준비 중|모델 불러오는 중|기지개 켜는 중|시동 거는 중|채비하는 중|몸 푸는 중|엔진 데우는 중|자리 잡는 중|곧 시작하는 중");
    static readonly string[] Confirm = Split("확인 대기 중|허락을 기다리는 중|답을 기다리는 중|승인 대기 중|확인 부탁드리는 중|결정을 기다리는 중|허용 여부 묻는 중|선택을 기다리는 중");

    // name or names → phrases. One entry per tool; a new tool without one fails ActivityTextTests.
    static readonly Dictionary<string, string[]> Tools = Build(
        ("search", "통합 검색 중|찾아 훑는 중"),
        ("search_files", "파일 찾아보는 중|PC 에서 찾는 중|파일 뒤지는 중"),
        ("web_search", "웹에서 찾아보는 중|검색 도구 사용 중|인터넷 뒤지는 중"),
        ("read_page", "웹 페이지 읽는 중|페이지 살펴보는 중"),
        ("convert_currency", "환율 확인 중|환전 계산 중"),
        ("calculate", "계산하는 중|숫자 맞춰 보는 중"),
        ("convert_unit", "단위 바꾸는 중|단위 환산 중"),
        ("date_calc", "날짜 계산 중|시간 따져 보는 중"),
        ("list_windows", "열린 창 확인 중|창 목록 보는 중"),
        ("recent_files", "최근 파일 보는 중|최근 작업 살피는 중"),
        ("open", "여는 중|열어 드리는 중"),
        ("reveal", "위치 여는 중|탐색기에서 보여주는 중"),
        ("get_context", "하던 작업 살피는 중|선택한 것 확인 중"),
        ("look_at_screen", "화면 보는 중|화면 살펴보는 중"),
        ("arrange_window", "창 배치하는 중|창 자리 옮기는 중"),
        ("set_timer", "타이머 맞추는 중|타이머 거는 중"),
        ("set_reminder", "알림 예약 중|잊지 않게 적는 중"),
        ("list_timers", "타이머 확인 중|예약 알림 보는 중"),
        ("cancel_timer", "타이머 끄는 중|예약 취소하는 중"),
        ("system_control", "PC 설정 조절 중|시스템 조작 중"),
        ("system_info", "PC 사양 확인 중|시스템 살펴보는 중"),
        ("process_status", "실행 상태 확인 중|프로그램 살피는 중"),
        ("read_clipboard", "클립보드 읽는 중|복사한 것 보는 중"),
        ("copy_text", "클립보드에 담는 중|복사하는 중"),
        ("read_file", "파일 읽는 중|내용 살펴보는 중"),
        ("list_folder", "폴더 살펴보는 중|폴더 훑는 중"),
        ("organize", "파일 정리하는 중|자리 나눠 옮기는 중"),
        ("undo_last_organize", "정리 되돌리는 중|원래대로 옮기는 중"),
        ("run_command", "명령 실행 중|터미널 작업 중"),
        ("convert_file", "파일 변환 중|형식 바꾸는 중"),
        ("open_document", "문서 여는 중|문서 펼치는 중"),
        ("start_edit_mode", "수정 모드 준비 중|작업 공간 만드는 중"),
        ("ws_list", "작업 폴더 보는 중|파일 목록 확인 중"),
        ("ws_read", "파일 읽어 보는 중|원문 확인 중"),
        ("ws_create", "새 파일 만드는 중|파일 생성 중"),
        ("ws_write_text", "파일 쓰는 중|내용 적는 중"),
        ("ws_move", "파일 옮기는 중|이름 바꾸는 중"),
        ("ws_delete", "파일 지우는 중|삭제 처리 중"),
        ("ws_diff", "바뀐 곳 비교 중|변경 내용 확인 중"),
        ("ws_undo", "한 단계 되돌리는 중|이전으로 돌리는 중"),
        ("ws_finish", "작업 마무리 중|결과 반영 준비 중"),
        ("ui_snapshot", "화면 구성 읽는 중|창 안 살펴보는 중"),
        ("ui_find", "버튼 찾는 중|화면 요소 찾는 중"),
        ("ui_click", "클릭하는 중|눌러 보는 중"),
        ("ui_set_value", "입력하는 중|값 채우는 중"),
        ("ui_press", "키 누르는 중|단축키 입력 중"),
        ("ui_launch", "앱 켜는 중|프로그램 실행하는 중"),
        ("ui_list_windows", "앱 창 확인 중|켜진 앱 보는 중"),
        ("ui_screenshot", "화면 찍는 중|스크린샷 찍는 중"),
        ("css_rules", "CSS 규칙 읽는 중|CSS 살펴보는 중"),
        ("css_set", "CSS 작성 중|CSS 다듬는 중"),
        ("html_query", "HTML 요소 찾는 중|HTML 살펴보는 중"),
        ("html_set", "HTML 작성 중|HTML 다듬는 중"),
        ("html_set_attr", "HTML 속성 바꾸는 중|HTML 손보는 중"),
        ("json_get", "JSON 읽는 중|JSON 살펴보는 중"),
        ("json_set", "JSON 작성 중|JSON 값 바꾸는 중"),
        ("json_delete", "JSON 항목 지우는 중|JSON 손보는 중"),
        ("json_format", "JSON 다듬는 중|JSON 줄 맞추는 중"),
        ("py_venv_create", "가상 환경 만드는 중|Python 환경 준비 중"),
        ("py_install", "패키지 설치 중|필요한 것 내려받는 중"));

    // Document and code tools by prefix: {n} = the name shown, then what the rest of the tool name says.
    static readonly Dictionary<string, string> Formats = new()
    {
        ["txt"] = "텍스트", ["md"] = "Markdown", ["docx"] = "Word 문서", ["xlsx"] = "Excel 시트", ["pdf"] = "PDF",
        ["json"] = "JSON", ["js"] = "JavaScript", ["ts"] = "TypeScript", ["html"] = "HTML", ["css"] = "CSS",
        ["py"] = "Python", ["java"] = "Java", ["c"] = "C", ["cpp"] = "C++", ["cs"] = "C#", ["rust"] = "Rust", ["rs"] = "Rust",
    };
    static readonly string[] Reading = Split("{n} 읽는 중|{n} 살펴보는 중");
    static readonly string[] Writing = Split("{n} 작성 중|{n} 다듬는 중|{n} 손보는 중");
    static readonly string[] Checking = Split("{n} 코드 검사 중|{n} 오류 확인 중");
    static readonly string[] Running = Split("{n} 실행 중|{n} 돌려 보는 중");
    static readonly string[] ReadWords = ["_read", "_outline", "_sheets", "_info"];
    static readonly string[] Other = Split("도구 사용 중|작업하는 중");

    const string SearchIn = " 폴더에서 검색 중", LookAt = " 폴더 살펴보는 중";

    public static string Thinking(int seed) => Pick(Think, seed);
    public static bool IsThinking(string text) => Think.Contains(text);
    public static string Loading(int seed) => Pick(Load, seed);
    public static string Confirming(int seed) => Pick(Confirm, seed);

    public static string ForTool(string tool, JsonObject args, int seed)
    {
        if (tool is "search_files" or "search" && Arg(args, "query") is { } q && InPath().Match(q) is { Success: true } m && Folder(m.Groups[1].Value, SearchIn) is { } found)
            return found + SearchIn;
        if (tool == "list_folder" && Arg(args, "path") is { } p && Folder(p, LookAt) is { } folder) return folder + LookAt;
        if (Tools.TryGetValue(tool, out var exact)) return Pick(exact, seed);
        if (Format(tool) is not var (name, rest)) return Pick(Other, seed);
        var set = rest == "_check" ? Checking : rest == "_run" ? Running : ReadWords.Contains(rest) ? Reading : Writing;
        return Pick(set, seed).Replace("{n}", name);
    }

    /// <summary>Whether the tool has words of its own, by name or by its format prefix.</summary>
    public static bool HasSpecific(string tool) => Tools.ContainsKey(tool) || Format(tool) is not null;

    /// <summary>Every phrase that can show, for the count and for measuring the widest.</summary>
    public static IReadOnlyList<string> Templates { get; } =
    [
        .. Think, .. Load, .. Confirm, .. Other, .. Tools.Values.SelectMany(v => v),
        .. Formats.Values.Distinct().SelectMany(n => Reading.Concat(Writing).Concat(Checking).Concat(Running).Select(t => t.Replace("{n}", n))),
        Widest(SearchIn), Widest(LookAt),
    ];

    static (string Name, string Suffix)? Format(string tool)
    {
        int cut = tool.IndexOf('_');
        return cut > 0 && Formats.TryGetValue(tool[..cut], out var name) ? (name, tool[cut..]) : null;
    }

    static string Widest(string suffix) => new string('가', MaxChars - suffix.Length - 1) + "…" + suffix;

    /// <summary>The last part of a folder path, cut so that it and <paramref name="suffix"/> fit.</summary>
    static string? Folder(string path, string suffix)
    {
        var name = path.TrimEnd('\\', '/', ' ').Split('\\', '/')[^1].TrimEnd(':');
        int room = MaxChars - suffix.Length;
        return name.Length == 0 ? null : name.Length <= room ? name : name[..(room - 1)] + "…";
    }

    static string? Arg(JsonObject args, string key) => args[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    static string Pick(string[] set, int seed) => set[(int)((uint)seed % (uint)set.Length)];

    static string[] Split(string text) => text.Split('|');

    static Dictionary<string, string[]> Build(params (string Tool, string Phrases)[] entries) => entries.ToDictionary(e => e.Tool, e => Split(e.Phrases));

    // path:C:\a\b or path:"C:\a b"
    [GeneratedRegex("""(?:path|parent):"?((?<=")[^"]+|[^\s"]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex InPath();
}
