using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Quicklight.Core.Ai;

/// <summary>What the status line says while Qutra works. Chosen by code, not by the model; the seed picks among synonyms.</summary>
public static partial class ActivityText
{
    public const int MaxChars = 22;

    static readonly string[] Think = Split("생각하는 중|고민하는 중|머리를 굴리는 중|곰곰이 따져 보는 중|정리하는 중|답을 짜는 중|궁리하는 중|헤아려 보는 중|차근차근 보는 중|실마리를 찾는 중|방법을 고르는 중|순서를 잡는 중|맥락을 살피는 중|요점을 추리는 중|가늠해 보는 중|답을 다듬는 중|다시 짚어 보는 중|이리저리 재 보는 중|흐름을 잇는 중|말을 고르는 중|내용을 엮는 중|판단하는 중|검토하는 중|마무리 짓는 중|골똘히 생각하는 중|생각을 가다듬는 중|머릿속을 정리하는 중|이것저것 따져 보는 중|요리조리 살피는 중|단서를 모으는 중|해법을 찾는 중|큰 그림을 그리는 중|찬찬히 뜯어보는 중|속으로 되뇌는 중|아이디어를 모으는 중|논리를 세우는 중|빠뜨린 것 찾는 중|하나씩 따져 보는 중|답의 뼈대 잡는 중|곱씹어 보는 중|갈피를 잡는 중|묘안을 짜내는 중");
    static readonly string[] Load = Split("처리 대기 중|모델 준비 중|모델 불러오는 중|기지개 켜는 중|시동 거는 중|채비하는 중|몸 푸는 중|엔진 데우는 중|자리 잡는 중|곧 시작하는 중|모델 깨우는 중|예열하는 중|정신 차리는 중|준비 운동 중|책상 정리하는 중|연필 깎는 중|자료 챙기는 중|출발 준비 중");
    static readonly string[] Confirm = Split("확인 대기 중|허락을 기다리는 중|답을 기다리는 중|승인 대기 중|확인 부탁드리는 중|결정을 기다리는 중|허용 여부 묻는 중|선택을 기다리는 중|확인을 기다리는 중|진행 여부 묻는 중|괜찮은지 여쭙는 중|승낙을 기다리는 중|판단을 기다리는 중|눌러 주시길 기다리는 중");

