using System.Text;
using System.Text.Json.Nodes;
using Quicklight.Core.Ai;
using static Quicklight.Core.Docs.Formats.FormatKit;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>
/// The frame of every code format (json_, js_, ts_ …): the txt_* line tools under the format's prefix (same behaviour, the
/// <see cref="TxtTools"/> code itself), then the format's own tools (<see cref="MoreTools"/>), then <c>{p}_check</c> and <c>{p}_run</c>.
/// <para>
/// A check or run that starts a program does it in the run copy (<see cref="RunCopy"/>), never in the original folder, and
/// only through <see cref="ExecuteAsync"/>, which follows run_command: the command line is looked at for sensitive files
/// first (at Autonomous such a command is refused and the model told why), then the consent card shows the whole command
/// and the folder, then <see cref="ProcessRunner"/> runs it with a time limit, an output cap and the process tree killed after.
/// A check is Write (it analyzes), a run Irreversible like run_command (it runs code that can do anything). Both ask themselves.
/// </para>
/// </summary>
/// <param name="consent">The permission gate (null: nothing that starts a program is allowed).</param>
/// <param name="level">The permission level, for the Autonomous refusal of a sensitive command.</param>
/// <param name="find">Finds a program (<see cref="Toolchain.Find"/> by default); tests pass a fake.</param>
public abstract class CodeTools(IConsent? consent, Func<PermissionLevel>? level, Func<string, string?>? find) : IFormatTools
{
    static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(60), RunLimit = TimeSpan.FromSeconds(120);
    const int MaxCommand = 4000; // the card shows the whole command: one longer is refused, never shown cut
    const int MaxArgs = 2000;
    static readonly string[] LineTools = ["_read", "_replace_lines", "_insert", "_find_replace"];

    readonly TxtTools _txt = new();
    readonly Func<PermissionLevel> _level = level ?? (() => PermissionLevel.Manual);
    AgentTool[]? _tools;

    /// <summary>Finds a program by name ("node", "npx"); null when it is not installed.</summary>
    protected Func<string, string?> Find { get; } = find ?? Toolchain.Find;

    /// <summary>The tool name prefix without '_': "json", "js", "ts" …</summary>
    protected abstract string Prefix { get; }

    public abstract IReadOnlyList<DocFormat> Formats { get; }

    /// <summary>The format's name for people ("JavaScript").</summary>
    protected string Title => FormatRouter.DisplayName(Formats[0]);

    /// <summary>
    /// True: the check starts a program (edit mode only, in the run copy, asking first; <see cref="CheckAsync"/> gets the file's
    /// path inside the run copy). False: <see cref="CheckAsync"/> reads the file itself (Read, also outside edit mode; it gets the
    /// file as edit mode shows it).
    /// </summary>
    protected virtual bool CheckStartsProgram => true;

    /// <summary>The risk the list gives a check that starts a program: Irreversible when it can run code the project defines.</summary>
    protected virtual ToolRisk CheckRisk => ToolRisk.Write;

    /// <summary>True: the run copy links no build-output folder to the original (<see cref="RunCopy.Materialize(EditWorkspace, out IReadOnlyList{string}, long, int, bool)"/>).</summary>
    protected virtual bool OwnBuildOutputs => false;

    /// <summary>Whether there is a <c>{p}_run</c>.</summary>
    protected virtual bool HasRun => true;

    /// <summary>English, for the model: what {p}_check does.</summary>
    protected virtual string CheckDescription => $"Checks a {Title} file for errors without running it.";

    /// <summary>English, for the model: what {p}_run does.</summary>
    protected virtual string RunDescription => $"Runs a {Title} file.";

    /// <summary>The format's own tools, listed between the line tools and check/run (fixed order).</summary>
    protected virtual IEnumerable<AgentTool> MoreTools => [];

    /// <summary>Calls one of <see cref="MoreTools"/>; null for a name that is not one of them.</summary>
    protected virtual Task<string>? CallMore(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct) => null;

    /// <summary>The consent line of one of <see cref="MoreTools"/>; null for other names.</summary>
    protected virtual string? DescribeMore(string name, JsonObject args) => null;

