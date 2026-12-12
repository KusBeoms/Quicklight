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
}
