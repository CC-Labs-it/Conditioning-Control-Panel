using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Services.AIService;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Row B68 (#1661): the own-key AI client waits 5 minutes for a model on a loopback or private address
/// (as the built-in local client does) and 60 seconds for a hosted one. Only a literal address or "localhost"
/// counts; a host name that merely looks private is not trusted.</summary>
public sealed class OwnEndpointTimeoutTests
{
    [Theory]
    [InlineData("http://localhost:11434/v1/")]
    [InlineData("http://LOCALHOST:1234/v1/")]
    [InlineData("http://127.0.0.1:5000/v1/")]
    [InlineData("http://127.4.5.6/v1/")]
    [InlineData("http://[::1]:8080/v1/")]
    [InlineData("http://10.0.0.7:8080/v1/")]
    [InlineData("http://172.16.0.1/v1/")]
    [InlineData("http://172.31.255.254/v1/")]
    [InlineData("http://192.168.1.20:5001/v1/")]
    [InlineData("http://169.254.10.10/v1/")]
    [InlineData("http://[fd12:3456::1]/v1/")]
    [InlineData("http://[fe80::1]/v1/")]
    [InlineData("http://[::ffff:192.168.1.20]/v1/")]
    public void A_loopback_or_private_address_gets_five_minutes(string url) =>
        Assert.Equal(TimeSpan.FromMinutes(5), OwnEndpointTimeout.For(new Uri(url)));

    [Theory]
    [InlineData("https://api.openai.com/v1/")]
    [InlineData("https://openrouter.ai/api/v1/")]
    [InlineData("http://192.168.1.5.example.com/v1/")]   // a name that only reads like a private address
    [InlineData("http://10.0.0.1.nip.io/v1/")]
    [InlineData("http://localhost.example.com/v1/")]
    [InlineData("http://local-ai/v1/")]                  // a bare name is never resolved
    [InlineData("http://172.32.0.1/v1/")]
    [InlineData("http://172.15.255.255/v1/")]
    [InlineData("http://8.8.8.8/v1/")]
    [InlineData("http://[2001:db8::1]/v1/")]
    public void Any_other_host_keeps_sixty_seconds(string url) =>
        Assert.Equal(TimeSpan.FromSeconds(60), OwnEndpointTimeout.For(new Uri(url)));

    [Fact]
    public void No_endpoint_keeps_sixty_seconds() => Assert.Equal(TimeSpan.FromSeconds(60), OwnEndpointTimeout.For(null));

    // Both requests of the own-key client take their deadline from the rule; the client no longer stops at 60 s.
    [Fact]
    public void The_own_key_client_takes_each_requests_deadline_from_the_rule()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Core", "Services", "AIService", "OpenAiCompatibleService.cs"));
        Assert.Equal(2, Regex.Matches(src, @"CancelAfter\(OwnEndpointTimeout\.For\(endpointUri\)\)").Count);
        Assert.Equal(2, Regex.Matches(src, @"_httpClient\.SendAsync\(request, deadline\.Token\)").Count);
        Assert.DoesNotContain("_httpClient.SendAsync(request, cancellationToken)", src);
        Assert.DoesNotContain("Timeout = TimeSpan.FromSeconds(60)", src);
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
