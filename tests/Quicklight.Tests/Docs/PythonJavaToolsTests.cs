using Quicklight.Core.Ai;
using Quicklight.Core.Docs;
using Quicklight.Core.Docs.Formats.Code;
using static Quicklight.Tests.DocFixture;

namespace Quicklight.Tests;

/// <summary>py_ and java_ tools. No real python, javac or java is started: the finder is faked and the card is declined, or a fake .cmd echoes what it got.</summary>
public class PythonJavaToolsTests : IDisposable
{
    readonly DocFixture _f = new();

    public void Dispose() => _f.Dispose();

    const string FakePy = @"C:\py-fake\py.exe", FakeJavac = @"C:\jdk-fake\javac.exe", FakeJava = @"C:\jdk-fake\java.exe";

    sealed class Card(bool answer) : IConsent
    {
        public List<ConsentRequest> Asked { get; } = [];
        public Task<bool> ConfirmAsync(ConsentRequest request, CancellationToken ct) { Asked.Add(request); return Task.FromResult(answer); }
    }

    static PythonTools Py(Card card, params (string Name, string Path)[] found) =>
        new(card, () => PermissionLevel.Auto, name => found.FirstOrDefault(f => f.Name == name).Path);

    static JavaTools Java(Card card, string? javac = FakeJavac, string? java = FakeJava) =>
        new(card, () => PermissionLevel.Auto, name => name == "javac" ? javac : name == "java" ? java : null);

    string Venv(string name = ".venv") => _f.Write(name + @"\Scripts\python.exe", "fake");

    [Fact]
    public void Python_and_java_tool_lists()
    {
        Assert.Equal(["py_read", "py_replace_lines", "py_insert", "py_find_replace", "py_venv_create", "py_install", "py_check", "py_run"], new PythonTools().Tools.Select(t => t.Name));
        Assert.Equal(["java_read", "java_replace_lines", "java_insert", "java_find_replace", "java_check", "java_run"], new JavaTools().Tools.Select(t => t.Name));
        var py = new PythonTools().Tools.ToDictionary(t => t.Name);
        Assert.Equal((ToolRisk.Write, true), (py["py_check"].Risk, py["py_check"].AsksItself));
        Assert.Equal((ToolRisk.Irreversible, true), (py["py_run"].Risk, py["py_run"].AsksItself));
        Assert.Equal((ToolRisk.Write, true), (py["py_venv_create"].Risk, py["py_venv_create"].AsksItself));
    }

    [Theory]
    [InlineData(".venv")]
    [InlineData("venv")]
    [InlineData("env")]
    public async Task Prefers_project_venv(string name)
    {
        Venv(name);
        _f.Write("requirements.txt", "rich");
        _f.Write("a.py", "print(1)");
        var ws = _f.Start();
        var card = new Card(false);

        var r = await Call(Py(card, ("py", FakePy)), "py_run", ws, new { path = "a.py", args = "x \"y z\"" });

        var summary = Assert.Single(card.Asked).Summary;
        Assert.Contains(Path.Combine(RunCopy.Dir(ws), name, "Scripts", "python.exe"), summary);
        Assert.DoesNotContain(FakePy, summary);
        Assert.Contains(@".\a.py x ""y z""", summary);
        Assert.StartsWith("venv: " + Path.Combine(ws.Root, name), r);
        Assert.Contains("requirements.txt", r);
    }

    [Fact]
    public async Task Without_a_venv_the_launcher_then_python_run_it()
    {
        _f.Write("a.py", "print(1)");
        var ws = _f.Start();
        var card = new Card(false);

        var r = await Call(Py(card, ("py", FakePy), ("python", @"C:\py-fake\python.exe")), "py_run", ws, new { path = "a.py" });
        await Call(Py(card, ("python", @"C:\py-fake\python.exe")), "py_run", ws, new { path = "a.py" });

        Assert.StartsWith("venv: 없음", r);
        Assert.Contains(FakePy + " -3 ", card.Asked[0].Summary);
        Assert.Contains(@"C:\py-fake\python.exe -u ", card.Asked[1].Summary);
        Assert.Contains(PythonTools.NoPython, await Call(Py(card), "py_run", ws, new { path = "a.py" }));
    }

