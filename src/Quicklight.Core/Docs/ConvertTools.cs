using System.Text.Json.Nodes;
using Quicklight.Core.Ai;
using Quicklight.Core.Docs.Formats;
using Quicklight.Core.Docs.Formats.Code;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Quicklight.Core.Docs;

/// <summary>
/// File format conversion with open-source programs already on the PC (FFmpeg, ImageMagick, Pandoc, LibreOffice); Quicklight
/// downloads none of them. Plain picture formats also work without any, through Windows' own codecs. The program only ever
/// sees a copy named in.&lt;ext&gt; in a fresh folder of the sandbox, and the result becomes a new file of the edit-mode folder.
/// </summary>
public sealed class ConvertTools(EditSessions sessions, Func<string, string?>? find = null) : IAgentTools
{
    const long MaxBytes = 2L * 1024 * 1024 * 1024;
    static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);

    static readonly string[] Pictures = ["png", "jpg", "jpeg", "gif", "bmp", "webp", "tif", "tiff", "heic", "ico"];
    static readonly string[] Media = ["mp4", "mov", "mkv", "webm", "avi", "mp3", "m4a", "wav", "flac", "ogg", "aac"];
    static readonly string[] Office = ["docx", "doc", "odt", "rtf", "xlsx", "xls", "ods", "pptx", "ppt", "odp", "csv"];
    static readonly Dictionary<string, string> PandocFrom = new() { ["md"] = "markdown", ["markdown"] = "markdown", ["txt"] = "markdown", ["html"] = "html", ["htm"] = "html", ["docx"] = "docx", ["odt"] = "odt", ["epub"] = "epub", ["rst"] = "rst" };
    static readonly Dictionary<string, string> PandocTo = new() { ["md"] = "gfm", ["html"] = "html", ["docx"] = "docx", ["odt"] = "odt", ["epub"] = "epub", ["rst"] = "rst", ["txt"] = "plain" };

    static readonly AgentTool Convert = new("convert_file",
        "Converts a file to another format, chosen by the output file's extension: pictures (png jpg gif bmp webp tif heic ico, and picture to pdf), video and audio (mp4 mov mkv webm avi mp3 m4a wav flac ogg aac), documents (md html docx odt epub rst txt), office files and documents to pdf. " +
        "Uses FFmpeg, ImageMagick, Pandoc or LibreOffice if installed. Writes a new file in the edit-mode folder (start_edit_mode first) and never overwrites.",
        FormatKit.Schema(new()
        {
            ["path"] = FormatKit.Prop("string", "File to convert (relative to the edit-mode folder, or absolute)"),
            ["output"] = FormatKit.Prop("string", "New file, relative to the edit-mode folder; its extension is the target format"),
        }, "path", "output"), ToolRisk.Write);

    string _conv = "";

    public IReadOnlyList<AgentTool> Tools { get; } = [Convert];

    public int Priority => 25;

    public string? PathBase => sessions.For(_conv)?.Root;

    public void Prepare(TurnContext turn) => _conv = turn.ConversationId;

    public string Describe(string name, JsonObject args) =>
        $"파일 변환: {AgentDesktopTools.Clean(FormatKit.Opt(args, "path") ?? "", 60)} → {AgentDesktopTools.Clean(FormatKit.Opt(args, "output") ?? "", 60)}";

    public async Task<string> CallAsync(string name, JsonObject args, CancellationToken ct)
    {
        try { return await RunAsync(args, sessions.For(_conv), ct); }
        catch (Exception ex) when (FormatKit.Explain(ex) is not null) { return FormatKit.Explain(ex)!; }
    }

    static string Extension(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

    async Task<string> RunAsync(JsonObject args, EditWorkspace? ws, CancellationToken ct)
    {
        if (ws is null) throw new InvalidOperationException(FormatKit.NoWorkspace);
        var source = FormatKit.Locate(ws, FormatKit.Str(args, "path")).Physical;
        var rel = ws.Resolve(FormatKit.Str(args, "output"));
        if (ws.Exists(rel)) throw new ArgumentException("이미 있는 파일입니다: " + rel);
        string from = Extension(source), to = Extension(rel);
        if (new FileInfo(source).Length > MaxBytes) throw new ArgumentException("파일이 너무 큽니다 (최대 2GB).");

        var work = Directory.CreateDirectory(Path.Combine(ws.Sandbox, "convert", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var input = Path.Combine(work, "in." + from);
            var output = Path.Combine(work, "out." + to);
            File.Copy(source, input);
            File.SetAttributes(input, FileAttributes.Normal);
            var (failed, note) = await ConvertAsync(input, output, from, to, work, ct);
            if (failed is not null) return failed;
            if (!File.Exists(output) || new FileInfo(output).Length == 0) return "변환하지 못했습니다: 결과 파일이 만들어지지 않았습니다.";
            File.Move(output, ws.PathToWrite(rel), overwrite: true);
            return $"변환했습니다: {rel}{note}";
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Picks the program for the pair. Failed is the text for the model, or null when the output should be there.</summary>
    async Task<(string? Failed, string Note)> ConvertAsync(string input, string output, string from, string to, string work, CancellationToken ct)
    {
        var program = find ?? Toolchain.Find;

        if (Pictures.Contains(from) && (Pictures.Contains(to) || to == "pdf"))
        {
            // The coder is named, so the content cannot pick another one (ImageMagick has coders that read other files).
            if (program("magick") is { } magick) return (await Run(magick, [$"{from}:{input}", $"{to}:{output}"], work, ct), "");
            Guid? encoder = to switch
            {
                "png" => BitmapEncoder.PngEncoderId, "jpg" or "jpeg" => BitmapEncoder.JpegEncoderId, "gif" => BitmapEncoder.GifEncoderId,
                "bmp" => BitmapEncoder.BmpEncoderId, "tif" or "tiff" => BitmapEncoder.TiffEncoderId, _ => null,
            };
            if (encoder is null) return (Missing("ImageMagick", "ImageMagick.ImageMagick"), "");
            await WindowsAsync(input, output, encoder.Value, ct);
            return (null, from == "gif" ? " (첫 장면만)" : "");
        }

        if (Media.Contains(from) && (Media.Contains(to) || to == "gif"))
        {
            if (program("ffmpeg") is not { } ffmpeg) return (Missing("FFmpeg", "Gyan.FFmpeg"), "");
            // protocol_whitelist: a playlist dressed up as a video cannot make it reach the network.
            return (await Run(ffmpeg, ["-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file", "-i", input, output], work, ct), "");
        }

        if (to == "pdf" && (Office.Contains(from) || PandocFrom.ContainsKey(from)))
        {
            if (program("soffice.com") is not { } soffice) return (Missing("LibreOffice", "TheDocumentFoundation.LibreOffice"), "");
            if (from is "md" or "markdown" or "rst" or "epub")
            {
                var middle = Path.Combine(work, "in.docx");
                if (await Pandoc(program, input, middle, from, "docx", work, ct) is { } failed) return (failed, "");
                input = middle;
            }
            return (await Office_(soffice, input, output, "pdf", work, ct), "");
        }

        if (PandocFrom.ContainsKey(from) && PandocTo.ContainsKey(to))
            return (await Pandoc(program, input, output, from, to, work, ct), from is "md" or "markdown" or "html" or "htm" ? " (그림 등 다른 파일은 안전을 위해 넣지 않음)" : "");

        if (Office.Contains(from) && (to is "docx" or "xlsx" or "pptx" or "csv" or "odt" or "ods" or "odp"))
        {
            if (program("soffice.com") is not { } soffice) return (Missing("LibreOffice", "TheDocumentFoundation.LibreOffice"), "");
            return (await Office_(soffice, input, output, to, work, ct), "");
        }

        return ($"{from} → {to} 변환은 지원하지 않습니다.", "");
    }

    static string Missing(string name, string winget) => $"이 변환에는 {name} 가 필요합니다. 설치되어 있지 않습니다. 설치: winget install {winget}";

    static async Task<string?> Run(string program, string[] args, string work, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(program, args, work, Limit, ct, 4_000);
        if (r.TimedOut) return "변환이 10분을 넘겨 중단했습니다.";
        return r.ExitCode == 0 ? null : "변환하지 못했습니다: " + r.Output.Trim();
    }

    // --sandbox: pandoc reads only the file named here, so a document cannot pull other files or web addresses into the result.
    static async Task<string?> Pandoc(Func<string, string?> program, string input, string output, string from, string to, string work, CancellationToken ct) =>
        program("pandoc") is { } pandoc
            ? await Run(pandoc, ["--sandbox", "-s", "-f", PandocFrom[from], "-t", PandocTo[to], "-o", output, input], work, ct)
            : Missing("Pandoc", "JohnMacFarlane.Pandoc");

    static async Task<string?> Office_(string soffice, string input, string output, string to, string work, CancellationToken ct)
    {
        var made = Path.Combine(work, "made");
        // Its own profile: the user's settings and a running LibreOffice are left alone.
        var profile = "-env:UserInstallation=" + new Uri(Path.Combine(work, "profile")).AbsoluteUri;
        if (await Run(soffice, [profile, "--headless", "--norestore", "--convert-to", to, "--outdir", made, input], work, ct) is { } failed) return failed;
        var result = Path.Combine(made, Path.GetFileNameWithoutExtension(input) + "." + to);
        if (File.Exists(result)) File.Move(result, output);
        return null;
    }

    // ponytail: first frame only, and a transparent picture saved as jpg gets a black background; ImageMagick does both properly
    static async Task WindowsAsync(string input, string output, Guid encoderId, CancellationToken ct)
    {
        try
        {
            using var source = new InMemoryRandomAccessStream();
            await source.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(await File.ReadAllBytesAsync(input, ct)));
            source.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(source);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            using var target = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(encoderId, target);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
            target.Seek(0);
            var bytes = new byte[target.Size];
            await target.AsStreamForRead().ReadExactlyAsync(bytes, ct);
            await File.WriteAllBytesAsync(output, bytes, ct);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or IOException or UnauthorizedAccessException or OutOfMemoryException)) // WIC throws COM errors
        {
            throw new InvalidDataException("그림을 읽지 못했습니다 (깨졌거나 Windows 가 모르는 형식).");
        }
    }
}
