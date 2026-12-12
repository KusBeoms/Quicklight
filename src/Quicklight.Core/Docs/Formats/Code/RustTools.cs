using Quicklight.Core.Ai;

namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>
/// Rust (.rs): with a Cargo.toml at or above the file <c>cargo check</c> / <c>cargo run -- args</c>, else one file with
/// <c>rustc --edition 2021 --error-format short</c> into the run copy's <c>.ql-build\</c>. Cargo runs build scripts and macros of
/// the project, so its check is Irreversible; it works offline, builds into <c>sandbox\target</c> (the copy's target is the
/// original's), and rustup is told not to install toolchains. The list shows the higher risk; the card shows the real one.
/// </summary>
public class RustTools(IConsent? consent = null, Func<PermissionLevel>? level = null, Func<string, string?>? find = null) : CodeTools(consent, level, find)
{
    public const string NoRust = "Rust(rustc, cargo)가 설치되어 있지 않습니다. https://rustup.rs 에서 설치한 뒤 다시 시도하세요.";
    const string Offline = "\n내려받지 않고(--offline) 실행합니다. 컴퓨터에 없는 크레이트가 있으면 사용자가 먼저 원본 프로젝트에서 cargo fetch 를 해야 합니다.";
    const string Build = ".ql-build";

    static readonly DocFormat[] Rs = [DocFormat.Rust];

    protected override string Prefix => "rs";

    public override IReadOnlyList<DocFormat> Formats => Rs;

    protected override ToolRisk CheckRisk => ToolRisk.Irreversible;

    protected override string CheckDescription => "Checks Rust for errors: cargo check when there is a Cargo.toml (runs the project's build scripts), else rustc on this one file.";

    protected override string RunDescription => "Runs Rust: cargo run when there is a Cargo.toml, else compiles this one file with rustc and runs it.";

    static Dictionary<string, string> Env(EditWorkspace ws) => new()
    {
        ["CARGO_TARGET_DIR"] = Path.Combine(ws.Sandbox, "target"),
        ["RUSTUP_AUTO_INSTALL"] = "0",
    };

    protected override async Task<string> CheckAsync(string fullPath, EditWorkspace? ws, CancellationToken ct)
    {
        if (Nearest(ws!, fullPath, "Cargo.toml") is { } manifest)
            return await Cargo(ws!, BuildCheckJob, manifest, fullPath, ["check", "--offline", "--manifest-path", manifest], ct);
        if (Find("rustc") is not { } rustc) return NoRust;
        // A rust-toolchain file can name a toolchain inside the folder, whose rustc would then be what runs.
        var job = Nearest(ws!, fullPath, "rust-toolchain", "rust-toolchain.toml") is null ? CheckJob : BuildCheckJob;
        Directory.CreateDirectory(Path.Combine(RunCopy.Dir(ws!), Build));
        var result = await ExecuteAsync(ws!, job with { Env = Env(ws!) }, ct,
            new Step(rustc, [.. Rustc, "--emit=metadata", "--out-dir", Build, Local(ws!, fullPath)]));
        return CodeDiagnostics.Tidy(result, RunCopy.Dir(ws!));
    }

    protected override async Task<string> RunAsync(string rel, string? args, EditWorkspace ws, CancellationToken ct)
    {
        var rest = SplitArgs(args);
        var run = RunCopy.Dir(ws);
        if (Nearest(ws, Path.Combine(run, rel), "Cargo.toml") is { } manifest)
            return await Cargo(ws, RunJob, manifest, Path.Combine(run, rel), ["run", "--offline", "--manifest-path", manifest, "--", .. rest], ct);
        if (Find("rustc") is not { } rustc) return NoRust;
        var exe = Path.Combine(Directory.CreateDirectory(Path.Combine(run, Build)).FullName, "main.exe");
        File.Delete(exe); // one the folder brought along is never run as this compile's program
        var result = await ExecuteAsync(ws, RunJob with { Env = Env(ws) }, ct,
            new Step(rustc, [.. Rustc, "-o", $@"{Build}\main.exe", ".\\" + rel]), new Step(exe, rest));
        return CodeDiagnostics.Tidy(result, run);
    }

    static readonly string[] Rustc = ["--edition", "2021", "--error-format", "short", "--crate-name", "main"];

    async Task<string> Cargo(EditWorkspace ws, Job job, string manifest, string fullPath, IReadOnlyList<string> args, CancellationToken ct)
    {
        if (Find("cargo") is not { } cargo) return NoRust;
        Touch(RunCopy.Dir(ws));
        var result = await ExecuteAsync(ws, job with { Env = Env(ws) }, ct, new Step(cargo, args, Sources: [fullPath, .. SourcesOf(ws, manifest, "*.rs")]));
        result = CodeDiagnostics.Tidy(result, RunCopy.Dir(ws));
        return result.Contains("--offline", StringComparison.Ordinal) && result.Contains("error:", StringComparison.Ordinal) ? result + Offline : result;
    }

    /// <summary>
    /// Cargo takes a source for unchanged when it is older than the last build, which an undo makes it: the copy's sources
    /// are marked new (never through a link), so the project's own crates are built again; dependencies stay built.
    /// </summary>
    static void Touch(string run)
    {
        var walk = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(run, "*.rs", walk)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
    }
}
