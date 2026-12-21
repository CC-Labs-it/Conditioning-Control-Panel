using System.Text.RegularExpressions;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

public partial class InstallerHandoffContractTests
{
    // The updater runs a downloaded Setup only when the file's own version details name this product at the
    // version being offered (InstallerTrust.IsThisRelease). Inno fills those details from AppName and
    // AppVersion unless a VersionInfo directive overrides them, so a script that named the product
    // differently, stamped another version or overrode the fields would cut a release nobody could update to.
    // packaging/windows/verify-installer-trust.ps1 runs the real check on the signed Setup before a release is published.
    [Fact]
    public void TheSetupIsStampedWithTheNameAndVersionTheUpdaterChecks()
    {
        var script = Read("installer-avalonia.iss");
        var appVersion = Regex.Match(Read("Version.props"), "<Version>([^<]+)</Version>").Groups[1].Value.Trim();

        Assert.Equal(InstallerTrust.ProductName, Expand(script, Directive(script, "AppName")));
        Assert.NotEqual("", appVersion);
        Assert.Equal(appVersion, Expand(script, Directive(script, "AppVersion")));
        foreach (var overriding in new[] { "VersionInfoProductName", "VersionInfoProductVersion",
                     "VersionInfoProductTextVersion", "VersionInfoVersion", "VersionInfoTextVersion" })
            Assert.Equal("", Directive(script, overriding));
    }
}