    /// <summary>검사만 (실행 안 함). See <see cref="CheckStartsProgram"/> for what <paramref name="fullPath"/> is; <paramref name="ws"/> is set when it starts a program.</summary>
    protected virtual Task<string> CheckAsync(string fullPath, EditWorkspace? ws, CancellationToken ct) => Task.FromResult("이 형식은 검사할 수 없습니다.");

    /// <summary>The check that starts no program; override this one instead of <see cref="CheckAsync"/> when the file's own place matters (relative links).</summary>
    protected virtual Task<string> CheckFileAsync(Located at, EditWorkspace? ws, CancellationToken ct) => CheckAsync(at.Physical, ws, ct);

    /// <summary>Runs <paramref name="rel"/> (relative to the run copy, which is up to date and holds it) with the model's <paramref name="args"/> (split them with <see cref="SplitArgs"/>).</summary>
    protected virtual Task<string> RunAsync(string rel, string? args, EditWorkspace ws, CancellationToken ct) => Task.FromResult("이 형식은 실행할 수 없습니다.");

    // ---------- the list ----------

    public IReadOnlyList<AgentTool> Tools => _tools ??= Build();

    AgentTool[] Build()
    {
        static JsonObject FileArg() => Prop("string", "File path relative to the edit-mode folder");
        var list = _txt.Tools.Select(t => t with { Name = Prefix + t.Name[3..] }).Concat(MoreTools).ToList();
        list.Add(CheckStartsProgram
            ? new($"{Prefix}_check", CheckDescription + " Edit mode only: it runs in a copy of the folder with the edits, the original folder is not touched. Asks the user first.",
                Schema(new() { ["path"] = FileArg() }, "path"), CheckRisk, AsksItself: true)
            : new($"{Prefix}_check", CheckDescription, Schema(new() { ["path"] = Prop("string", "File path (relative to the edit-mode folder; absolute outside edit mode)") }, "path"), ToolRisk.Read));
        if (HasRun)
            list.Add(new($"{Prefix}_run", RunDescription + $" Edit mode only: it runs in a copy of the folder with the edits; {RunLimit.TotalSeconds:0} seconds at most, no input. The program can still reach other files on the computer, and package installs change the real project. Asks the user first.",
                Schema(new() { ["path"] = FileArg(), ["args"] = Prop("string", "Arguments, separated by spaces (\"…\" groups one with spaces). No & | < > ^ % !") }, "path"), ToolRisk.Irreversible, AsksItself: true));
        return [.. list];
    }

    public string Describe(string name, JsonObject args)
    {
        var path = AgentDesktopTools.Clean(Opt(args, "path") ?? "", 60);
        if (name == $"{Prefix}_check") return $"{Title} 검사: {path}";
        if (name == $"{Prefix}_run") return $"{Title} 실행: {path}";
        return DescribeMore(name, args) ?? (Line(name) is { } txt ? _txt.Describe(txt, args) : name);
    }

    /// <summary>The txt_* name behind one of this set's line tools, or null.</summary>
    string? Line(string name) => name.StartsWith(Prefix + "_", StringComparison.Ordinal) && LineTools.Contains(name[Prefix.Length..]) ? "txt" + name[Prefix.Length..] : null;

    // ---------- calling ----------

    public async Task<string> CallAsync(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct)
    {
        try
        {
            if (name == $"{Prefix}_check") return await Check(args, ws, ct);
            if (name == $"{Prefix}_run" && HasRun) return await Run(args, ws, ct);
            if (CallMore(name, args, ws, ct) is { } more) return await more;
            return Line(name) is { } txt ? await _txt.CallAsync(txt, args, ws, ct) : "알 수 없는 도구: " + name;
        }
        catch (Exception ex) when (Explain(ex) is { } text) { return text; }
    }

