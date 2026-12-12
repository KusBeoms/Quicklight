using Quicklight.Core.Docs;
using Quicklight.Core.Docs.Formats.Code;
using Quicklight.Core.Native;

namespace Quicklight.Tests;

/// <summary>The run copy: overlay and tombstones applied, big folders junctioned, nothing ever deleted or written through a junction. Temp folders only.</summary>
public class RunCopyTests : IDisposable
{
    readonly DocFixture _f = new();

    public void Dispose() => _f.Dispose();

    static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    string Outside(string name)
    {
        var dir = Path.Combine(_f.Base, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "keep.txt"), "precious");
        return dir;
    }

    [Fact]
    public void Materialize_refuses_over_cap()
    {
        for (int i = 0; i < 11; i++) _f.Write($"f{i}.txt", "x");
        var ws = _f.Start();

        var ex = Assert.Throws<InvalidOperationException>(() => RunCopy.Materialize(ws, maxFiles: 10));

        Assert.Equal("폴더가 너무 커서 실행 사본을 만들 수 없습니다", ex.Message);
        Assert.False(Directory.Exists(RunCopy.Dir(ws))); // refused before anything was written
        Assert.Throws<InvalidOperationException>(() => RunCopy.Materialize(ws, maxBytes: 10));
    }

    [Fact]
    public void Cap_counts_what_is_copied_after_tombstones_not_junctioned_files()
    {
        for (int i = 0; i < 11; i++) _f.Write($"f{i}.txt", "x");
        for (int i = 0; i < 50; i++) _f.Write($@"node_modules\p\{i}.js", "x");
        var ws = _f.Start();
        ws.Delete("f0.txt");

        var run = RunCopy.Materialize(ws, maxFiles: 10);

        Assert.Equal(10, Directory.GetFiles(run).Length);
    }

    [Fact]
    public void Materialize_applies_overlay_and_tombstones()
    {
        _f.Write("a.txt", "old");
        _f.Write("b.txt", "gone");
        _f.Write(@"sub\d.txt", "moving");
        var ws = _f.Start();
        File.WriteAllText(ws.PathToWrite("a.txt"), "new");
        ws.Delete("b.txt");
        ws.Create(@"sub\c.txt", "made"u8.ToArray());
        ws.Move(@"sub\d.txt", @"moved\e.txt");

        var run = RunCopy.Materialize(ws);

        Assert.Equal("new", File.ReadAllText(Path.Combine(run, "a.txt")));
        Assert.False(File.Exists(Path.Combine(run, "b.txt")));
        Assert.Equal("made", File.ReadAllText(Path.Combine(run, @"sub\c.txt")));
        Assert.False(File.Exists(Path.Combine(run, @"sub\d.txt")));
        Assert.Equal("moving", File.ReadAllText(Path.Combine(run, @"moved\e.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(_f.Root, "a.txt"))); // originals untouched
        Assert.True(File.Exists(Path.Combine(_f.Root, "b.txt")));
        Assert.StartsWith(ws.Sandbox, run);
    }

    [Fact]
    public void Materialize_junctions_node_modules()
    {
        _f.Write(@"node_modules\pkg\index.js", "module.exports = 1;");
        _f.Write(@"app\.venv\lib.py", "x");
        _f.Write("main.js", "require('pkg')");
        var ws = _f.Start();

        var run = RunCopy.Materialize(ws);

        var link = Path.Combine(run, "node_modules");
        Assert.True(IsLink(link));
        Assert.Equal(Path.Combine(_f.Root, "node_modules"), new DirectoryInfo(link).LinkTarget!.Replace(@"\??\", ""), ignoreCase: true);
        Assert.Equal("module.exports = 1;", File.ReadAllText(Path.Combine(link, @"pkg\index.js")));
        Assert.True(IsLink(Path.Combine(run, @"app\.venv"))); // at any depth
        Assert.False(IsLink(Path.Combine(run, "app")));
        Assert.True(File.Exists(Path.Combine(run, "main.js")));
    }

    [Fact]
    public void Junction_target_survives_deleting_the_run_copy()
    {
        _f.Write(@"node_modules\pkg\index.js", "keep me");
        var ws = _f.Start();
        var run = RunCopy.Materialize(ws);

        RunCopy.RemoveTree(run);
        Assert.False(Directory.Exists(run));
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(_f.Root, @"node_modules\pkg\index.js")));

        RunCopy.Materialize(ws);
        ws.Discard();
        Assert.False(Directory.Exists(ws.Sandbox));
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(_f.Root, @"node_modules\pkg\index.js")));
    }

    [Fact]
    public void Purge_keeps_junction_targets()
    {
        _f.Write(@"node_modules\pkg\index.js", "keep me");
        var ws = _f.Start();
        RunCopy.Materialize(ws);
        File.SetLastWriteTimeUtc(Path.Combine(ws.Sandbox, "state.json"), DateTime.UtcNow.AddDays(-30));

        Assert.Equal(1, EditWorkspace.PurgeOlderThan(TimeSpan.FromDays(7), Path.Combine(_f.Base, "sb")));

        Assert.False(Directory.Exists(ws.Sandbox));
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(_f.Root, @"node_modules\pkg\index.js")));
    }

    [Fact]
    public void Net_recursive_delete_never_enters_a_junction_but_throws_on_it()
    {
        // Why RemoveTree exists: on .NET 8 Directory.Delete(recursive) does not walk into a junction, but it tries
        // DeleteVolumeMountPoint on it first and throws when that fails, so a sandbox with a run copy could not be discarded.
        var target = Outside("victim");
        var top = Path.Combine(_f.Base, "top");
        Directory.CreateDirectory(top);
        Junction.Create(Path.Combine(top, "link"), target);

        try { Directory.Delete(top, true); } catch (UnauthorizedAccessException) { }
        Assert.Equal("precious", File.ReadAllText(Path.Combine(target, "keep.txt")));

        RunCopy.RemoveTree(top);
        Assert.False(Directory.Exists(top));
        Assert.Equal("precious", File.ReadAllText(Path.Combine(target, "keep.txt")));
    }

    [Fact]
    public void Second_materialize_syncs_changes_and_removals()
    {
        _f.Write("a.txt", "one");
        _f.Write("keep.txt", "same");
        _f.Write("c.txt", "c");
        var ws = _f.Start();
        var run = RunCopy.Materialize(ws);
        var keep = Path.Combine(run, "keep.txt");
        // Same size and time, other bytes: only size and time are compared, so it is left alone.
        var stamp = File.GetLastWriteTimeUtc(keep);
        File.WriteAllText(keep, "SAME");
        File.SetLastWriteTimeUtc(keep, stamp);
        File.WriteAllText(Path.Combine(run, "made-by-a-run.txt"), "x");
        Directory.CreateDirectory(Path.Combine(run, @"out\deep"));
        File.WriteAllText(Path.Combine(run, @"out\deep\x.txt"), "x");

        File.WriteAllText(ws.PathToWrite("a.txt"), "two!");
        ws.Delete("c.txt");
        Assert.Equal(run, RunCopy.Materialize(ws));

        Assert.Equal("two!", File.ReadAllText(Path.Combine(run, "a.txt")));
        Assert.False(File.Exists(Path.Combine(run, "c.txt")));
        Assert.Equal("SAME", File.ReadAllText(keep));
        Assert.False(File.Exists(Path.Combine(run, "made-by-a-run.txt")));
        Assert.False(Directory.Exists(Path.Combine(run, "out")));

        ws.Undo(1); // the tombstone goes: c.txt comes back
        RunCopy.Materialize(ws);
        Assert.Equal("c", File.ReadAllText(Path.Combine(run, "c.txt")));
    }

    [Fact]
    public void A_foreign_link_in_the_run_copy_is_removed_as_a_link()
    {
        _f.Write("a.txt", "a");
        var ws = _f.Start();
        var run = RunCopy.Materialize(ws);
        var victim = Outside("victim");
        Junction.Create(Path.Combine(run, "planted"), victim);
        Junction.Create(Path.Combine(run, "node_modules"), victim); // a wanted name, but not wanted at all here

        RunCopy.Materialize(ws);

        Assert.False(Directory.Exists(Path.Combine(run, "planted")));
        Assert.False(Directory.Exists(Path.Combine(run, "node_modules")));
        Assert.Equal("precious", File.ReadAllText(Path.Combine(victim, "keep.txt")));
    }

    [Fact]
    public void A_link_to_the_wrong_target_is_replaced_without_touching_either()
    {
        _f.Write(@"node_modules\pkg\index.js", "real");
        var ws = _f.Start();
        var run = RunCopy.Materialize(ws);
        var link = Path.Combine(run, "node_modules");
        Directory.Delete(link);
        var victim = Outside("victim");
        Junction.Create(link, victim);

        RunCopy.Materialize(ws);

        Assert.Equal("real", File.ReadAllText(Path.Combine(link, @"pkg\index.js")));
        Assert.Equal("precious", File.ReadAllText(Path.Combine(victim, "keep.txt")));
    }

    [Fact]
    public void Links_in_the_original_are_neither_followed_nor_linked()
    {
        var outside = Outside("outside");
        _f.Write("a.txt", "a");
        Junction.Create(Path.Combine(_f.Root, "shortcut"), outside);
        Junction.Create(Path.Combine(_f.Root, "node_modules"), outside); // a big-folder name that is itself a link
        var ws = _f.Start();

        var run = RunCopy.Materialize(ws);

        Assert.False(Directory.Exists(Path.Combine(run, "shortcut")));
        Assert.False(Directory.Exists(Path.Combine(run, "node_modules")));
        Assert.True(File.Exists(Path.Combine(run, "a.txt")));
    }

    [Fact]
    public void An_edit_inside_a_linked_folder_is_never_written_through_the_link()
    {
        _f.Write(@"node_modules\pkg\index.js", "original");
        var ws = _f.Start();
        File.WriteAllText(ws.PathToWrite(@"node_modules\pkg\index.js"), "edited");

        var run = RunCopy.Materialize(ws);

        Assert.Equal("original", File.ReadAllText(Path.Combine(_f.Root, @"node_modules\pkg\index.js")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(run, @"node_modules\pkg\index.js")));
    }

    [Fact]
    public void Read_only_files_do_not_block_a_resync_or_a_discard()
    {
        var path = _f.Write("ro.txt", "r");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var ws = _f.Start();
            var run = RunCopy.Materialize(ws);
            var copy = Path.Combine(run, "ro.txt");
            Assert.False(new FileInfo(copy).IsReadOnly);
            File.SetAttributes(copy, FileAttributes.ReadOnly); // as a program in the copy might leave it
            File.WriteAllText(Path.Combine(run, "stray.txt"), "x");
            File.SetAttributes(Path.Combine(run, "stray.txt"), FileAttributes.ReadOnly);
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddDays(-1));
            RunCopy.Materialize(ws);
            Assert.False(File.Exists(Path.Combine(run, "stray.txt")));
            Assert.Equal(File.GetLastWriteTimeUtc(path), File.GetLastWriteTimeUtc(copy)); // copied again
            ws.Discard();
            Assert.False(Directory.Exists(ws.Sandbox));
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
    }

    [Fact]
    public void A_file_made_again_where_one_was_moved_away_is_in_the_copy()
    {
        _f.Write("A.js", "old a");
        var ws = _f.Start();
        ws.Move("A.js", "B.js");
        ws.Create("A.js", "new a"u8.ToArray());
        _f.Write("C.js", "old c");
        ws.Move("C.js", "D.js");
        File.WriteAllText(ws.PathToWrite("C.js"), "new c");

        var run = RunCopy.Materialize(ws, out var notApplied);

        Assert.Equal("new a", File.ReadAllText(Path.Combine(run, "A.js")));
        Assert.Equal("old a", File.ReadAllText(Path.Combine(run, "B.js")));
        Assert.Equal("new c", File.ReadAllText(Path.Combine(run, "C.js")));
        Assert.Equal("old c", File.ReadAllText(Path.Combine(run, "D.js")));
        Assert.Empty(notApplied);
    }

    [Fact]
    public void Moved_then_deleted_leaves_neither()
    {
        _f.Write("A.js", "a");
        var ws = _f.Start();
        ws.Move("A.js", "B.js");
        ws.Delete("B.js");

        var run = RunCopy.Materialize(ws);

        Assert.False(File.Exists(Path.Combine(run, "A.js")));
        Assert.False(File.Exists(Path.Combine(run, "B.js")));
    }

    [Fact]
    public void A_moved_from_path_that_is_also_a_tombstone_stays_out()
    {
        _f.Write("A.js", "a");
        _f.Write("X.js", "x");
        var ws = _f.Start();
        ws.Move("A.js", "B.js"); // A is tombstoned and the move's source
        ws.Delete("X.js");
        Assert.Contains(ws.Changes(), c => c.From == "A.js");

        var run = RunCopy.Materialize(ws);

        Assert.False(File.Exists(Path.Combine(run, "A.js")));
        Assert.False(File.Exists(Path.Combine(run, "X.js")));
        Assert.Equal("a", File.ReadAllText(Path.Combine(run, "B.js")));
    }

    [Fact]
    public void Changes_inside_linked_folders_are_reported_as_not_applied()
    {
        _f.Write(@"dist\cli.js", "old");
        _f.Write(@"dist\gone.js", "x");
        _f.Write(@"dist\from.js", "x");
        _f.Write("main.js", "m");
        var ws = _f.Start();
        File.WriteAllText(ws.PathToWrite(@"dist\cli.js"), "new");
        ws.Delete(@"dist\gone.js");
        ws.Move(@"dist\from.js", "out.js");
        File.WriteAllText(ws.PathToWrite("main.js"), "m2");

        var run = RunCopy.Materialize(ws, out var notApplied);

        Assert.Equal([@"dist\cli.js", @"dist\from.js", @"dist\gone.js"], notApplied);
        Assert.Equal("old", File.ReadAllText(Path.Combine(run, @"dist\cli.js"))); // through the link: the original, untouched
        Assert.Equal("old", File.ReadAllText(Path.Combine(_f.Root, @"dist\cli.js")));
    }
}
