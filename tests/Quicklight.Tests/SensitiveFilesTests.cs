using System.Text.Json.Nodes;
using Quicklight.Core.Ai;

namespace Quicklight.Tests;

public class SensitiveFilesTests
{
    [Theory]
    [InlineData(@"C:\p\.env")]
    [InlineData(@"C:\p\.env.local")]
    [InlineData(@"C:\p\prod.ENV")]
    [InlineData(@"C:\Users\u\.ssh\config")]
    [InlineData(@"C:\Users\u\.config\gcloud\a.db")]
    [InlineData(@"C:\p\server.PEM")]
    [InlineData(@"C:\p\deploy_rsa")]
    [InlineData(@"C:\p\github_token.txt")]
    [InlineData(@"C:\p\API_KEY")]
    [InlineData(@"C:\p\client_secret_123.json")]
    [InlineData(@"C:\p\service-account-x.json")]
    [InlineData("C:/p/.git-credentials")]
    public void Sensitive(string p) => Assert.True(SensitiveFiles.IsSensitive(p));

    [Theory]
    [InlineData(@"C:\p\README.md")]
    [InlineData(@"C:\p\tokenizer.py")]
    [InlineData(@"C:\p\keyboard.json")]
    [InlineData(@"C:\p\.envrc.md")]
    [InlineData(@"C:\p\.git\config")]
    [InlineData(@"C:\p\.config\other\a.txt")]
    public void Not_sensitive(string p) => Assert.False(SensitiveFiles.IsSensitive(p));

    [Fact]
    public void Sensitive_detected_after_resolving() =>
        Assert.NotNull(SensitiveFiles.InArgs(new JsonObject { ["path"] = "sub/../config/.ENV" }, @"C:\proj"));

    [Fact]
    public void Args_are_searched_deeply_and_relative_ones_need_a_base()
    {
        Assert.NotNull(SensitiveFiles.InArgs(new JsonObject { ["ops"] = new JsonArray(new JsonObject { ["from"] = @"C:\u\.ssh\id_ed25519" }) }, null));
        Assert.Null(SensitiveFiles.InArgs(new JsonObject { ["path"] = ".env" }, null)); // no working folder: only absolute paths count
        Assert.Null(SensitiveFiles.InArgs(new JsonObject { ["text"] = "my secret plan", ["path"] = @"C:\p\a.txt" }, @"C:\proj"));
    }

    [Fact]
    public void Command_mentions() => Assert.NotNull(SensitiveFiles.InCommand("type %USERPROFILE%\\.ssh\\id_rsa", @"C:\proj"));

    [Theory]
    [InlineData("type \"sub dir\\.env\"")]
    [InlineData("tool --key-file=certs\\a.p12")]
    [InlineData("more<.npmrc")]
    [InlineData("python -c \"print(open('.env').read())\"")]
    [InlineData("node -e \"require('fs').readFileSync('id_rsa')\"")]
    [InlineData("type secrets.json")]
    [InlineData("type prod.env")]
    public void Command_forms(string line) => Assert.NotNull(SensitiveFiles.InCommand(line, @"C:\proj"));

    [Theory]
    [InlineData("dir")]
    [InlineData("python train.py --token abc")]
    [InlineData("curl https://example.com/token.json")]
    public void Command_not_sensitive(string line) => Assert.Null(SensitiveFiles.InCommand(line, @"C:\proj"));

    [Fact]
    public void Script_reads_secret()
    {
        var dir = Directory.CreateTempSubdirectory("ql-sens-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.py"), "import os\nkey = open('.env').read()\n");
            File.WriteAllText(Path.Combine(dir, "b.py"), "print(os.environ.get('HOME'))\ntoken = 1\n");
            Assert.NotNull(SensitiveFiles.InCommand("python a.py", dir));
            Assert.Null(SensitiveFiles.InCommand("python b.py", dir));
            // A member access is not a file name; a quoted string is.
            File.WriteAllText(Path.Combine(dir, "server.js"), "const port = process.env.PORT || process.env;\nconst m = import.meta.env;\nconst s = config.secret;\n");
            File.WriteAllText(Path.Combine(dir, "load.js"), "require('dotenv').config({ path: 'prod.env' });\n");
            Assert.Null(SensitiveFiles.InCommand("node server.js", dir));
            Assert.NotNull(SensitiveFiles.InCommand("node load.js", dir));
            Assert.Null(SensitiveFiles.InCommand("node -e \"console.log(process.env)\"", dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}
