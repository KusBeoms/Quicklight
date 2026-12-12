using System.Diagnostics;
using System.Security.Cryptography;

namespace Quicklight.Core.Ai;

/// <summary>One optional part of Qutra that the settings window downloads and removes.</summary>
public sealed record QutraExtension(string Id, string Name, string Description, Func<bool> IsInstalled,
    Func<IProgress<(string Label, double? Fraction)>, CancellationToken, Task> InstallAsync, Action Delete);

/// <summary>
/// The open-source converters (FFmpeg, ImageMagick, Pandoc, LibreOffice). Quicklight stays one exe and ships none of them:
/// each is downloaded from its publisher into %LOCALAPPDATA%\Quicklight\ai\&lt;id&gt;, one pinned release checked against its
/// SHA-256 before it is unpacked, and run as a separate process.
/// </summary>
public sealed record ConverterPackage(string Id, string Name, string Url, string Sha256, string Exe, string Description)
{
    public string Directory => Path.Combine(AiModel.Directory, Id);
    /// <summary>The program, or null when it is not downloaded.</summary>
    public string? ExePath => File.Exists(Path.Combine(Directory, Exe)) ? Path.Combine(Directory, Exe) : null;
    public bool IsInstalled => ExePath is not null;

    public static IReadOnlyList<ConverterPackage> All { get; } =
    [
        new("ffmpeg", "FFmpeg", "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip",
            "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd", @"ffmpeg-9.1-essentials_build\bin\ffmpeg.exe",
            "영상·음성 변환. 내려받기 약 115MB (GPL)"),
        new("imagemagick", "ImageMagick", "https://github.com/ImageMagick/ImageMagick/releases/download/7.1.2-37/ImageMagick-7.1.2-37-portable-Q16-x64.7z",
            "117ec3da8c47a8172b6872f5fffce720714e7b2800b3e2cdfe33423282268730", "magick.exe",
            "이미지 변환 (webp, ico, heic 등). 내려받기 약 12MB"),
        new("pandoc", "Pandoc", "https://github.com/jgm/pandoc/releases/download/3.14/pandoc-3.14-windows-x86_64.zip",
            "0144b96e8c7b023fd382ec5ef5bdc475e873f1019d6fa72502492df2c9a94a3b", @"pandoc-3.14\pandoc.exe",
            "Markdown, HTML, Word, EPUB 사이 변환. 내려받기 약 42MB (GPL)"),
        new("libreoffice", "LibreOffice", "https://downloadarchive.documentfoundation.org/libreoffice/old/26.2.7.3/win/x86_64/LibreOffice_26.2.7.3_Win_x86-64.msi",
            "480fecf759fc6393bd614fbf43753eb95a8198fc1a065d41b727e3b664cd1e59", @"program\soffice.com",
            "Word·Excel·PowerPoint·문서를 PDF 로. 내려받기 약 360MB, 설치 후 1GB 이상 (MPL)"),
    ];

    /// <summary>The downloaded program for a name such as "ffmpeg" or "soffice.com", or null.</summary>
    public static string? Find(string exe) =>
        All.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p.Exe).Equals(Path.GetFileNameWithoutExtension(exe), StringComparison.OrdinalIgnoreCase))?.ExePath;

    public async Task InstallAsync(IProgress<(string Label, double? Fraction)> progress, CancellationToken ct)
    {
        System.IO.Directory.CreateDirectory(AiModel.Directory);
        var archive = Path.Combine(AiModel.Directory, Url[(Url.LastIndexOf('/') + 1)..]);
        await AiModel.DownloadAsync(Url, archive, Name + " 내려받는 중", progress, ct);
        var staging = Directory + ".new";
        try
        {
            progress.Report((Name + " 확인 중", null));
            string actual;
            await using (var f = File.OpenRead(archive)) actual = Convert.ToHexString(await SHA256.HashDataAsync(f, ct));
            if (!actual.Equals(Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"내려받은 {Name} 파일의 해시가 맞지 않아 지웠습니다. 다시 시도해 주세요.");

            progress.Report((Name + " 설치 중", null));
            if (System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, true);
            System.IO.Directory.CreateDirectory(staging);
            await UnpackAsync(archive, staging, ct);
            if (!File.Exists(Path.Combine(staging, Exe))) throw new IOException($"내려받은 파일에서 {Name} 프로그램을 찾지 못했습니다.");
            Delete();
            System.IO.Directory.Move(staging, Directory);
        }
        finally
        {
            try
            {
                File.Delete(archive);
                if (System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("extension cleanup failed", ex); }
        }
    }

    /// <summary>zip and 7z with Windows' tar; an msi as an "administrative install", which only copies the files (no admin rights, nothing registered).</summary>
    async Task UnpackAsync(string archive, string target, CancellationToken ct)
    {
        bool msi = archive.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, msi ? "msiexec.exe" : "tar.exe")) { UseShellExecute = false, CreateNoWindow = true };
        if (msi) psi.Arguments = $"/a \"{archive}\" /qn TARGETDIR=\"{target}\""; // msiexec wants the quotes after the '='
        else foreach (var a in new[] { "-xf", archive, "-C", target }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException("압축을 풀지 못했습니다.");
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            throw;
        }
        if (msi && p.ExitCode == 1618) throw new IOException($"다른 프로그램을 설치하는 중이라 {Name} 를 풀 수 없습니다. 끝난 뒤 다시 시도하세요.");
        if (p.ExitCode != 0) throw new IOException($"{Name} 설치 파일을 풀지 못했습니다 (오류 {p.ExitCode}).");
        if (msi) FinishAdminImage(target);
    }

    /// <summary>An administrative install leaves the Visual C++ runtime in System64, where a PC without it installed will not look: put it next to the program.</summary>
    public static void FinishAdminImage(string target)
    {
        var runtime = Path.Combine(target, "System64");
        var program = Path.Combine(target, "program");
        if (System.IO.Directory.Exists(runtime) && System.IO.Directory.Exists(program))
            foreach (var dll in System.IO.Directory.EnumerateFiles(runtime, "*.dll"))
                if (!File.Exists(Path.Combine(program, Path.GetFileName(dll))))
                    File.Copy(dll, Path.Combine(program, Path.GetFileName(dll)));
        foreach (var msiCopy in System.IO.Directory.EnumerateFiles(target, "*.msi")) File.Delete(msiCopy);
    }

    public void Delete()
    {
        if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, recursive: true);
    }
}

/// <summary>Every extension, in the order the settings window lists them.</summary>
public static class QutraExtensions
{
    public static IReadOnlyList<QutraExtension> All { get; } =
    [
        new("control", "컴퓨터 제어", "agent-desktop. 화면 읽기는 자동, 조작은 Qutra 권한에 따라 확인, Esc로 중단",
            () => AgentDesktop.IsInstalled, AgentDesktop.InstallAsync, AgentDesktop.Delete),
        new("pdf", "PDF 읽기", "미리보기 요약과 대화에서 PDF 읽기. 약 17MB. 스캔 페이지는 Windows OCR로 읽음",
            () => PdfText.IsInstalled, PdfText.InstallAsync, PdfText.Delete),
        .. ConverterPackage.All.Select(p => new QutraExtension(p.Id, p.Name, p.Description, () => p.IsInstalled, p.InstallAsync, p.Delete)),
    ];
}
