using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Quicklight.Core.Ai;
using static Quicklight.Core.Docs.Formats.FormatKit;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>
/// Python (.py): py_check = <c>python -I -m py_compile</c>, py_run = <c>python &lt;file&gt; args</c>, py_venv_create and py_install.
/// The interpreter is the folder's venv (.venv, venv, env), then the one py_venv_create made (<c>sandbox\venv</c>, beside the
/// run copy so bringing the copy up to date does not delete it), then <c>py -3</c>, then <c>python</c>. A check prefers the
/// computer's Python: the folder's python.exe is a program of the folder, so starting it counts as running code.
/// -I keeps the folder's own py_compile.py, venv.py or pip from being taken for the real modules.
/// </summary>
public class PythonTools(IConsent? consent = null, Func<PermissionLevel>? level = null, Func<string, string?>? find = null) : CodeTools(consent, level, find)
{
    public const string NoPython = "Python 이 설치되어 있지 않습니다. https://www.python.org 에서 설치한 뒤 다시 시도하세요.";
    const string NoVenv = "가상 환경(venv)이 없어 설치하지 않았습니다. 컴퓨터의 Python 에는 설치하지 않습니다. 먼저 py_venv_create 로 만드세요.";
    const int MaxPackages = 30;
    static readonly TimeSpan CreateLimit = TimeSpan.FromSeconds(120), InstallLimit = TimeSpan.FromSeconds(300);
    static readonly string[] VenvNames = [".venv", "venv", "env"];
    static readonly string[] ProjectFiles = ["pyproject.toml", "requirements.txt"];
    /// <summary>The Python install manager's "py" would otherwise download a missing Python by itself.</summary>
    static readonly Dictionary<string, string> NoDownload = new() { ["PYTHON_MANAGER_AUTOMATIC_INSTALL"] = "false" };

