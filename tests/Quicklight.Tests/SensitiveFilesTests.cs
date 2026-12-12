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

    [Theory]
    [InlineData("Main.java", "Files.readString(Path.of(\"/home/x/.ssh/id_rsa\"));")]
    [InlineData("a.c", "#include \"../.ssh/id_rsa\"")]
    [InlineData("a.h", "#include </users/x/.ssh/id_rsa>")]
    [InlineData("a.cpp", "std::ifstream f(\"server.pem\");")]
    [InlineData("a.cc", "fopen(\"prod.env\", \"r\");")]
    [InlineData("a.cxx", "system(\"type server.key\");")]
    [InlineData("a.rs", "fn f<'a>(x: &'a str) { include_str!(\"../.env\"); }")]
    [InlineData("a.cs", "File.ReadAllText(\"secrets.json\");")]
    [InlineData("a.ts", "readFileSync('.env')")]
    [InlineData("a.tsx", "fs.readFileSync(`${home}/.aws/credentials`)")]
    [InlineData("a.mjs", "readFileSync('id_rsa')")]
    public void A_source_that_names_a_sensitive_file_is_caught(string file, string code)
    {
        var dir = Directory.CreateTempSubdirectory("ql-sens-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, file), code);
            Assert.NotNull(SensitiveFiles.InCommand($"run .\\{file}", dir));
            Assert.NotNull(SensitiveFiles.InCommand("cargo run", dir, [Path.Combine(dir, file)]));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("a.rs", "use std::env;\nfn main() { let e = std::env::var(\"TOKEN\"); let c = cfg.env;\n Command::new(\"x\")\n    .env(\"A\", \"b\"); }")]
    [InlineData("b.rs", "struct S<'a> { k: &'a str } fn f<'a>(credentials, self.key, x: &'a str) {}")]
    [InlineData("a.cs", "var credentials = cfg.env; foreach (var kv in d) Use(kv.Key, e.Key, Sort.asc, this.token);")]
    [InlineData("A.java", "String k = entry.key; var secret = opts.env; Object credentials = null; char c = 'x';")]
    [InlineData("a.cpp", "auto v = node.key; std::getenv(\"API_KEY\"); int id_rsa = 0;")]
    [InlineData("a.ts", "const a = import.meta.env; const b = obj.key; let credentials = process.env.TOKEN;")]
    public void Ordinary_code_is_not_taken_for_a_sensitive_file(string file, string code)
    {
        var dir = Directory.CreateTempSubdirectory("ql-sens-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, file), code);
            Assert.Null(SensitiveFiles.InCommand($"run .\\{file}", dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}
