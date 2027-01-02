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
            Assert.True(Path.IsPathFullyQualified(dir));
            Assert.Equal("github-hosted", Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT"));
            Assert.Equal("CC-Labs-it/Conditioning-Control-Panel", Environment.GetEnvironmentVariable("GITHUB_REPOSITORY"));
            Assert.Equal("refs/pull/6899/merge", Environment.GetEnvironmentVariable("GITHUB_REF"));
            void WriteFixture(string name, string rules)
            {
                using var output = new FileStream(Path.Combine(dir, name), FileMode.CreateNew, FileAccess.Write);
                using var writer = new StreamWriter(output);
                writer.Write(rules);
            }
            WriteFixture("home-rules.json", home.Rules);
            WriteFixture("embedded-rules.json", other.Rules);
        }
    }
}