    // name or names → phrases. One entry per tool; a new tool without one fails ActivityTextTests.
    static readonly Dictionary<string, string[]> Tools = Build(
        ("search", "통합 검색 중|찾아 훑는 중|두루 찾아보는 중|여기저기 뒤지는 중"),
        ("search_files", "파일 찾아보는 중|PC 에서 찾는 중|파일 뒤지는 중|파일 수소문하는 중|파일 위치 찾는 중"),
        ("web_search", "웹에서 찾아보는 중|검색 도구 사용 중|인터넷 탐색 중|웹 검색 중|웹 검색하는 중|온라인에서 찾는 중"),
        ("read_page", "웹 페이지 읽는 중|페이지 살펴보는 중|링크 따라가 읽는 중|페이지 내용 읽는 중"),
        ("convert_currency", "환율 확인 중|환전 계산 중|환율 따져 보는 중|돈 바꿔 셈하는 중"),
        ("calculate", "계산하는 중|숫자 맞춰 보는 중|셈하는 중|계산기 두드리는 중"),
        ("convert_unit", "단위 바꾸는 중|단위 환산 중|단위 맞추는 중|수치 바꿔 보는 중"),
        ("date_calc", "날짜 계산 중|시간 따져 보는 중|달력 넘겨 보는 중|며칠인지 세는 중"),
        ("list_windows", "열린 창 확인 중|창 목록 보는 중|띄운 창 훑는 중|어떤 창 있나 보는 중"),
        ("recent_files", "최근 파일 보는 중|최근 작업 살피는 중|최근 기록 뒤지는 중|방금 쓴 파일 찾는 중"),
        ("open", "여는 중|열어 드리는 중|바로 띄우는 중|열어 보는 중"),
        ("reveal", "위치 여는 중|탐색기에서 보여주는 중|파일 있는 곳 가는 중|폴더에서 짚는 중"),
        ("get_context", "하던 작업 살피는 중|선택한 것 확인 중|지금 상황 파악 중|무얼 하셨나 보는 중"),
        ("look_at_screen", "화면 보는 중|화면 살펴보는 중|화면 들여다보는 중|화면 내용 확인 중"),
        ("arrange_window", "창 배치하는 중|창 자리 옮기는 중|창 정돈하는 중|창 나란히 놓는 중"),
        ("set_timer", "타이머 맞추는 중|타이머 거는 중|시계 맞추는 중|타이머 켜는 중"),
        ("set_reminder", "알림 예약 중|잊지 않게 적는 중|알림 걸어 두는 중|기억해 두는 중"),
        ("list_timers", "타이머 확인 중|예약 알림 보는 중|걸린 타이머 보는 중|알림 목록 확인 중"),
        ("cancel_timer", "타이머 끄는 중|예약 취소하는 중|타이머 해제 중|알림 거두는 중"),
        ("system_control", "설정 조절 중|시스템 조작 중|설정 바꾸는 중|PC 만지는 중"),
        ("system_info", "사양 확인 중|시스템 살펴보는 중|PC 정보 읽는 중|사양 들여다보는 중"),
        ("process_status", "실행 상태 확인 중|프로그램 살피는 중|프로세스 확인 중|잘 도는지 보는 중"),
        ("read_clipboard", "클립보드 읽는 중|복사한 것 보는 중|복사 내용 확인 중|클립보드 살피는 중"),
        ("copy_text", "클립보드에 담는 중|복사하는 중|복사해 두는 중|클립보드로 옮기는 중"),
        ("read_file", "파일 읽는 중|내용 살펴보는 중|파일 훑어보는 중|파일 내용 확인 중"),
        ("list_folder", "폴더 살펴보는 중|폴더 훑는 중|폴더 안 보는 중|폴더 내용 확인 중"),
        ("organize", "파일 정리하는 중|자리 나눠 옮기는 중|파일 제자리 놓는 중|깔끔히 치우는 중"),
        ("undo_last_organize", "정리 되돌리는 중|원래대로 옮기는 중|정리 취소하는 중|제자리로 돌리는 중"),
        ("run_command", "명령 실행 중|터미널 작업 중|명령어 돌리는 중|셸에서 실행 중"),
        ("convert_file", "파일 변환 중|형식 바꾸는 중|파일 형식 바꾸는 중|새 형식으로 뽑는 중"),
        ("open_document", "문서 여는 중|문서 펼치는 중|문서 불러오는 중|문서 꺼내는 중"),
        ("start_edit_mode", "수정 모드 준비 중|작업 공간 만드는 중|수정 모드 여는 중|사본 준비하는 중"),
        ("ws_list", "작업 폴더 보는 중|파일 목록 확인 중|작업 파일 훑는 중|수정 폴더 보는 중"),
        ("ws_read", "파일 읽어 보는 중|원문 확인 중|작업 파일 읽는 중|파일 속 확인 중"),
        ("ws_create", "새 파일 만드는 중|파일 생성 중|빈 파일 만드는 중|파일 새로 쓰는 중"),
        ("ws_write_text", "파일 쓰는 중|내용 적는 중|글 써 넣는 중|파일 채우는 중"),
        ("ws_move", "파일 옮기는 중|이름 바꾸는 중|파일 위치 바꾸는 중|새 이름 붙이는 중"),
        ("ws_delete", "파일 지우는 중|삭제 처리 중|파일 삭제 중|파일 치우는 중"),
        ("ws_diff", "바뀐 곳 비교 중|변경 내용 확인 중|전후 비교하는 중|고친 곳 살피는 중"),
        ("ws_undo", "한 단계 되돌리는 중|이전으로 돌리는 중|수정 취소하는 중|직전으로 되감는 중"),
        ("ws_finish", "작업 마무리 중|결과 반영 준비 중|끝손질하는 중|변경 사항 모으는 중"),
        ("ui_snapshot", "화면 구성 읽는 중|창 안 살펴보는 중|화면 요소 훑는 중|창 구조 파악 중"),
        ("ui_find", "버튼 찾는 중|화면 요소 찾는 중|누를 곳 찾는 중|원하는 항목 찾는 중"),
        ("ui_click", "클릭하는 중|눌러 보는 중|버튼 누르는 중|딸깍하는 중"),
        ("ui_set_value", "입력하는 중|값 채우는 중|글자 입력하는 중|칸 채우는 중"),
        ("ui_press", "키 누르는 중|단축키 입력 중|키 입력 보내는 중|자판 두드리는 중"),
        ("ui_launch", "앱 켜는 중|프로그램 실행하는 중|앱 띄우는 중|프로그램 여는 중"),
        ("ui_list_windows", "앱 창 확인 중|켜진 앱 보는 중|실행 중인 앱 보는 중|앱 창 목록 보는 중"),
        ("ui_screenshot", "화면 찍는 중|스크린샷 찍는 중|화면 담는 중|화면 캡처하는 중"),
        ("css_rules", "CSS 규칙 읽는 중|CSS 살펴보는 중|스타일 확인 중|CSS 훑는 중"),
        ("css_set", "CSS 작성 중|CSS 다듬는 중|스타일 고치는 중|스타일 입히는 중"),
        ("html_query", "HTML 요소 찾는 중|HTML 살펴보는 중|HTML 구조 확인 중|태그 찾는 중"),
        ("html_set", "HTML 작성 중|HTML 다듬는 중|HTML 고치는 중|마크업 손보는 중"),
        ("html_set_attr", "HTML 속성 바꾸는 중|HTML 손보는 중|속성 값 고치는 중|태그 속성 바꾸는 중"),
        ("json_get", "JSON 읽는 중|JSON 살펴보는 중|JSON 값 찾는 중|JSON 확인 중"),
        ("json_set", "JSON 작성 중|JSON 값 바꾸는 중|JSON 고치는 중|값 넣는 중"),
        ("json_delete", "JSON 항목 지우는 중|JSON 손보는 중|키 지우는 중|JSON 정리 중"),
        ("json_format", "JSON 다듬는 중|JSON 줄 맞추는 중|JSON 들여쓰기 중|JSON 보기 좋게 하는 중"),
        ("py_venv_create", "가상 환경 만드는 중|Python 환경 준비 중|venv 만드는 중|파이썬 방 꾸리는 중"),
        ("py_install", "패키지 설치 중|필요한 것 내려받는 중|패키지 받는 중|라이브러리 설치 중"));

