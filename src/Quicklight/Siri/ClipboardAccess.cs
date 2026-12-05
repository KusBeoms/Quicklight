using System.Windows;

namespace Quicklight.Siri;

/// <summary>The clipboard for the AI's tools: it only works on the UI thread.</summary>
static class ClipboardAccess
{
    public static string Read() => Application.Current.Dispatcher.Invoke(() =>
    {
        // Password managers mark what they copy with this: it is not for anyone watching the clipboard.
        if (Clipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing")) return "클립보드에 비밀로 표시된 내용이 있어 읽지 않았습니다.";
        if (Clipboard.ContainsText()) return Clipboard.GetText();
        if (Clipboard.ContainsFileDropList()) return "복사한 파일:\n" + string.Join("\n", Clipboard.GetFileDropList().Cast<string>().Take(50));
        return Clipboard.ContainsImage() ? "클립보드에 이미지가 있습니다 (글은 없음)." : "클립보드가 비어 있습니다.";
    });

    public static void Write(string text) => Application.Current.Dispatcher.Invoke(() => Clipboard.SetText(text));
}
