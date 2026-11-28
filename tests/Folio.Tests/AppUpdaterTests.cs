using System.Runtime.InteropServices;
using Folio.Core.Services;
using Xunit;

namespace Folio.Tests;

public class AppUpdaterTests
{
    [Fact]
    public void RejectsMacDmgAndSelectsArchitectureSpecificWindowsPackage()
    {
        const string releaseJson = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://github.com/burugou05-wq/Folio-Windows/releases/tag/v1.2.0",
              "body": "Windows向け機能改善",
              "draft": false,
              "prerelease": false,
              "assets": [
                {
                  "name": "Folio-v1.2.0-macOS-universal.dmg",
                  "size": 12000000,
                  "browser_download_url": "https://example.com/Folio-v1.2.0-macOS-universal.dmg"
                },
                {
                  "name": "Folio-v1.2.0-win-x64.zip",
                  "size": 85000000,
                  "browser_download_url": "https://example.com/Folio-v1.2.0-win-x64.zip"
                },
                {
                  "name": "Folio-v1.2.0-win-arm64.zip",
                  "size": 82000000,
                  "browser_download_url": "https://example.com/Folio-v1.2.0-win-arm64.zip"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "size": 256,
                  "browser_download_url": "https://example.com/SHA256SUMS.txt"
                }
              ]
            }
            """;

        var x64Info = AppUpdater.ParseLatestReleaseJson(releaseJson, Architecture.X64);
        Assert.NotNull(x64Info);
        Assert.Equal("1.2.0", x64Info!.Version);
        Assert.Equal("Folio-v1.2.0-win-x64.zip", x64Info.PackageFileName);
        Assert.NotNull(x64Info.ChecksumsDownloadUrl);

        var armInfo = AppUpdater.ParseLatestReleaseJson(releaseJson, Architecture.Arm64);
        Assert.NotNull(armInfo);
        Assert.Equal("Folio-v1.2.0-win-arm64.zip", armInfo!.PackageFileName);

        // macOS-only release must NOT select .dmg
        const string macOnlyJson = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://github.com/burugou05-wq/Folio/releases/tag/v1.2.0",
              "assets": [
                { "name": "Folio-v1.2.0-macOS-x86_64.dmg", "size": 1000, "browser_download_url": "https://example.com/app.dmg" }
              ]
            }
            """;
        var macOnly = AppUpdater.ParseLatestReleaseJson(macOnlyJson, Architecture.X64);
        Assert.NotNull(macOnly);
        Assert.Null(macOnly!.PackageDownloadUrl);

        Assert.True(AppUpdater.IsVersionNewer("1.2.0", "1.1.2"));
        Assert.False(AppUpdater.IsVersionNewer("1.1.2", "1.1.2"));
    }
}
