using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Quicklight.Core.Native;

namespace Quicklight.Core.Docs;

/// <param name="Output">Standard output, then standard error, cut to the limit.</param>
/// <param name="TimedOut">The time ran out and the process tree was killed.</param>
public sealed record ProcessResult(int ExitCode, string Output, bool TimedOut);

/// <summary>
/// Runs a program hidden, with no input, and collects what it prints. The process and everything it starts run in a job
/// object: at the time limit, on cancel, and when it ends (nothing it left running in the background survives), the whole
/// tree is killed.
/// </summary>
public static class ProcessRunner
{
    public static Task<ProcessResult> RunAsync(string file, IReadOnlyList<string> args, string workDir, TimeSpan timeout, CancellationToken ct, int maxOutputChars = 20_000,
        IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = Start(file, workDir, env);
        foreach (var a in args) psi.ArgumentList.Add(a);
        return RunAsync(psi, timeout, ct, maxOutputChars);
    }

    /// <summary>A command line as cmd.exe runs it (/d: no AutoRun; /s /c: the line as typed, outer quotes removed).</summary>
    public static Task<ProcessResult> ShellAsync(string commandLine, string workDir, TimeSpan timeout, CancellationToken ct, IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = Start("cmd.exe", workDir, env);
        psi.Arguments = "/d /s /c \"" + commandLine + "\"";
        return RunAsync(psi, timeout, ct, 20_000);
    }

    static ProcessStartInfo Start(string file, string workDir, IReadOnlyDictionary<string, string>? env)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workDir,
        };
        if (env is not null)
            foreach (var (name, value) in env) psi.Environment[name] = value;
        return psi;
    }

    static async Task<ProcessResult> RunAsync(ProcessStartInfo psi, TimeSpan timeout, CancellationToken ct, int maxOutputChars)
    {
        using var job = new JobObject();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("프로세스를 시작하지 못했습니다: " + psi.FileName);
        job.Add(p);
        p.StandardInput.Close();
        int maxBytes = maxOutputChars * 4; // a character is at most 4 bytes in UTF-8
        var stdout = Drain(p.StandardOutput.BaseStream, maxBytes);
        var stderr = Drain(p.StandardError.BaseStream, maxBytes);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        bool timedOut = false;
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } // ended meanwhile
            timedOut = !ct.IsCancellationRequested;
        }
        job.Dispose(); // kills what is left (a child that escaped the tree walk, a background process): their pipes close
        var output = (Decode(await stdout) + Decode(await stderr)).TrimEnd();
        ct.ThrowIfCancellationRequested();
        if (output.Length > maxOutputChars) output = output[..maxOutputChars] + "\n[출력이 길어 잘림]";
        return new ProcessResult(p.HasExited ? p.ExitCode : -1, output, timedOut);
    }

    /// <summary>Reads to the end, keeping the first <paramref name="max"/> bytes: the rest is read and dropped so the program never blocks on a full pipe.</summary>
    static async Task<byte[]> Drain(Stream s, int max)
    {
        var kept = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await s.ReadAsync(buffer)) > 0)
            if (kept.Length < max) kept.Write(buffer, 0, (int)Math.Min(n, max - kept.Length));
        return kept.ToArray();
    }

    /// <summary>
    /// UTF-8 when the bytes are valid UTF-8 (python, git, node), otherwise the console's OEM code page (cmd and its built-ins).
    /// A sequence cut in half at the end (the byte limit) is dropped, not taken as a sign of another encoding.
    /// </summary>
    internal static string Decode(byte[] bytes)
    {
        try
        {
            var decoder = new UTF8Encoding(false, throwOnInvalidBytes: true).GetDecoder();
            var chars = new char[decoder.GetCharCount(bytes, 0, bytes.Length, flush: false)];
            int n = decoder.GetChars(bytes, 0, bytes.Length, chars, 0, flush: false); // without flush an unfinished tail waits instead of throwing
            return new string(chars, 0, n);
        }
        catch (DecoderFallbackException) { return Oem.Value.GetString(bytes); }
    }

    static readonly Lazy<Encoding> Oem = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding((int)GetOEMCP());
    });

    [DllImport("kernel32.dll")]
    static extern uint GetOEMCP();
}
