using System.Net.Http;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

public sealed class AccountTransportTests
{
    [Theory]
    [InlineData("X-Auth-Token")]
    [InlineData("X-CCP-Auth-Token")]
    [InlineData("Authorization")]
    [InlineData("X-CCP-Signature")]
    public void SensitiveRequestsNeverFollowAutomaticRedirects(string header)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.invalid/");
        Assert.False(AccountTransport.Protected(request));
        request.Headers.Add(header, "Test");
        Assert.True(AccountTransport.Protected(request));
        using var handler = AccountTransport.PrivateHandler();
        Assert.False(handler.AllowAutoRedirect);
    }
}
