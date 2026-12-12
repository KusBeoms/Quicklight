using Quicklight.Core.Ai;
using Quicklight.Core.Docs;
using Quicklight.Core.Docs.Formats;
using Quicklight.Core.Docs.Formats.Code;

namespace Quicklight.Tests;

public sealed class ActivityTextTests
{
    [Fact]
    public void At_least_150_distinct() => Assert.True(ActivityText.Templates.Distinct().Count() >= 150);

    [Fact]
    public void Every_tool_has_specific_text()
    {
        IFormatTools[] formats =
        [
            new TxtTools(), new MarkdownTools(), new DocxTools(), new XlsxTools(), new PdfTools(), new HtmlTools(), new CssTools(),
            new JsonTools(), new JavaScriptTools(), new TypeScriptTools(), new PythonTools(), new JavaTools(), new CTools(), new CppTools(), new CSharpTools(), new RustTools(),
        ];
        // The launcher, screen and computer-control sets need the app or an installed program: listed by name.
        string[] listed =
        [
            "search", "search_files", "convert_currency", "calculate", "convert_unit", "date_calc", "list_windows", "recent_files", "open", "reveal",
            "web_search", "read_page", "get_context", "look_at_screen", "arrange_window", "set_timer", "set_reminder", "list_timers", "cancel_timer",
            "system_control", "system_info", "process_status", "read_clipboard", "copy_text", "read_file", "list_folder", "organize", "undo_last_organize",
            "run_command", "convert_file", "open_document", "start_edit_mode", "ws_list", "ws_read", "ws_create", "ws_write_text", "ws_move", "ws_delete", "ws_diff", "ws_undo", "ws_finish",
            "ui_snapshot", "ui_find", "ui_click", "ui_set_value", "ui_press", "ui_launch", "ui_list_windows", "ui_screenshot",
        ];
        var missing = listed.Concat(formats.SelectMany(f => f.Tools).Select(t => t.Name)).Where(n => !ActivityText.HasSpecific(n)).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Folder_name_used() => Assert.Equal("Quicklight 폴더에서 검색 중", ActivityText.ForTool("search_files", new() { ["query"] = @"path:C:\Project\Quicklight foo" }, 0));

    [Fact]
    public void Quoted_folder() => Assert.StartsWith("My Docs", ActivityText.ForTool("search_files", new() { ["query"] = "path:\"C:\\My Docs\" x" }, 0));

    [Fact]
    public void Word_write() => Assert.Contains("Word", ActivityText.ForTool("docx_insert_paragraph", new(), 0));

    [Fact]
    public void Never_longer_than_max()
    {
        Assert.All(ActivityText.Templates, t => Assert.InRange(t.Length, 1, ActivityText.MaxChars));
        var longName = ActivityText.ForTool("list_folder", new() { ["path"] = @"C:\" + new string('a', 60) }, 0);
        Assert.True(longName.Length <= ActivityText.MaxChars, longName);
    }

    [Fact]
    public void Consecutive_seeds_differ() => Assert.NotEqual(ActivityText.Thinking(0), ActivityText.Thinking(1));
}
