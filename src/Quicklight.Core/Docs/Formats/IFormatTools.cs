using System.Text.Json.Nodes;
using Quicklight.Core.Ai;

namespace Quicklight.Core.Docs.Formats;

/// <summary>
/// The tools of one document format (or of a family: txt_*, md_*, docx_* …), offered by <see cref="DocumentTools"/> once a file
/// of that format is in play. Tool names start with the format prefix. Tools that write need <paramref name="ws"/> (edit mode) and
/// give <see cref="FormatKit.NoWorkspace"/> without it; tools that only read take an absolute path then (the DesktopTools.CheckReadable rule).
/// </summary>
public interface IFormatTools
{
    /// <summary>The formats that bring these tools in (a Markdown set also serves .txt tools by listing them itself).</summary>
    IReadOnlyList<DocFormat> Formats { get; }

    /// <summary>In a fixed order: the same tools give the same JSON, so the prompt cache holds.</summary>
    IReadOnlyList<AgentTool> Tools { get; }

    /// <summary>The result as text. What the model got wrong (a bad line number, a missing file, no edit mode) is text too: wrap the body in <see cref="FormatKit.Guard"/>.</summary>
    Task<string> CallAsync(string name, JsonObject args, EditWorkspace? ws, CancellationToken ct);

    /// <summary>One short Korean line for the consent dialog.</summary>
    string Describe(string name, JsonObject args);
}
