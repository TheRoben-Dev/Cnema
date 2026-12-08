using Pocket.Core.Updates;

namespace Pocket.Tests;

public class UpdaterTests
{
    private static string Release(string tag, bool pre, string asset = "SavefilePocket-linux-x86_64.tar.gz", string repo = "TheRoben-Dev/Cnema") => $$"""
        {"tag_name":"{{tag}}","prerelease":{{(pre ? "true" : "false")}},"draft":false,"body":"- One\n- Two",
         "assets":[{"name":"{{asset}}","size":1234,"browser_download_url":"https://github.com/{{repo}}/releases/download/{{tag}}/{{asset}}"},
                   {"name":"SHA256SUMS","browser_download_url":"https://github.com/{{repo}}/releases/download/{{tag}}/SHA256SUMS"}]}
        """;

    private static string List(params string[] releases) => "[" + string.Join(',', releases) + "]";

    [Fact]
    public void OnlyPocketTagsCount()
    {
        // The big Savefile app's releases live in the same repository and are the "latest" ones.
        var json = List(Release("v0.56.1", false, "Savefile-linux-x64.tar.gz"), Release("pocket-v0.1.0", false), Release("v0.57.0", false));
        var best = AppUpdater.Newest(json, UpdatePackage.Linux);
        Assert.NotNull(best);
        Assert.Equal(new Version(0, 1, 0), best!.Version);
        Assert.Equal("pocket-v0.1.0", best.Tag);
    }

    [Fact]
    public void NewestWins()
    {
        var json = List(Release("pocket-v0.1.0", false), Release("pocket-v0.3.0", false), Release("pocket-v0.2.5", false));
        Assert.Equal(new Version(0, 3, 0), AppUpdater.Newest(json, UpdatePackage.Linux)!.Version);
    }

    [Fact]
    public void TestBuildsOnlyOnTheTestChannel()
    {
        var json = List(Release("pocket-v0.1.0-test.7", true), Release("pocket-v0.1.0-test.9", true));
        Assert.Null(AppUpdater.Newest(json, UpdatePackage.Linux, allowTest: false));
        var best = AppUpdater.Newest(json, UpdatePackage.Linux, allowTest: true);
        Assert.Equal(9, best!.TestBuild);
        Assert.Equal(new Version(0, 1, 0), best.Version);
    }

    [Fact]
    public void AReleaseBeatsTestBuildsOfTheSameVersion()
    {
        var json = List(Release("pocket-v0.1.0-test.9", true), Release("pocket-v0.1.0", false));
        Assert.Null(AppUpdater.Newest(json, UpdatePackage.Linux, allowTest: true)!.TestBuild);
        Assert.True(AppUpdater.IsNewer(new Version(0, 1, 0), null, new Version(0, 1, 0), 9));
        Assert.True(AppUpdater.IsNewer(new Version(0, 1, 0), 10, new Version(0, 1, 0), 9));
        Assert.False(AppUpdater.IsNewer(new Version(0, 1, 0), 9, new Version(0, 1, 0), 9));
        Assert.True(AppUpdater.IsNewer(new Version(0, 1, 1), 1, new Version(0, 1, 0), null));
    }

    [Fact]
    public void MislabelledReleasesAreIgnored()
    {
        // A test tag that isn't a pre-release, a pre-release that isn't a test tag, a draft.
        Assert.Null(AppUpdater.Newest(List(Release("pocket-v0.2.0-test.3", false)), UpdatePackage.Linux, allowTest: true));
        Assert.Null(AppUpdater.Newest(List(Release("pocket-v0.2.0", true)), UpdatePackage.Linux, allowTest: true));
        Assert.Null(AppUpdater.Newest(List(Release("pocket-v0.2.0", false).Replace("\"draft\":false", "\"draft\":true")), UpdatePackage.Linux));
    }

    [Fact]
    public void DownloadsFromElsewhereAreRefused()
    {
        Assert.Null(AppUpdater.Newest(List(Release("pocket-v0.2.0", false, repo: "someone-else/Cnema")), UpdatePackage.Linux));
        Assert.True(AppUpdater.IsOfficial("https://github.com/TheRoben-Dev/Cnema/releases/download/pocket-v0.1.0/SHA256SUMS"));
        Assert.False(AppUpdater.IsOfficial("http://github.com/TheRoben-Dev/Cnema/releases/download/pocket-v0.1.0/SHA256SUMS"));
        Assert.False(AppUpdater.IsOfficial("https://github.com.evil.example/TheRoben-Dev/Cnema/releases/download/x/SHA256SUMS"));
    }

    [Fact]
    public void AReleaseWithoutOurPackageIsIgnored()
    {
        Assert.Null(AppUpdater.Newest(List(Release("pocket-v0.2.0", false, "SomethingElse.zip")), UpdatePackage.Linux));
    }

    [Theory]
    [InlineData("pocket-v0.1.0-test.57", 57)]
    [InlineData("0.1.0-test.3+abc123", 3)]
    [InlineData("pocket-v0.1.0", null)]
    [InlineData(null, null)]
    public void TestBuildNumbers(string? text, int? expected) => Assert.Equal(expected, AppUpdater.ParseTestBuild(text));

    [Fact]
    public void VersionsReadWell()
    {
        Assert.Equal("0.1.0", AppUpdater.DisplayVersion(new Version(0, 1, 0)));
        Assert.Equal("0.1.0 test 12", AppUpdater.DisplayVersion(new Version(0, 1, 0), 12));
    }

    [Fact]
    public void TheChangelogIsBundledAndStartsWithThisVersion()
    {
        var log = Changelog.Bundled;
        Assert.NotEmpty(log);
        Assert.Equal(AppUpdater.DisplayVersion(AppUpdater.CurrentAppVersion()), log[0].Display);
        Assert.NotEmpty(log[0].Items);
    }
}