    async Task<string> Check(JsonObject args, EditWorkspace? ws, CancellationToken ct)
    {
        var path = Str(args, "path");
        if (!CheckStartsProgram) return await CheckFileAsync(Locate(ws, path), ws, ct);
        var rel = InRunCopy(ws, path);
        var run = RunCopy.Materialize(ws!, out var notApplied, ownOutputs: OwnBuildOutputs);
        if (Stale(rel, notApplied) is { } refused) return refused;
        return await CheckAsync(Path.Combine(run, rel), ws, ct) + NotAppliedNote(notApplied);
    }

    async Task<string> Run(JsonObject args, EditWorkspace? ws, CancellationToken ct)
    {
        var rel = InRunCopy(ws, Str(args, "path"));
        var extra = Opt(args, "args");
        _ = SplitArgs(extra); // a bad argument is refused before the copy is built
        RunCopy.Materialize(ws!, out var notApplied, ownOutputs: OwnBuildOutputs);
        if (Stale(rel, notApplied) is { } refused) return refused;
        return await RunAsync(rel, extra, ws!, ct) + NotAppliedNote(notApplied);
    }

    const int MaxListed = 10;

    static string List(IReadOnlyList<string> paths) =>
        string.Join(", ", paths.Take(MaxListed).Select(p => AgentDesktopTools.Clean(p, 200))) + (paths.Count > MaxListed ? $" 외 {paths.Count - MaxListed}개" : "");

    /// <summary>A refusal when the file itself was changed inside a junctioned folder: the copy would run the old original.</summary>
    protected static string? Stale(string rel, IReadOnlyList<string> notApplied) => !notApplied.Contains(rel, StringComparer.OrdinalIgnoreCase) ? null
        : $"이 파일은 실행 사본에서 원본으로 연결된 폴더({string.Join(", ", RunCopy.Linked.Order())} 같은 큰 폴더) 안에 있어, 수정 모드에서 고친 내용이 실행 사본에 반영되지 않습니다. "
          + "고치기 전 원본이 실행되므로 검사·실행하지 않았습니다. 그 폴더 밖의 파일로 옮겨 검사·실행하거나, 사용자에게 반영(ws_finish)을 부탁하세요.\n반영되지 않은 수정: " + List(notApplied);

    /// <summary>A line after the result naming the edits the run copy does not show (inside junctioned folders), or "".</summary>
    static string NotAppliedNote(IReadOnlyList<string> notApplied) => notApplied.Count == 0 ? ""
        : "\n\n주의: 원본으로 연결된 큰 폴더 안의 수정은 실행 사본에 반영되지 않았습니다(실행 사본에는 고치기 전 원본이 있음): " + List(notApplied);

    /// <summary>The relative path of a file that exists in edit mode (a deleted one does not); without edit mode InvalidOperationException.</summary>
    protected static string InRunCopy(EditWorkspace? ws, string path)
    {
        if (ws is null) throw new InvalidOperationException("검사와 실행은 " + NoWorkspace);
        var rel = ws.Resolve(path);
        _ = Locate(ws, rel);
        return rel;
    }

    // ---------- starting a program ----------

    /// <summary>The model's argument text as arguments: split at spaces, "…" groups. Control characters and the shell's characters are refused (ArgumentException).</summary>
    protected static IReadOnlyList<string> SplitArgs(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        if (text.Length > MaxArgs) throw new ArgumentException($"인자가 너무 깁니다 ({text.Length}자, 최대 {MaxArgs}자).");
        if (text.FirstOrDefault(c => char.IsControl(c) || "&|<>^%!".Contains(c)) is var bad && bad != '\0')
            throw new ArgumentException($"인자에 쓸 수 없는 글자가 있습니다: '{(char.IsControl(bad) ? "줄바꿈·제어 문자" : bad)}'. & | < > ^ % ! 와 줄바꿈은 쓸 수 없습니다.");
        var list = new List<string>();
        var cur = new StringBuilder();
        bool quoted = false, any = false;
        foreach (var c in text)
        {
            if (c == '"') { quoted = !quoted; any = true; }
            else if (c == ' ' && !quoted) { if (any) list.Add(cur.ToString()); cur.Clear(); any = false; }
            else { cur.Append(c); any = true; }
        }
        if (quoted) throw new ArgumentException("인자의 따옴표가 닫히지 않았습니다.");
        if (any) list.Add(cur.ToString());
        return list;
    }

