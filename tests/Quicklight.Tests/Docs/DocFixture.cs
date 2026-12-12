using System.Text.Json.Nodes;
using Quicklight.Core.Docs;
using Quicklight.Core.Docs.Formats;

namespace Quicklight.Tests;

/// <summary>Temp folders for the document tool tests: never the real sandbox, recycle bin or user data.</summary>
public sealed class DocFixture : IDisposable
{
    public string Base { get; } = Path.Combine(Path.GetTempPath(), "ql-doc-" + Guid.NewGuid().ToString("N"));
    /// <summary>
    /// A fresh folder in the profile root, deleted afterwards: outside edit mode read tools refuse AppData (%TEMP%) and
    /// dot-named folders (this worktree lives under .claude).
    /// </summary>
    public string Outside { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ql-docout-" + Guid.NewGuid().ToString("N"));
    public string Root => Path.Combine(Base, "root");
    public EditSessions Sessions { get; }

    public DocFixture()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Outside);
        Sessions = new EditSessions(Path.Combine(Base, "sb"), Base, File.Delete);
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    }

    public void Dispose()
    {
        try { Quicklight.Core.Docs.Formats.Code.RunCopy.RemoveTree(Base); } // run copies hold junctions: Directory.Delete throws on those
        finally { Directory.Delete(Outside, true); }
    }

    public EditWorkspace Start(string conv = "c1") => Sessions.Start(conv, Root);

    public string Write(string rel, string text) => Write(rel, System.Text.Encoding.UTF8.GetBytes(text));

    public string Write(string rel, byte[] bytes)
    {
        var path = Path.Combine(Root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public static Task<string> Call(IFormatTools t, string name, EditWorkspace? ws, object args) =>
        t.CallAsync(name, System.Text.Json.JsonSerializer.SerializeToNode(args)!.AsObject(), ws, default);

    /// <summary>The text of a file as edit mode shows it now.</summary>
    public static string Current(EditWorkspace ws, string rel) => File.ReadAllText(ws.PathToRead(rel));
}
