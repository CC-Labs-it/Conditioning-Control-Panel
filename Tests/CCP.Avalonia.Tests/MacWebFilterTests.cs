using System;
using System.IO;
using System.Text.Json;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacWebFilterTests
{
    [Fact]
    public void HomeAndEmbeddedRulesMatchTheExistingPolicies()
    {
        var home = MacWebFilter.Policy(true);
        var other = MacWebFilter.Policy(false);
        Assert.NotEqual(home.Name, other.Name);
        Assert.Equal(ScrolllerWebKitFilter.RulesFor(true), home.Rules);
        Assert.Equal(ScrolllerWebKitFilter.RulesJson, other.Rules);
        using var root = JsonDocument.Parse(other.Rules);
        using var ads = JsonDocument.Parse(home.Rules);
        Assert.Single(root.RootElement.EnumerateArray());
        Assert.True(ads.RootElement.GetArrayLength() > 1);
        Assert.Equal(root.RootElement[0].GetRawText(), ads.RootElement[0].GetRawText());

        // The native trial uses these exact lists with an in-memory URL handler.
        if (OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("CCP_TEST_WEB_RULES") == "1"
            && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
            && Environment.GetEnvironmentVariable("RUNNER_TEMP") is { Length: > 0 } dir)
        {
            File.WriteAllText(Path.Combine(dir, "home-rules.json"), home.Rules);
            File.WriteAllText(Path.Combine(dir, "embedded-rules.json"), other.Rules);
        }
    }
}