    /// <summary>A file in the run copy as a path relative to it, starting ".\" so a program never takes it for an option.</summary>
    protected static string Local(EditWorkspace ws, string fullPath) => ".\\" + Path.GetRelativePath(RunCopy.Dir(ws), fullPath);

    /// <summary>
    /// The nearest file matching one of <paramref name="patterns"/> in the folder of <paramref name="fullPath"/> (a file in the
    /// run copy) or above it, never above the run copy's top; as <see cref="Local"/> gives it, or null.
    /// </summary>
    protected static string? Nearest(EditWorkspace ws, string fullPath, params string[] patterns)
    {
        var top = RunCopy.Dir(ws);
        for (var dir = Path.GetDirectoryName(fullPath); dir is not null && SafePaths.Under(dir, top); dir = Path.GetDirectoryName(dir))
            foreach (var pattern in patterns)
                if (Directory.EnumerateFiles(dir, pattern).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } found) return Local(ws, found);
        return null;
    }

    /// <summary>What a start is, for the consent card and the limits.</summary>
    /// <param name="Label">The card says "{format} {Label}: command".</param>
    /// <param name="Note">More lines for the card.</param>
    /// <param name="Env">Environment variables added to the inherited ones.</param>
    protected sealed record Job(string Label, ToolRisk Risk, TimeSpan Limit, string? Note = null, IReadOnlyDictionary<string, string>? Env = null);

    /// <summary>A program and its arguments. <paramref name="VsDevCmd"/>: started by cmd.exe after that batch file has set up Visual Studio's environment.</summary>
    /// <param name="Sources">Source files it builds that the command line does not name (dotnet, cargo): looked at for sensitive files too.</param>
    protected sealed record Step(string Program, IReadOnlyList<string> Args, string? VsDevCmd = null, IReadOnlyList<string>? Sources = null);

    /// <summary>The files matching <paramref name="pattern"/> in and under the folder of <paramref name="project"/> (as <see cref="Nearest"/> gives it), never through a link.</summary>
    protected static IReadOnlyList<string> SourcesOf(EditWorkspace ws, string project, string pattern) =>
        [.. Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(project, RunCopy.Dir(ws)))!, pattern,
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })];

    /// <summary>A check that only analyzes.</summary>
    protected static Job CheckJob => new("검사", ToolRisk.Write, CheckLimit);

    /// <summary>Runs code.</summary>
    protected static Job RunJob => new("코드 실행", ToolRisk.Irreversible, RunLimit,
        "코드를 실행합니다. 실행한 프로그램은 컴퓨터의 다른 파일에도 접근할 수 있습니다.");

    /// <summary>A check that goes through the project's own build, which runs what the project says: as risky as a run.</summary>
    protected static Job BuildCheckJob => new("검사", ToolRisk.Irreversible, RunLimit,
        "빌드 검사는 프로젝트가 정한 코드(빌드 스크립트 등)를 실행할 수 있습니다. 그 코드는 컴퓨터의 다른 파일에도 접근할 수 있습니다.");

    /// <param name="runsCode">A run (Irreversible, 120 s) rather than a check (Write, 60 s).</param>
    protected Task<string> ExecuteAsync(string program, IReadOnlyList<string> args, EditWorkspace ws, bool runsCode, CancellationToken ct) =>
        ExecuteAsync(ws, runsCode ? RunJob : CheckJob, ct, new Step(program, args));

    /// <summary>
    /// Runs the steps in the run copy (built already) the way run_command runs a command: sensitive-file check, one consent with
    /// the whole command lines and the folder, then each step with the job's time limit, output cap and the process tree killed
    /// after; a step that fails stops the rest. A .exe is started directly with its arguments; a .cmd/.bat (npx.cmd) or a
    /// step needing VsDevCmd goes through <c>cmd.exe /d /s /c</c> with every piece quoted, and then nothing may hold a
    /// character cmd would act on even in quotes (<c>" % ! ^ &amp; | &lt; &gt;</c>) or a control character.
    /// </summary>
    protected async Task<string> ExecuteAsync(EditWorkspace ws, Job job, CancellationToken ct, params Step[] steps)
    {
        var dir = RunCopy.Dir(ws);
        var lines = new List<(Step Step, bool Shell, string Line, string Full)>();
        string? hit = null;
        foreach (var step in steps)
        {
            bool shell = step.VsDevCmd is not null || Path.GetExtension(step.Program).ToLowerInvariant() is ".cmd" or ".bat";
            foreach (var piece in step.Args.Prepend(step.Program).Append(step.VsDevCmd ?? ""))
                if (piece.Any(char.IsControl) || shell && piece.IndexOfAny(['"', '%', '!', '^', '&', '|', '<', '>']) >= 0)
                    return $"명령에 쓸 수 없는 글자가 있어 실행하지 않았습니다: {AgentDesktopTools.Clean(piece, 200)}";
            var line = string.Join(' ', step.Args.Prepend(step.Program).Select(a => shell || a.Length == 0 || a.Contains(' ') ? $"\"{a}\"" : a));
            var full = step.VsDevCmd is null ? line : $"call \"{step.VsDevCmd}\" -arch=x64 -no_logo >nul && {line}";
            if (full.Length > MaxCommand) return $"명령이 너무 깁니다 ({full.Length}자, 최대 {MaxCommand}자).";
            hit ??= SensitiveFiles.InCommand(line, dir, step.Sources); // without our own VsDevCmd prefix: its insides are not the model's
            lines.Add((step, shell, line, full));
        }
        if (hit is not null && _level() == PermissionLevel.Autonomous)
            return $"보안에 민감한 파일({hit})을 건드리는 명령이라 실행을 멈췄습니다. 이 명령이 꼭 필요하면 무엇을 왜 하려는지 사용자에게 설명하고 허락을 받으세요.";
        var summary = $"{Title} {job.Label}: {string.Join("\n이어서: ", lines.Select(l => AgentDesktopTools.Clean(l.Full, MaxCommand)))}"
            + $"\n작업 폴더(실행 사본): {AgentDesktopTools.Clean(dir, 400)}"
            + (job.Note is null ? "" : "\n" + job.Note)
            + (hit is null ? "" : "\n" + hit);
        if (consent is null || !await consent.ConfirmAsync(new ConsentRequest(summary, job.Risk, Sensitive: hit is not null), ct)) return "사용자가 거절했습니다";
        var output = new List<string>();
        for (int i = 0; ; i++)
        {
            var (step, shell, _, full) = lines[i];
            var env = new Dictionary<string, string>(job.Env ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            // cmd.exe (and a check's program) must not take a program of the same name from the folder it works in.
            if (shell || job.Risk != ToolRisk.Irreversible) env["NoDefaultCurrentDirectoryInExePath"] = "1";
            if (step.VsDevCmd is not null)
            {
                env["VSCMD_START_DIR"] = dir;
                env["VSCMD_SKIP_SENDTELEMETRY"] = "1";
                // VsDevCmd.bat calls vswhere.exe by name from the installer's folder, which the line above stops it finding there.
                env["PATH"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer")
                    + ";" + Environment.GetEnvironmentVariable("PATH");
            }
            var r = shell ? await ProcessRunner.ShellAsync(full, dir, job.Limit, ct, env) : await ProcessRunner.RunAsync(step.Program, step.Args, dir, job.Limit, ct, env: env);
            if (r.Output.Length > 0) output.Add(r.Output);
            bool failed = r.TimedOut || r.ExitCode != 0;
            if (!failed && i + 1 < lines.Count) continue;
            var head = r.TimedOut ? $"{job.Limit.TotalSeconds:0}초가 지나 중단했습니다" : $"종료 코드 {r.ExitCode}";
            if (failed && i + 1 < lines.Count) head = "앞 단계(컴파일)가 실패해 실행하지 않았습니다. " + head;
            return output.Count == 0 ? head + " (출력 없음)" : head + "\n" + string.Join('\n', output);
        }
    }
}
