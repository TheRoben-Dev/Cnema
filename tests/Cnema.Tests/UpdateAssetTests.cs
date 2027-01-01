using System.Text.Json;
using Cnema.Services;
using Xunit;

namespace Cnema.Tests;

/// <summary>Each system's build joins a release when it is ready, so the updater must cope with a partly filled one.</summary>
public class UpdateAssetTests
{
    private const string Release = """
        {"tag_name":"v9.0.0","assets":[
          {"name":"Savefile-v9.0.0-windows-x64.zip","state":"uploaded","size":5,"browser_download_url":"https://x/win.zip","digest":"sha256:ab12"},
          {"name":"Savefile-v9.0.0-linux-x64.tar.gz","state":"starter","size":0,"browser_download_url":"https://x/linux"}]}
        """;

    private static (string Url, long Size, string? Sha256)? Find(string json, string suffix)
    {
        using var doc = JsonDocument.Parse(json);
        return UpdateService.FindAsset(doc.RootElement, suffix);
    }

    [Fact]
    public void Finds_this_systems_build() =>
        Assert.Equal(("https://x/win.zip", 5L, (string?)"ab12"), Find(Release, "windows-x64.zip"));

    [Theory]
    [InlineData("macos-apple-silicon.zip")] // not there yet
    [InlineData("windows-x64-setup.exe")]   // the zip is not the installer
    [InlineData("linux-x64.tar.gz")]        // still uploading
    public void A_build_that_is_not_ready_is_no_update(string suffix) => Assert.Null(Find(Release, suffix));

    [Fact]
    public void A_release_without_files_is_no_update() => Assert.Null(Find("""{"tag_name":"v9.0.0"}""", "windows-x64.zip"));
}