    /// <summary>A name, extras, version clauses: nothing pip could read as an option, an address or a path.</summary>
    static readonly Regex Package = new(
        @"^[A-Za-z0-9]([A-Za-z0-9._-]*[A-Za-z0-9])?(\[[A-Za-z0-9._-]+(,[A-Za-z0-9._-]+)*\])?((===?|!=|<=|>=|~=|<|>)[A-Za-z0-9.*+!_-]+(,(===?|!=|<=|>=|~=|<|>)[A-Za-z0-9.*+!_-]+)*)?\z",
        RegexOptions.CultureInvariant);
    static readonly Regex Archive = new(@"\.(whl|zip|tar|gz|tgz|bz2|xz|egg|tbz|txz|tlz|tar\.lz|tar\.lzma)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>pip takes a marker and [extras] off before it looks at the file name.</summary>
    static bool IsArchive(string requirement) => Archive.IsMatch(requirement) || Archive.IsMatch(requirement.Split(';', '[')[0].Trim());

    static readonly DocFormat[] Py = [DocFormat.Python];

    protected override string Prefix => "py";

    public override IReadOnlyList<DocFormat> Formats => Py;

    protected override string CheckDescription => "Checks a Python file for syntax errors without running it (python -m py_compile).";

    protected override string RunDescription => "Runs a Python file with the folder's venv when it has one, else the computer's Python.";

    protected override IEnumerable<AgentTool> MoreTools =>
    [
        new("py_venv_create", "Makes a Python virtual environment for this work when the folder has none (python -m venv). It is kept in Qutra's work area, not in the original folder. Edit mode only. Asks the user first.",
            Schema([]), ToolRisk.Write, AsksItself: true),
        new("py_install", "Installs packages into the virtual environment with pip (downloads from the internet). Give either packages or requirements. With the folder's own venv this changes the original project's environment. Edit mode only. Asks the user first.",
            Schema(new()
            {
                ["packages"] = Prop("string", "Package names with optional version, separated by spaces (requests==2.32.0 rich). No options, addresses or paths"),
                ["requirements"] = Prop("string", "A requirements file, path relative to the edit-mode folder"),
            }), ToolRisk.Irreversible, AsksItself: true),
    ];

    protected override string? DescribeMore(string name, JsonObject args) => name switch
    {
        "py_venv_create" => "Python 가상 환경 만들기",
        "py_install" => "Python 패키지 설치: " + AgentDesktopTools.Clean(Opt(args, "packages") ?? Opt(args, "requirements") ?? "", 60),
        _ => null,
    };

    protected override Task<string>? CallMore(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct) => name switch
    {
        "py_venv_create" => CreateVenv(ws, ct),
        "py_install" => Install(args, ws, ct),
        _ => null,
    };

    protected override Task<string> CheckAsync(string fullPath, EditWorkspace? ws, CancellationToken ct)
    {
        var job = CheckJob with { Env = NoDownload };
        if (SystemPython() is not var (python, pre))
        {
            if (Venv(ws!) is not { } venv) return Task.FromResult(NoPython);
            (python, pre) = (venv.Python, []);
            job = job with { Risk = ToolRisk.Irreversible, Note = "컴퓨터에 설치된 Python 이 없어 이 폴더의 가상 환경 python.exe 를 실행합니다." };
        }
        return ExecuteAsync(ws!, job, ct, new Step(python, [.. pre, "-I", .. NoCacheInFolder(ws!), "-m", "py_compile", Local(ws!, fullPath)]));
    }

    protected override async Task<string> RunAsync(string rel, string? args, EditWorkspace ws, CancellationToken ct)
    {
        var venv = Venv(ws);
        string python;
        string[] pre = [];
        if (venv is { } v) python = v.Python;
        else if (SystemPython() is var (found, start)) (python, pre) = (found, start);
        else return NoPython;
        var project = ProjectFiles.Where(f => File.Exists(Path.Combine(RunCopy.Dir(ws), f))).ToList();
        var head = "venv: " + (venv?.Folder ?? "없음 (컴퓨터의 Python)") + (project.Count == 0 ? "" : "\n프로젝트 파일: " + string.Join(", ", project));
        var result = await ExecuteAsync(ws, RunJob with { Env = NoDownload }, ct, new Step(python, [.. pre, "-u", .. NoCacheInFolder(ws), ".\\" + rel, .. SplitArgs(args)]));
        return head + "\n" + result;
    }

    /// <summary>__pycache__ is linked to the original: compiled files of edited sources go to the sandbox instead.</summary>
    static string[] NoCacheInFolder(EditWorkspace ws) => ["-X", "pycache_prefix=" + Path.Combine(ws.Sandbox, "pycache")];

    (string Python, string[] Args)? SystemPython() =>
        Find("py") is { } py ? (py, ["-3"]) : Find("python") is { } python ? (python, []) : null;

    static string Interpreter(string venv) => Path.Combine(venv, "Scripts", "python.exe");

    static string Made(EditWorkspace ws) => Path.Combine(ws.Sandbox, "venv");

    /// <summary>The folder's own venv (the original's), or null.</summary>
    static string? Own(EditWorkspace ws) =>
        VenvNames.Select(n => Path.Combine(ws.Root, n)).FirstOrDefault(d => File.Exists(Interpreter(d)));

    /// <summary>The venv to run with: its folder as the user knows it, and the python.exe to start (inside the run copy for the folder's own).</summary>
    static (string Folder, string Python)? Venv(EditWorkspace ws)
    {
        foreach (var name in VenvNames)
            if (Interpreter(Path.Combine(RunCopy.Dir(ws), name)) is var python && File.Exists(python)) return (Path.Combine(ws.Root, name), python);
        return File.Exists(Interpreter(Made(ws))) ? (Made(ws), Interpreter(Made(ws))) : null;
    }

    // ---------- requirements ----------

    const int MaxRequirementLines = 100, MaxRequirementLine = 300;
    /// <summary>Where Python's splitlines (pip) ends a line and .NET's does not: a "comment" could hide an option after one.</summary>
    static readonly char[] OtherLineBreaks = ['\v', '\f', '\u001c', '\u001d', '\u001e', '\u0085', '\u2028', '\u2029'];
    static readonly Regex Comment = new(@"(^|\s+)#.*$", RegexOptions.CultureInvariant);

    const string Named = @"[A-Za-z0-9]([A-Za-z0-9._-]*[A-Za-z0-9])?(\s*\[[A-Za-z0-9._\s,-]*\])?";
    const string Clause = @"(===?|!=|<=|>=|~=|<|>)\s*[A-Za-z0-9.*+!_-]+";
    static readonly Regex ByName = new($@"^{Named}(\s*{Clause}(\s*,\s*{Clause})*)?(\s*;.*)?\z", RegexOptions.CultureInvariant);
    static readonly Regex FromAddress = new($@"^({Named}\s*@\s*)?(git\+)?https?://\S+(\s+;.*)?\z", RegexOptions.CultureInvariant);

    /// <summary>The options a line may carry, by their exact names (pip also takes abbreviations of them: those are refused).</summary>
    static readonly string[] ValueOptions = ["-i", "--index-url", "--extra-index-url", "-f", "--find-links", "--trusted-host", "--only-binary", "--no-binary", "--hash"];
    static readonly string[] Switches = ["--no-index", "--pre", "--prefer-binary", "--require-hashes"];
    static readonly string[] AddressOptions = ["-i", "--index-url", "--extra-index-url", "-f", "--find-links"];

    /// <summary>
    /// The whole requirements file as its lines, when all of it can be shown on the card and pip reads nothing else into it:
    /// else ArgumentException. Into the original venv nothing from a local path (an editable one would point into the run copy,
    /// which is deleted with the sandbox).
    /// </summary>
    static string[] RequirementLines(string path, bool intoOriginal)
    {
        var tooMuch = $"requirements 파일이 너무 커서 카드에 다 보일 수 없습니다 (최대 {MaxRequirementLines}줄, 한 줄 {MaxRequirementLine}자).";
        if (new FileInfo(path).Length > 4 * MaxRequirementLines * MaxRequirementLine) throw new ArgumentException(tooMuch);
        string text;
        try
        {
            using var reader = new StreamReader(path, new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (DecoderFallbackException) { throw new ArgumentException("requirements 파일은 UTF-8 로 저장해야 합니다."); }
        if (text.IndexOfAny(OtherLineBreaks) >= 0) throw new ArgumentException("requirements 파일에 보통이 아닌 줄 바꿈 글자(U+2028 등)가 있어 설치하지 않습니다.");
        // A TAB parts words for pip (shlex) as a space does: checked, shown and handed over as one.
        var lines = text.Replace('\t', ' ').Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n');
        if (lines.Length > MaxRequirementLines || lines.Any(l => l.Length > MaxRequirementLine)) throw new ArgumentException(tooMuch);
        for (int i = 0; i < lines.Length; i++)
            if (WhyRefused(lines[i], intoOriginal) is { } why)
                throw new ArgumentException($"requirements {i + 1}째 줄은 설치할 수 없습니다 ({why}): {AgentDesktopTools.Clean(lines[i], 100)}");
        return lines;
    }

    static string? WhyRefused(string line, bool intoOriginal)
    {
        if (AgentDesktopTools.Clean(line, MaxRequirementLine) != line) return "보이지 않는 글자가 있음";
        if (line.EndsWith('\\')) return "줄 끝의 \\ 로 잇는 줄은 쓸 수 없음";
        var code = Comment.Replace(line, "").Trim();
        if (code.Length == 0) return null;
        if (code.Any(c => c is < ' ' or > '~')) return "주석 밖에는 영문자와 기호만 쓸 수 있음";
        if (code.Contains("${", StringComparison.Ordinal)) return "환경 변수는 쓸 수 없음";
        // As pip splits a line: the requirement is what comes before the first word starting with '-', the rest are options.
        var words = code.Split(' ');
        var first = Array.FindIndex(words, w => w.StartsWith('-'));
        var requirement = string.Join(' ', first < 0 ? words : words[..first]).Trim();
        if (requirement.StartsWith('"') || requirement.StartsWith('\'')) return "따옴표로 시작하는 줄은 쓸 수 없음";
        // pip normalizes the path before it looks for a URL, so ".." in an address climbs back into the run copy.
        if (intoOriginal && requirement.Split(';')[0].Contains("..", StringComparison.Ordinal)) return "원본 가상 환경에는 .. 가 든 주소나 경로를 쓰지 않음";
        if (requirement.Length > 0 && intoOriginal && !FromAddress.IsMatch(requirement) && !(ByName.IsMatch(requirement) && !IsArchive(requirement)))
            return "원본 가상 환경에는 패키지 이름과 http(s) 주소만 설치함 (로컬 경로 안 됨)";
        if (first < 0) return null;
        var options = words[first..].Where(w => w.Length > 0).ToList();
        if (options.Any(o => o.IndexOfAny(['"', '\'', '\\']) >= 0)) return "옵션에는 따옴표와 \\ 를 쓸 수 없음";
        for (int i = 0; i < options.Count; i++)
        {
            var equals = options[i].StartsWith("--", StringComparison.Ordinal) ? options[i].IndexOf('=') : -1;
            var name = equals < 0 ? options[i] : options[i][..equals];
            if (equals < 0 && Switches.Contains(name)) continue;
            bool editable = name is "-e" or "--editable";
            if (editable && intoOriginal) return "원본 가상 환경에는 편집 가능(-e) 설치를 하지 않음";
            if (!editable && !ValueOptions.Contains(name)) return "-r, -c 를 비롯해 허용하지 않는 옵션";
            var value = equals >= 0 ? options[i][(equals + 1)..] : ++i < options.Count ? options[i] : "";
            if (value.Length == 0 || value.StartsWith('-')) return "옵션의 값이 없음";
            if (intoOriginal && AddressOptions.Contains(name) && value.Contains("..", StringComparison.Ordinal)) return "원본 가상 환경에는 .. 가 든 주소를 쓰지 않음";
            if (intoOriginal && AddressOptions.Contains(name)
                && !value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return "원본 가상 환경에는 로컬 경로를 쓰지 않음";
        }
        return null;
    }

    async Task<string> CreateVenv(EditWorkspace? ws, CancellationToken ct)
    {
        if (ws is null) return "가상 환경 만들기는 " + NoWorkspace;
        var there = VenvNames.Select(n => Path.Combine(ws.Root, n))
            .FirstOrDefault(d => File.Exists(Interpreter(d)) || File.Exists(Path.Combine(d, "pyvenv.cfg")))
            ?? (File.Exists(Interpreter(Made(ws))) ? Made(ws) : null);
        if (there is not null) return "가상 환경이 이미 있습니다: " + there;
        if (SystemPython() is not var (python, pre)) return NoPython;
        RunCopy.Materialize(ws);
        var job = new Job("가상 환경 만들기", ToolRisk.Write, CreateLimit, "원본 폴더에는 만들지 않고 Qutra 의 작업 공간에 만듭니다.", NoDownload);
        return await ExecuteAsync(ws, job, ct, new Step(python, [.. pre, "-I", "-m", "venv", Made(ws)]));
    }

    async Task<string> Install(JsonObject args, EditWorkspace? ws, CancellationToken ct)
    {
        if (ws is null) return "패키지 설치는 " + NoWorkspace;
        var packages = Opt(args, "packages");
        var requirements = Opt(args, "requirements");
        if (packages is null == requirements is null) throw new ArgumentException("packages 와 requirements 중 하나만 주세요.");

        var own = Own(ws);
        string[] what;
        string? shown = null;
        if (packages is not null)
        {
            what = packages.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (what.Length is 0 or > MaxPackages) throw new ArgumentException($"패키지는 1개에서 {MaxPackages}개까지 공백으로 나눠 주세요.");
            if (what.FirstOrDefault(p => !Package.IsMatch(p) || IsArchive(p)) is { } bad)
                throw new ArgumentException($"패키지 이름(과 버전)만 쓸 수 있습니다: {AgentDesktopTools.Clean(bad, 100)}. 옵션, 주소, 경로, 압축 파일은 안 됩니다.");
            RunCopy.Materialize(ws);
        }
        else
        {
            var rel = InRunCopy(ws, requirements!);
            var run = RunCopy.Materialize(ws, out var notApplied);
            if (Stale(rel, notApplied) is { } refused) return refused;
            var lines = RequirementLines(Path.Combine(run, rel), intoOriginal: own is not null);
            // pip is given exactly what the card shows, not the file: the BOM makes pip read it as UTF-8 whatever it declares.
            var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(ws.Sandbox, "requirements")).FullName, "requirements.txt");
            File.WriteAllText(copy, string.Join('\n', lines) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            what = ["-r", copy];
            shown = $"requirements 내용 ({AgentDesktopTools.Clean(rel, 200)} 전체, pip 은 이 내용을 읽습니다):\n" + string.Join('\n', lines.Select(l => "  " + l));
        }

        // The original's own path, not the junction in the run copy: pip writes the path into the programs it installs.
        var venv = own ?? (File.Exists(Interpreter(Made(ws))) ? Made(ws) : null);
        if (venv is null) return NoVenv;
        var note = (own is not null
                ? $"원본 프로젝트의 가상 환경({own})에 설치합니다. 원본 환경이 바뀝니다. 되돌릴 수 없습니다."
                : "Qutra 작업 공간의 가상 환경에 설치합니다 (원본 환경은 그대로).")
            + "\n인터넷에서 패키지를 내려받고, 설치하면서 패키지의 코드가 실행될 수 있습니다."
            + (shown is null ? "" : "\n" + shown);
        return await ExecuteAsync(ws, new Job("패키지 설치", ToolRisk.Irreversible, InstallLimit, note), ct,
            new Step(Interpreter(venv), ["-I", "-m", "pip", "install", "--disable-pip-version-check", .. what]));
    }
}
