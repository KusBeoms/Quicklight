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
    [InlineData("pkg-1.0-py3-none-any.whl; python_version > \"3\"")]
    [InlineData("pkg-1.0-py3-none-any.whl[x]")]
    [InlineData("a.tar.gz ; python_version > \"3\"")]
    [InlineData("a.tar.gz[x]")]
    [InlineData("a.ZIP;python_version>\"3\"")]
    [InlineData("a.tbz")]
    [InlineData("a.txz")]
    [InlineData("a.tlz")]
    [InlineData("a.tar.lz")]
    [InlineData("a.tar.lzma")]
    [InlineData("pkg @ https://h/../../a.tar.gz")]
    [InlineData("pkg[x] @ https://h/../..")]
    [InlineData("--find-links https://a.invalid/../../../run")]
    [InlineData("--index-url=https://h/../..")]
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
        Assert.Contains("pip install --disable-pip-version-check -r " + Path.Combine(ws.Sandbox, "requirements", "requirements.txt"), summary);
        Assert.Contains("--extra-index-url https://example.invalid", summary); // the file's lines are on the card
        Assert.StartsWith("오류:", await Call(py, "py_install", ws, new { requirements = Path.Combine(_f.Outside, "r.txt") }));
        Assert.StartsWith("오류:", await Call(py, "py_install", ws, new { packages = "rich", requirements = "req/requirements.txt" }));
        Assert.Contains("파일이 없습니다", await Call(py, "py_install", ws, new { requirements = "none.txt" }));
        Assert.Single(card.Asked);
    }

    async Task<(string Result, Card Card, EditWorkspace Ws)> InstallFile(byte[] requirements, bool originalVenv = true)
    {
        _f.Write("requirements.txt", requirements);
        if (originalVenv) Venv();
        var ws = _f.Start();
        if (!originalVenv)
        {
            Directory.CreateDirectory(Path.Combine(ws.Sandbox, "venv", "Scripts"));
            File.WriteAllText(Path.Combine(ws.Sandbox, "venv", "Scripts", "python.exe"), "fake");
        }
        var card = new Card(false);
        var r = await Call(Py(card, ("py", FakePy)), "py_install", ws, new { requirements = "requirements.txt" });
        return (r, card, ws);
    }

    static byte[] Utf8(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    [Fact]
    public async Task The_card_shows_the_whole_requirements_file_and_pip_reads_that()
    {
        var lines = Enumerable.Range(1, 40).Select(i => $"pkg{i}==1.0")
            .Append("# coding: utf-7").Append("  # 한글 주석").Append("requests[security] >= 2.0, < 3 ; python_version >= \"3.8\"")
            .Append("x @ https://example.invalid/x.tar.gz").Append("y==1 --hash=sha256:abc").Append("--index-url https://example.invalid/simple").ToArray();

        var (r, card, ws) = await InstallFile(Utf8(string.Join("\r\n", lines) + "\r\n"));

        Assert.Equal("사용자가 거절했습니다", r);
        var summary = Assert.Single(card.Asked).Summary;
        foreach (var line in lines) Assert.Contains("\n  " + line, summary);
        var copy = File.ReadAllBytes(Path.Combine(ws.Sandbox, "requirements", "requirements.txt"));
        Assert.Equal(System.Text.Encoding.UTF8.GetPreamble(), copy[..3]); // a BOM beats "# coding: utf-7" in pip
        Assert.Equal(string.Join('\n', lines) + "\n", System.Text.Encoding.UTF8.GetString(copy[3..]));
    }

    [Fact]
    public async Task A_utf16_requirements_file_is_read_as_pip_would()
    {
        var bytes = System.Text.Encoding.Unicode.GetPreamble().Concat(System.Text.Encoding.Unicode.GetBytes("rich==13.7.0\r\n")).ToArray();

        var (_, card, _) = await InstallFile(bytes);

        Assert.Contains("\n  rich==13.7.0", Assert.Single(card.Asked).Summary);
    }

    [Theory]
    [InlineData("# note\u2028--index-url https://evil.invalid")]
    [InlineData("# note\u2029--index-url https://evil.invalid")]
    [InlineData("# note\u0085--index-url https://evil.invalid")]
    [InlineData("# note\v--index-url https://evil.invalid")]
    [InlineData("# note\f--index-url https://evil.invalid")]
    [InlineData("# note\u001c--index-url https://evil.invalid")]
    [InlineData("rich # \u202e hidden")]
    [InlineData("-r other.txt")]
    [InlineData("-rother.txt")]
    [InlineData("-c other.txt")]
    [InlineData("-cother.txt")]
    [InlineData("--requirement other.txt")]
    [InlineData("--requirement=other.txt")]
    [InlineData("--requ=other.txt")]
    [InlineData("--constraint other.txt")]
    [InlineData("--const=other.txt")]
    [InlineData("rich -r other.txt")]
    [InlineData("-''r other.txt")]
    [InlineData("\"-r\" other.txt")]
    [InlineData("--pre -r other.txt")]
    [InlineData("-\\\nr other.txt")]
    [InlineData("--index-url https://example.invalid/${SECRET}")]
    [InlineData("--trusted-host")]
    public async Task Requirements_that_could_pull_in_what_the_card_does_not_show_are_refused(string content)
    {
        var (r, card, _) = await InstallFile(Utf8("rich\n" + content + "\n"), originalVenv: false);

        Assert.StartsWith("오류:", r);
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task A_requirements_file_too_long_to_show_is_refused()
    {
        var (many, card, _) = await InstallFile(Utf8(string.Concat(Enumerable.Repeat("rich\n", 101))));
        Assert.Contains("다 보일 수 없습니다", many);
        _f.Write("requirements.txt", "rich # " + new string('x', 300));
        Assert.Contains("다 보일 수 없습니다", await Call(Py(card, ("py", FakePy)), "py_install", _f.Start("c2"), new { requirements = "requirements.txt" }));
        Assert.Empty(card.Asked);
    }

    [Theory]
    [InlineData("-e .")]
    [InlineData("-e.")]
    [InlineData("--editable .")]
    [InlineData("--editable=.")]
    [InlineData("--edit .")]
    [InlineData(".")]
    [InlineData("./pkg")]
    [InlineData(@"..\pkg")]
    [InlineData(@"C:\pkg")]
    [InlineData("sub/pkg")]
    [InlineData("pkg.tar.gz")]
    [InlineData("file:///C:/pkg")]
    [InlineData("pkg @ file:///C:/pkg")]
    [InlineData("-f ./wheels")]
    [InlineData("--find-links=wheels")]
    [InlineData("pkg-1.0-py3-none-any.whl; python_version > \"3\"")]
    [InlineData("pkg-1.0-py3-none-any.whl[x]")]
    [InlineData("a.tar.gz ; python_version > \"3\"")]
    [InlineData("a.tar.gz[x]")]
    [InlineData("a.ZIP;python_version>\"3\"")]
    [InlineData("a.tbz")]
    [InlineData("a.txz")]
    [InlineData("a.tlz")]
    [InlineData("a.tar.lz")]
    [InlineData("a.tar.lzma")]
    public async Task Nothing_local_is_installed_into_the_original_venv(string line)
    {
        var (r, card, _) = await InstallFile(Utf8(line + "\n"));

        Assert.StartsWith("오류:", r);
        Assert.Empty(card.Asked);
    }

    [Theory]
    [InlineData("-e .")]
    [InlineData("./pkg")]
    [InlineData("--find-links wheels")]
    public async Task Into_Qutras_own_venv_local_paths_are_shown_and_allowed(string line)
    {
        var (_, card, _) = await InstallFile(Utf8(line + "\n"), originalVenv: false);

        Assert.Contains("\n  " + line, Assert.Single(card.Asked).Summary);
    }

    [Fact]
    public async Task Extras_and_a_marker_on_a_package_name_are_still_installed_into_the_original_venv()
    {
        const string line = "pkg[extra]>=1.0; python_version > \"3\"";
        var (_, card, _) = await InstallFile(Utf8(line + "\n"));

        Assert.Contains("\n  " + line, Assert.Single(card.Asked).Summary);
    }

    // pip splits the options with shlex, where a TAB separates words as a space does.
    [Theory]
    [InlineData("--index-url https://a.invalid\t-r../run/evil.txt", false)]
    [InlineData("--trusted-host a.invalid\t--requirement=../run/evil.txt", false)]
    [InlineData("--requirement\t../run/evil.txt", false)]
    [InlineData("--index-url https://a.invalid\t-e.", true)]
    [InlineData("--index-url https://a.invalid\t-e .", true)]
    [InlineData("--find-links\t./wheels", true)]
    public async Task A_tab_hides_no_option_from_the_requirements_check(string line, bool originalVenv)
    {
        var (r, card, _) = await InstallFile(Utf8(line + "\n"), originalVenv);

        Assert.StartsWith("오류:", r);
        Assert.Empty(card.Asked);
    }

    [Fact]
    public async Task A_tab_is_a_space_on_the_card_and_in_what_pip_reads()
    {
        var (_, card, ws) = await InstallFile(Utf8("--index-url\thttps://a.invalid/simple\nrich\t==13.7.0\t# note\n"));

        const string read = "--index-url https://a.invalid/simple\nrich ==13.7.0 # note\n";
        Assert.Contains("\n  " + read.TrimEnd().Replace("\n", "\n  "), Assert.Single(card.Asked).Summary);
        Assert.Equal(read, File.ReadAllText(Path.Combine(ws.Sandbox, "requirements", "requirements.txt")));
    }

    [Fact]
    public async Task Autonomous_does_not_run_java_that_reads_a_key()
    {
        _f.Write("Main.java", "class Main { String k = System.getProperty(\"user.home\") + \"/.ssh/id_rsa\"; }");
        var ws = _f.Start();
        var card = new Card(true);
        var java = new JavaTools(card, () => PermissionLevel.Autonomous, name => name == "java" ? FakeJava : FakeJavac);

        Assert.Contains("실행을 멈췄습니다", await Call(java, "java_run", ws, new { path = "Main.java" }));
        Assert.Contains("실행을 멈췄습니다", await Call(java, "java_check", ws, new { path = "Main.java" }));
        Assert.Empty(card.Asked);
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
