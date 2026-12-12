using System.Text;

namespace Quicklight.Core.Docs.Formats;

/// <summary>
/// A text file read so that saving it again changes nothing but what was edited: the same encoding (BOM, else strict UTF-8,
/// else CP949), BOM and dominant line ending. <see cref="Text"/> always has '\n' line breaks (see <see cref="LineEdits"/>); Save
/// writes <see cref="NewLine"/> instead. Whether the file ended with a line break is part of the text. Lines that used
/// the other line ending take the dominant one.
/// </summary>
public sealed record TextFile(string Text, Encoding Encoding, bool Bom, string NewLine)
{
    /// <summary>Bigger files are not edited as one string.</summary>
    public const int MaxBytes = 8 * 1024 * 1024;

    static TextFile() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // CP949 is not built in

    static Encoding Utf8() => new UTF8Encoding(false, true);
    static Encoding Cp949() => Encoding.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    public static TextFile Load(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxBytes) throw new InvalidDataException($"파일이 너무 커서 다룰 수 없습니다 ({info.Length / 1024 / 1024}MB, 최대 {MaxBytes / 1024 / 1024}MB): {Path.GetFileName(path)}");
        var bytes = File.ReadAllBytes(path);
        Encoding encoding;
        int skip = 0;
        bool bom = true;
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) { encoding = Utf8(); skip = 3; }
        else if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) { encoding = new UnicodeEncoding(false, false, true); skip = 2; }
        else if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) { encoding = new UnicodeEncoding(true, false, true); skip = 2; }
        else
        {
            bom = false;
            if (Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, 8192)) >= 0) throw new InvalidDataException("글자 파일이 아닙니다: " + Path.GetFileName(path));
            encoding = Utf8();
        }
        string text;
        try { text = encoding.GetString(bytes, skip, bytes.Length - skip); }
        catch (DecoderFallbackException) when (!bom)
        {
            encoding = Cp949();
            try { text = encoding.GetString(bytes); }
            catch (DecoderFallbackException) { throw new InvalidDataException("글자를 읽을 수 없는 파일입니다 (UTF-8, CP949 가 아님): " + Path.GetFileName(path)); }
        }
        catch (DecoderFallbackException) { throw new InvalidDataException("글자를 읽을 수 없는 파일입니다: " + Path.GetFileName(path)); }

        int crlf = 0, lf = 0;
        for (int i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1))
            if (i > 0 && text[i - 1] == '\r') crlf++; else lf++;
        var newLine = crlf == 0 && lf == 0 ? Environment.NewLine : crlf > lf ? "\r\n" : "\n";
        return new(text.Replace("\r\n", "\n"), encoding, bom, newLine);
    }

    byte[] Encode()
    {
        try { return Encoding.GetBytes(NewLine == "\n" ? Text : Text.Replace("\n", NewLine)); }
        catch (EncoderFallbackException ex) { throw new InvalidOperationException($"이 파일의 인코딩({Encoding.EncodingName})으로 쓸 수 없는 글자가 있습니다: '{ex.CharUnknown}'. 파일을 바꾸지 않았습니다."); }
    }

    /// <summary>Throws InvalidOperationException when <see cref="Encoding"/> cannot hold the text (check before touching any file).</summary>
    public void CheckEncodable() => Encode();

    /// <summary>Writes to a temporary file next to <paramref name="path"/> and moves it over, so a crash leaves the old file whole.</summary>
    public void Save(string path)
    {
        var body = Encode();
        var preamble = !Bom ? [] : Encoding.CodePage switch { 65001 => new byte[] { 0xEF, 0xBB, 0xBF }, 1200 => [0xFF, 0xFE], 1201 => [0xFE, 0xFF], _ => [] };
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                f.Write(preamble);
                f.Write(body);
                f.Flush(true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