    // Document and code tools by prefix: {n} = the name shown, then what the rest of the tool name says.
    static readonly Dictionary<string, string> Formats = new()
    {
        ["txt"] = "텍스트", ["md"] = "Markdown", ["docx"] = "Word 문서", ["xlsx"] = "Excel 시트", ["pdf"] = "PDF",
        ["json"] = "JSON", ["js"] = "JavaScript", ["ts"] = "TypeScript", ["html"] = "HTML", ["css"] = "CSS",
        ["py"] = "Python", ["java"] = "Java", ["c"] = "C", ["cpp"] = "C++", ["cs"] = "C#", ["rust"] = "Rust", ["rs"] = "Rust",
    };
    static readonly string[] Reading = Split("{n} 읽는 중|{n} 살펴보는 중|{n} 훑어보는 중|{n} 들여다보는 중|{n} 확인 중");
    static readonly string[] Writing = Split("{n} 작성 중|{n} 다듬는 중|{n} 손보는 중|{n} 편집 중|{n} 고치는 중|{n} 매만지는 중");
    static readonly string[] Checking = Split("{n} 코드 검사 중|{n} 오류 확인 중|{n} 코드 점검 중|{n} 문법 살피는 중");
    static readonly string[] Running = Split("{n} 실행 중|{n} 돌려 보는 중|{n} 실행해 보는 중|{n} 구동 중");
    static readonly string[] ReadWords = ["_read", "_outline", "_sheets", "_info"];
    static readonly string[] Other = Split("도구 사용 중|작업하는 중|일하는 중|처리하는 중|도구 돌리는 중");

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

    /// <summary>Every fixed phrase that can show, for the count and the length limit.</summary>
    public static IReadOnlyList<string> Templates { get; } =
    [
        .. Think, .. Load, .. Confirm, .. Other, .. Tools.Values.SelectMany(v => v),
        .. Formats.Values.Distinct().SelectMany(n => Reading.Concat(Writing).Concat(Checking).Concat(Running).Select(t => t.Replace("{n}", n))),
    ];

    static (string Name, string Suffix)? Format(string tool)
    {
        int cut = tool.IndexOf('_');
        return cut > 0 && Formats.TryGetValue(tool[..cut], out var name) ? (name, tool[cut..]) : null;
    }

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
