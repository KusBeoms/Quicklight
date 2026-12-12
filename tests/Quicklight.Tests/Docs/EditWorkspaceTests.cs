using System.Text;
using Quicklight.Core.Docs;

namespace Quicklight.Tests;

public class EditWorkspaceTests : IDisposable
{
    readonly string _base = Path.Combine(Path.GetTempPath(), "ql-ws-" + Guid.NewGuid().ToString("N"));
    string RootDir => Path.Combine(_base, "root");
    string SandboxBase => Path.Combine(_base, "sb");

    public EditWorkspaceTests() => Directory.CreateDirectory(RootDir);
    public void Dispose() => Directory.Delete(_base, true);

    string Orig(string rel, string? text = null)
    {
        var p = Path.Combine(RootDir, rel);
        if (text is not null) { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
        return p;
    }

    // Never the real recycle bin or %LOCALAPPDATA%: a temp sandbox and a plain delete.
    EditWorkspace Start()
    {
        var ws = EditWorkspace.Start(RootDir, SandboxBase, _base);
        ws.Recycler = File.Delete;
        return ws;
    }

    static string Read(EditWorkspace ws, string rel) => File.ReadAllText(ws.PathToRead(rel));

    [Fact]
    public void Original_untouched_until_apply()
    {
        Orig("a.txt", "old");
        var ws = Start();
        File.WriteAllText(ws.PathToWrite("a.txt"), "new");
        ws.Delete("a.txt");
        ws.Create("b.txt", Encoding.UTF8.GetBytes("b"));
        Assert.Equal("old", File.ReadAllText(Orig("a.txt")));
        Assert.False(File.Exists(Orig("b.txt")));
        Assert.True(File.Exists(Path.Combine(ws.Sandbox, "state.json")));
    }

    [Fact]
    public void List_merges_overlay_and_tombstones()
    {
        Orig("a.txt", "a"); Orig("b.txt", "b"); Orig("c.txt", "c");
        var ws = Start();
        File.WriteAllText(ws.PathToWrite("a.txt"), "a2");
        ws.Delete("b.txt");
        ws.Create("n.txt", [1]);
        var list = ws.List().ToDictionary(e => e.Path, e => e.Change);
        Assert.Equal(3, list.Count);
        Assert.Equal(ChangeKind.Modified, list["a.txt"]);
        Assert.Equal(ChangeKind.Added, list["n.txt"]);
        Assert.Null(list["c.txt"]);
        Assert.False(ws.Exists("b.txt"));
    }

    [Fact]
    public void Undo_restores_previous_step()
    {
        Orig("a.txt", "0");
        var ws = Start();
        File.WriteAllText(ws.PathToWrite("a.txt"), "1");
        File.WriteAllText(ws.PathToWrite("a.txt"), "2");
        Assert.Equal(1, ws.Undo(1));
        Assert.Equal("1", Read(ws, "a.txt"));
        Assert.Equal(1, ws.Undo(5));
        Assert.Equal("0", Read(ws, "a.txt"));
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public void Undo_of_create_removes_file()
    {
        var ws = Start();
        ws.Create(@"sub\x.txt", [1]);
        Assert.True(ws.Exists(@"sub\x.txt"));
        Assert.Equal(1, ws.Undo());
        Assert.False(ws.Exists(@"sub\x.txt"));
        Assert.Equal(0, ws.Undo());
    }

    [Fact]
    public void Undo_of_move_and_delete_brings_files_back()
    {
        Orig("a.txt", "a"); Orig("b.txt", "b");
        var ws = Start();
        ws.Move("a.txt", "c.txt");
        ws.Delete("b.txt");
        Assert.Contains(ws.Changes(), c => c is { Path: "c.txt", Kind: ChangeKind.Moved, From: "a.txt" });
        Assert.Equal(2, ws.Undo(2));
        Assert.True(ws.Exists("a.txt") && ws.Exists("b.txt"));
        Assert.False(ws.Exists("c.txt"));
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public void Apply_writes_and_recycles()
    {
        Orig("a.txt", "a"); Orig("b.txt", "b"); Orig("c.txt", "c");
        var ws = Start();
        File.WriteAllText(ws.PathToWrite("a.txt"), "a2");
        ws.Delete("b.txt");
        ws.Create(@"d\n.txt", Encoding.UTF8.GetBytes("n"));
        ws.Move("c.txt", "m.txt");
        var r = ws.Apply();
        Assert.Equal(["a.txt", @"d\n.txt", "m.txt"], r.Written.Order());
        Assert.Equal(["b.txt", "c.txt"], r.Deleted.Order());
        Assert.Empty(r.Conflicts);
        Assert.Equal("a2", File.ReadAllText(Orig("a.txt")));
        Assert.Equal("n", File.ReadAllText(Orig(@"d\n.txt")));
        Assert.Equal("c", File.ReadAllText(Orig("m.txt")));
        Assert.False(File.Exists(Orig("b.txt")));
        Assert.False(File.Exists(Orig("c.txt")));
        Assert.Empty(ws.Changes());
    }

    [Fact]
    public void Apply_skips_file_changed_since_fork()
    {
        Orig("a.txt", "a"); Orig("b.txt", "b"); Orig("c.txt", "c"); Orig("e.txt", "e");
        var ws = Start();
        File.WriteAllText(ws.PathToWrite("a.txt"), "mine");
        File.WriteAllText(ws.PathToWrite("b.txt"), "b2");
        ws.Move("c.txt", "m.txt");
        ws.Delete("e.txt");
        File.WriteAllText(Orig("a.txt"), "outside");
        File.WriteAllText(Orig("c.txt"), "outside c");
        File.WriteAllText(Orig("e.txt"), "outside e");
        var r = ws.Apply();
        Assert.Equal(["a.txt", "c.txt", "e.txt", "m.txt"], r.Conflicts.Order());
        Assert.Equal("outside e", File.ReadAllText(Orig("e.txt")));
        Assert.Equal(["b.txt"], r.Written);
        Assert.Empty(r.Deleted);
        Assert.Equal("outside", File.ReadAllText(Orig("a.txt")));
        Assert.Equal("outside c", File.ReadAllText(Orig("c.txt")));
        Assert.False(File.Exists(Orig("m.txt")));
        Assert.Equal("b2", File.ReadAllText(Orig("b.txt")));
        Assert.Equal("mine", Read(ws, "a.txt")); // the conflict stays in the sandbox
    }

    [Fact]
    public void SaveAs_copies_only_changes()
    {
        Orig("a.txt", "a"); Orig("c.txt", "c");
        var ws = Start();
        File.WriteAllText(ws.PathToWrite("a.txt"), "a2");
        ws.Create(@"s\n.txt", [1]);
        var dest = Path.Combine(_base, "out");
        var r = ws.SaveAs(dest);
        Assert.Equal(["a.txt", @"s\n.txt"], r.Written.Order());
        Assert.Equal("a2", File.ReadAllText(Path.Combine(dest, "a.txt")));
        Assert.True(File.Exists(Path.Combine(dest, @"s\n.txt")));
        Assert.False(File.Exists(Path.Combine(dest, "c.txt")));
        Assert.Equal("a", File.ReadAllText(Orig("a.txt")));
        Assert.Throws<ArgumentException>(() => ws.SaveAs(Path.Combine(RootDir, "x")));
    }

    [Fact]
    public void SaveAs_never_overwrites_existing_files()
    {
        Orig("a.txt", "a"); Orig("c.txt", "c");
        var ws = Start();
        File.WriteAllText(ws.PathToWrite("a.txt"), "a2");
        ws.Create("n.txt", [1]);
        var dest = Path.Combine(_base, "out");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "a.txt"), "theirs");
        var r = ws.SaveAs(dest);
        Assert.Equal(["a.txt"], r.Conflicts);
        Assert.Equal(["n.txt"], r.Written);
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(dest, "a.txt")));
    }

    [Fact]
    public void SaveAs_rejects_folder_holding_root()
    {
        Orig("a.txt", "a");
        var ws = Start();
        File.WriteAllText(ws.PathToWrite("a.txt"), "a2");
        File.WriteAllText(Path.Combine(_base, "a.txt"), "parent's"); // the root's parent with the same relative path
        Assert.Throws<ArgumentException>(() => ws.SaveAs(_base));
        Assert.Equal("parent's", File.ReadAllText(Path.Combine(_base, "a.txt")));
        Assert.Equal("a", File.ReadAllText(Orig("a.txt")));
    }

    [Theory]
    [InlineData(@"..\x")]
    [InlineData(@"a\..\..\x")]
    [InlineData(@"C:\Windows\a")]
    [InlineData("a:stream")]
    [InlineData("b.txt:stream")]
    [InlineData(@"\x")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData(@"a\COM1.log")]
    [InlineData("lpt9")]
    [InlineData("aux. ")]
    public void Resolve_rejects_escape(string path)
    {
        var ws = Start();
        Assert.Throws<ArgumentException>(() => ws.Resolve(path));
    }

    /// <summary>A junction RootDir\name → _base\elsewhere (needs no admin rights, unlike a symbolic link). Returns the target.</summary>
    string Junction(string name)
    {
        var target = Path.Combine(_base, "elsewhere");
        Directory.CreateDirectory(target);
        var link = Path.Combine(RootDir, name);
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false })!) p.WaitForExit();
        Assert.True(Directory.Exists(link));
        return target;
    }

    [Fact]
    public void Resolve_rejects_junction_below_root()
    {
        Junction("j");
        try
        {
            var ws = Start();
            Assert.Throws<ArgumentException>(() => ws.Resolve(@"j\x.txt"));
        }
        finally { Directory.Delete(Path.Combine(RootDir, "j")); }
    }

    [Fact]
    public void Apply_does_not_follow_junction_made_after_edit()
    {
        var ws = Start();
        ws.Create(@"d\n.txt", [1]);
        var target = Junction("d");
        try
        {
            var r = ws.Apply();
            Assert.Equal([@"d\n.txt"], r.Conflicts);
            Assert.Empty(r.Written);
            Assert.False(File.Exists(Path.Combine(target, "n.txt")));
        }
        finally { Directory.Delete(Path.Combine(RootDir, "d")); }
    }

    [Fact]
    public void Resolve_accepts_absolute_inside_root()
    {
        var ws = Start();
        Assert.Equal(@"a\b.txt", ws.Resolve(Path.Combine(RootDir, "a/b.txt")));
        Assert.Equal(@"a\b.txt", ws.Resolve("a/b.txt"));
        Assert.Equal(@"a\b.txt", ws.Resolve(@".\a\\b.txt"));
        Assert.Equal("", ws.Resolve(RootDir));
    }

    [Fact]
    public void List_caps_entries()
    {
        for (int i = 0; i < 600; i++) File.WriteAllText(Path.Combine(RootDir, $"f{i}.txt"), "");
        var ws = Start();
        Assert.Equal(500, ws.List(max: 500).Count);
        Assert.Equal(600, ws.List(max: 1000).Count);
        Assert.Throws<ArgumentException>(() => ws.List(pattern: @"..\*"));
    }

    [Fact]
    public void Diff_shows_changed_lines()
    {
        Orig("a.txt", "x\nold\ny\n");
        var ws = Start();
        File.WriteAllText(ws.PathToWrite("a.txt"), "x\nnew\ny\n");
        var d = ws.Diff("a.txt");
        Assert.Contains("\n-old\n", d);
        Assert.Contains("\n+new\n", d);
        Assert.Contains("@@ -1,3 +1,3 @@", d);
        Assert.Contains("+new", ws.Diff());
    }

    [Fact]
    public void PurgeOlderThan_removes_only_old_sandboxes()
    {
        var oldWs = Start();
        var newWs = Start();
        File.SetLastWriteTimeUtc(Path.Combine(oldWs.Sandbox, "state.json"), DateTime.UtcNow.AddDays(-8));
        Assert.Equal(1, EditWorkspace.PurgeOlderThan(TimeSpan.FromDays(7), SandboxBase));
        Assert.False(Directory.Exists(oldWs.Sandbox));
        Assert.True(Directory.Exists(newWs.Sandbox));
    }

    [Fact]
    public void Start_rejects_files_and_paths_outside_user_root()
    {
        Orig("a.txt", "a");
        Assert.Throws<ArgumentException>(() => EditWorkspace.Start(Orig("a.txt"), SandboxBase, _base));
        Assert.Throws<ArgumentException>(() => EditWorkspace.Start(RootDir, SandboxBase, Path.Combine(_base, "other")));
    }
}
