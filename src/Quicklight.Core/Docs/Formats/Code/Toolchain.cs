namespace Quicklight.Core.Docs.Formats.Code;

/// <summary>
/// Where the programs the code tools start are. Only local folders are looked in: a PATH entry on the network (\\server\…,
/// a mapped network drive) or a relative one is skipped, so finding a program never touches a network path. Code tools take a finder function
/// (this <see cref="Find"/> by default) so tests can pretend a program is missing or fake one.
/// </summary>
public static class Toolchain
{
    /// <summary>
    /// The full path of <paramref name="exe"/> (a name like "node", or "py.exe"): PATH with PATHEXT, then the known install folders. Null when absent.
    /// "VsDevCmd" is <see cref="VsDevCmd()"/>, so a test's finder stands in for Visual Studio too.
    /// </summary>
    public static string? Find(string exe)
    {
        if (exe == "VsDevCmd") return VsDevCmd();
        if (exe.Length == 0 || exe.IndexOfAny(['\\', '/', ':']) >= 0) return null;
        if (Quicklight.Core.Ai.ConverterPackage.Find(exe) is { } downloaded) return downloaded; // the converters downloaded from settings come first
        var exts = Path.HasExtension(exe) ? [""]
            : (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries);
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Trim().Trim('"')).Concat(Known(exe));
        foreach (var dir in dirs)
        {
            if (!Path.IsPathFullyQualified(dir) || Quicklight.Core.Providers.PathProvider.IsNetwork(dir)) continue;
            foreach (var ext in exts)
            {
                var full = Path.Combine(dir, exe + ext);
                if (File.Exists(full)) return full;
            }
        }
        return null;
    }

    /// <summary>Where installers put these programs when PATH does not say.</summary>
    static IEnumerable<string> Known(string exe)
    {
        string Env(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var name = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
        return name switch
        {
            "py" => [Path.Combine(Env(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python", "Launcher"), Env(Environment.SpecialFolder.Windows)],
            "node" or "npm" or "npx" => [Path.Combine(Env(Environment.SpecialFolder.ProgramFiles), "nodejs")],
            "cargo" or "rustc" or "rustup" => [Path.Combine(Env(Environment.SpecialFolder.UserProfile), ".cargo", "bin")],
            "dotnet" => [Path.Combine(Env(Environment.SpecialFolder.ProgramFiles), "dotnet")],
            "java" or "javac" => Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } jdk ? [Path.Combine(jdk, "bin")] : [],
            "soffice" => [Path.Combine(Env(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program")],
            "pandoc" => [Path.Combine(Env(Environment.SpecialFolder.LocalApplicationData), "Pandoc"), Path.Combine(Env(Environment.SpecialFolder.ProgramFiles), "Pandoc")],
            "clang" or "clang++" => [Path.Combine(Env(Environment.SpecialFolder.ProgramFiles), "LLVM", "bin")],
            _ => [],
        };
    }

    /// <summary>
    /// VsDevCmd.bat of the newest Visual Studio or Build Tools that has the C++ compiler, or null without one (then clang and
    /// gcc are looked for).
    /// </summary>
    public static string? VsDevCmd() =>
        VsDevCmd(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe"));

    /// <summary>-products *: Build Tools too (not only the IDE); -requires: an install without cl (.NET only) is not picked.</summary>
    internal static string? VsDevCmd(string vswhere)
    {
        if (!File.Exists(vswhere)) return null;
        // On the pool: a caller on a UI thread must not wait on a continuation that needs that thread.
        var r = Task.Run(() => ProcessRunner.RunAsync(vswhere,
            ["-latest", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-find", @"Common7\Tools\VsDevCmd.bat"], Path.GetDirectoryName(vswhere)!, TimeSpan.FromSeconds(15), default)).GetAwaiter().GetResult();
        var line = r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return r.ExitCode == 0 && line is not null && Path.IsPathFullyQualified(line) && File.Exists(line) ? line : null;
    }
}
