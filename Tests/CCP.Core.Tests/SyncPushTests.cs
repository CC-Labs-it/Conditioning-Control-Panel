using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

public sealed class SyncPushTests
{
    [Theory]
    [InlineData("2025-01-02", "2025-01-02")]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    public void SyncBodyEchoesInstallDate(string? value, string? expected)
    {
        var body = JObject.Parse(SyncPush.SerializeBody(new AppSettings { InstallDate = value }, null));
        Assert.NotNull(body.Property("install_date"));
        Assert.Equal(expected, (string?)body["install_date"]);
    }

}