    [Fact]
    public async Task Check_uses_the_system_python_isolated_and_a_project_interpreter_only_as_a_run()
    {
        Venv();
        _f.Write("a.py", "print(1)");
        var ws = _f.Start();
        var card = new Card(false);

        await Call(Py(card, ("py", FakePy)), "py_check", ws, new { path = "a.py" });
        await Call(Py(card), "py_check", ws, new { path = "a.py" });

        Assert.Equal(ToolRisk.Write, card.Asked[0].Risk);
        Assert.Contains(FakePy + " -3 -I -X pycache_prefix=" + Path.Combine(ws.Sandbox, "pycache"), card.Asked[0].Summary);
        Assert.Contains(@"-m py_compile .\a.py", card.Asked[0].Summary);
        Assert.Equal(ToolRisk.Irreversible, card.Asked[1].Risk); // the folder's own python.exe: it can be anything
        Assert.Contains(@".venv\Scripts\python.exe", card.Asked[1].Summary);
    }

    [Fact]
    public async Task Venv_create_refused_when_exists()
    {
        Venv("venv");
        var ws = _f.Start();
        var card = new Card(true);

        var r = await Call(Py(card, ("py", FakePy)), "py_venv_create", ws, new { });

        Assert.Contains("이미 있습니다", r);
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task Venv_create_goes_outside_the_run_copy_and_survives_the_next_sync()
    {
        _f.Write("a.py", "print(1)");
        var ws = _f.Start();
        var card = new Card(false);
        var made = Path.Combine(ws.Sandbox, "venv");

        await Call(Py(card, ("py", FakePy)), "py_venv_create", ws, new { });

        var asked = Assert.Single(card.Asked);
        Assert.Equal(ToolRisk.Write, asked.Risk);
        Assert.Contains("-I -m venv " + made, asked.Summary);

        Directory.CreateDirectory(Path.Combine(made, "Scripts"));
        File.WriteAllText(Path.Combine(made, "Scripts", "python.exe"), "fake");
        RunCopy.Materialize(ws);
        await Call(Py(card, ("py", FakePy)), "py_run", ws, new { path = "a.py" });

        Assert.Contains(Path.Combine(made, "Scripts", "python.exe"), card.Asked[1].Summary);
        Assert.Contains("이미 있습니다", await Call(Py(card, ("py", FakePy)), "py_venv_create", ws, new { }));
    }

    [Fact]
    public async Task Install_is_irreversible_risk()
    {
        Venv();
        var ws = _f.Start();
        var card = new Card(false);
        var py = Py(card, ("py", FakePy));

        Assert.Equal((ToolRisk.Irreversible, true), py.Tools.Where(t => t.Name == "py_install").Select(t => (t.Risk, t.AsksItself)).Single());
        Assert.Equal("사용자가 거절했습니다", await Call(py, "py_install", ws, new { packages = "requests>=2,<3 rich[jupyter]==13.7.0 numpy!=1.0" }));

        var asked = Assert.Single(card.Asked);
        Assert.Equal(ToolRisk.Irreversible, asked.Risk);
        // the original's path, not the run copy's junction: pip writes it into the scripts it installs
        Assert.Contains(Path.Combine(ws.Root, ".venv", "Scripts", "python.exe"), asked.Summary);
        Assert.Contains("-I -m pip install", asked.Summary);
        Assert.Contains("requests>=2,<3", asked.Summary);
        Assert.Contains("원본 환경이 바뀝니다", asked.Summary);
    }

    [Fact]
    public async Task Install_without_a_venv_is_refused()
    {
        var ws = _f.Start();
        var card = new Card(true);

        var r = await Call(Py(card, ("py", FakePy)), "py_install", ws, new { packages = "rich" });

        Assert.Contains("py_venv_create", r);
        Assert.Empty(card.Asked);
    }

    [Theory]
    [InlineData("-e .")]
    [InlineData("--index-url=https://evil")]
    [InlineData("https://evil/x.tar.gz")]
    [InlineData("git+https://evil/x")]
    [InlineData("a@https://evil/x")]
    [InlineData(@"..\pkg")]
    [InlineData("./pkg")]
    [InlineData("pkg.whl")]
    [InlineData("x.tar.gz")]
    [InlineData("@args")]
    [InlineData("")]
    public async Task Install_takes_only_package_names(string packages)
    {
        Venv();
        var ws = _f.Start();
        var card = new Card(true);

        var r = await Call(Py(card, ("py", FakePy)), "py_install", ws, new { packages });

        Assert.StartsWith("오류:", r);
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task Install_from_a_requirements_file_of_the_folder()
    {
        Venv();
        _f.Write(@"req\requirements.txt", "rich==13.7.0\r\n--extra-index-url https://example.invalid");
        var ws = _f.Start();
        var card = new Card(false);
        var py = Py(card, ("py", FakePy));

        await Call(py, "py_install", ws, new { requirements = "req/requirements.txt" });

        var summary = Assert.Single(card.Asked).Summary;
        Assert.Contains(@"pip install --disable-pip-version-check -r .\req\requirements.txt", summary);
        Assert.Contains("--extra-index-url https://example.invalid", summary); // the file's lines are on the card
        Assert.StartsWith("오류:", await Call(py, "py_install", ws, new { requirements = Path.Combine(_f.Outside, "r.txt") }));
        Assert.StartsWith("오류:", await Call(py, "py_install", ws, new { packages = "rich", requirements = "req/requirements.txt" }));
        Assert.Contains("파일이 없습니다", await Call(py, "py_install", ws, new { requirements = "none.txt" }));
        Assert.Single(card.Asked);
    }

    [Fact]
    public void An_env_folder_that_is_a_venv_is_linked_like_dot_venv()
    {
        _f.Write(@"env\pyvenv.cfg", "home = x");
        _f.Write(@"conf\env\a.txt", "1");
        var ws = _f.Start();

        var run = RunCopy.Materialize(ws);

        Assert.True(new DirectoryInfo(Path.Combine(run, "env")).Attributes.HasFlag(FileAttributes.ReparsePoint));
        Assert.False(new DirectoryInfo(Path.Combine(run, "conf", "env")).Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    [Theory]
    [InlineData("pom.xml")]
    [InlineData("build.gradle")]
    [InlineData("build.gradle.kts")]
    public async Task Java_build_tool_project_guides(string build)
    {
        _f.Write(@"app\" + build, "x");
        _f.Write(@"app\src\Main.java", "class Main {}");
        var ws = _f.Start();
        var card = new Card(true);
        var java = Java(card);

        foreach (var tool in new[] { "java_check", "java_run" })
            Assert.Contains("Maven/Gradle 프로젝트는 빌드 도구로 실행하세요", await Call(java, tool, ws, new { path = @"app\src\Main.java" }));
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task Javac_runs_no_annotation_processor_or_plugin_from_the_folder_and_java_runs_the_file()
    {
        _f.Write(@"src\Main.java", "class Main {}");
        var ws = _f.Start();
        var card = new Card(false);

        await Call(Java(card), "java_check", ws, new { path = @"src\Main.java" });
        await Call(Java(card), "java_run", ws, new { path = @"src\Main.java", args = "a" });

        Assert.Equal(ToolRisk.Write, card.Asked[0].Risk);
        var none = Path.Combine(ws.Sandbox, "javac", "none");
        Assert.Contains($@"{FakeJavac} -proc:none -processorpath {none} -d {Path.Combine(ws.Sandbox, "javac", "out")} .\src\Main.java", card.Asked[0].Summary);
        Assert.Empty(Directory.EnumerateFileSystemEntries(none));
        Assert.Equal(ToolRisk.Irreversible, card.Asked[1].Risk);
        Assert.Contains(FakeJava + @" .\src\Main.java a", card.Asked[1].Summary);
        Assert.Contains(JavaTools.NoJdk, await Call(Java(card, null, null), "java_check", ws, new { path = @"src\Main.java" }));
        Assert.Contains(JavaTools.NoJdk, await Call(Java(card, null, null), "java_run", ws, new { path = @"src\Main.java" }));
    }
}
