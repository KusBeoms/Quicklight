using Quicklight.Core.Ai;

namespace Quicklight.Tests;

public sealed class ExtensionsTests
{
    [Fact]
    public void Every_converter_is_pinned_to_one_file()
    {
        Assert.Equal(6, QutraExtensions.All.Select(x => x.Id).Distinct().Count());
        Assert.All(ConverterPackage.All, p =>
        {
            Assert.StartsWith("https://", p.Url);
            Assert.DoesNotContain("latest", p.Url);
            Assert.Matches("^[0-9a-f]{64}$", p.Sha256);
            Assert.StartsWith(AiModel.Directory, p.Directory);
        });
    }

    [Fact]
    public void Admin_image_gets_the_runtime_next_to_the_program()
    {
        var root = Directory.CreateTempSubdirectory("ql-ext").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "System64"));
            Directory.CreateDirectory(Path.Combine(root, "program"));
            File.WriteAllText(Path.Combine(root, "System64", "vcruntime140.dll"), "x");
            File.WriteAllText(Path.Combine(root, "lo.msi"), "x");

            ConverterPackage.FinishAdminImage(root);

            Assert.True(File.Exists(Path.Combine(root, "program", "vcruntime140.dll")));
            Assert.False(File.Exists(Path.Combine(root, "lo.msi")));
        }
        finally { Directory.Delete(root, true); }
    }
}
