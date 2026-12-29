using QuotaBar.Core;
using Xunit;

namespace QuotaBar.Tests;

public class UpdateCheckTests
{
    [Theory]
    [InlineData("v1.0", 1, 0, 0)]
    [InlineData("v1.01", 1, 0, 1)]
    [InlineData("v1.05", 1, 0, 5)]
    [InlineData("v1.1", 1, 1, 0)]
    [InlineData("v1.10", 1, 1, 0)]
    [InlineData("v1.12", 1, 1, 2)]
    [InlineData("v2.0.3", 2, 0, 3)]
    [InlineData("1.06", 1, 0, 6)]
    public void ParsesTheProjectsTagStyle(string tag, int major, int minor, int build) =>
        Assert.Equal(new Version(major, minor, build), UpdateCheck.ParseTag(tag));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v1.x")]
    public void RejectsTagsThatAreNotVersions(string? tag) => Assert.Null(UpdateCheck.ParseTag(tag));

    [Fact]
    public void TagRoundTripsWithParse()
    {
        Assert.Equal("v1.05", UpdateCheck.Tag(new Version(1, 0, 5)));
        Assert.Equal("v1.10", UpdateCheck.Tag(new Version(1, 1, 0)));
        Assert.Equal(new Version(1, 0, 5), UpdateCheck.ParseTag(UpdateCheck.Tag(new Version(1, 0, 5))));
    }

    private static string Release(string tag, bool prerelease = false, bool draft = false) =>
        $$"""{"tag_name":"{{tag}}","html_url":"https://github.com/akiRAM2/QuotaBar_Windows/releases/tag/{{tag}}","prerelease":{{(prerelease ? "true" : "false")}},"draft":{{(draft ? "true" : "false")}}}""";

    [Fact]
    public void ReportsOnlyNewerPublishedReleases()
    {
        var current = new Version(1, 0, 5);
        var update = UpdateCheck.FromRelease(Release("v1.06"), current);
        Assert.NotNull(update);
        Assert.Equal("v1.06", update!.Tag);
        Assert.Equal("https://github.com/akiRAM2/QuotaBar_Windows/releases/tag/v1.06", update.Page.AbsoluteUri);

        Assert.Null(UpdateCheck.FromRelease(Release("v1.05"), current));
        Assert.Null(UpdateCheck.FromRelease(Release("v1.04"), current));
        Assert.Null(UpdateCheck.FromRelease(Release("v1.06", prerelease: true), current));
        Assert.Null(UpdateCheck.FromRelease(Release("v1.06", draft: true), current));
        Assert.NotNull(UpdateCheck.FromRelease(Release("v1.10"), current));
    }

    [Fact]
    public void FallsBackToTheReleasesPageForUnexpectedLinks()
    {
        var json = """{"tag_name":"v1.06","html_url":"https://example.com/evil"}""";
        Assert.Equal("https://github.com/akiRAM2/QuotaBar_Windows/releases/latest",
            UpdateCheck.FromRelease(json, new Version(1, 0, 5))!.Page.AbsoluteUri);
    }
}
