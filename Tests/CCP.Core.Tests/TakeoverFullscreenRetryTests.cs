using System.Text.Json;
using ConditioningControlPanel.Services.Browser;
using Xunit;

namespace CCP.Core.Tests;

public class TakeoverFullscreenRetryTests
{
    [Fact]
    public void OnlyFirstRefusalWithoutActivationRequestsRetry()
    {
        const string denied = "{\"type\":\"fsDenied\",\"activation\":false}";
        Assert.True(TakeoverFullscreenRetry.ShouldRetryWithGesture(denied, false));
        Assert.False(TakeoverFullscreenRetry.ShouldRetryWithGesture(denied, true));
        Assert.False(TakeoverFullscreenRetry.ShouldRetryWithGesture("{\"type\":\"fsDenied\",\"activation\":true}", false));
        Assert.False(TakeoverFullscreenRetry.ShouldRetryWithGesture("{\"type\":\"fsDenied\",\"reason\":\"recheck\",\"activation\":false}", false));
        Assert.False(TakeoverFullscreenRetry.ShouldRetryWithGesture(null, false));
        Assert.False(TakeoverFullscreenRetry.ShouldRetryWithGesture("{\"type\":\"fsAsk\",\"activation\":false}", false));
    }

    [Fact]
    public void EvaluateParamsPreserveScriptAndRequestGesture()
    {
        const string script = "a('\\\"b\\\"')";
        using var json = JsonDocument.Parse(TakeoverFullscreenRetry.EvaluateParams(script));
        Assert.Equal(script, json.RootElement.GetProperty("expression").GetString());
        Assert.True(json.RootElement.GetProperty("userGesture").GetBoolean());
    }

    [Fact]
    public void FocusOnlyRaisesVisibleUnminimizedInactiveHost()
    {
        Assert.True(TakeoverFullscreenRetry.ShouldRaiseHost(true, false, false));
        Assert.False(TakeoverFullscreenRetry.ShouldRaiseHost(false, false, false));
        Assert.False(TakeoverFullscreenRetry.ShouldRaiseHost(true, true, false));
        Assert.False(TakeoverFullscreenRetry.ShouldRaiseHost(true, false, true));
        Assert.Equal(150, TakeoverFullscreenRetry.FocusSettleMs);
    }

    /// <summary>Preview bug 8: the refusal decision is split by reason for the log, and still retries in exactly
    /// the cases the host's old condition did (ask seen, inside five seconds, host armed, ShouldRetryWithGesture).</summary>
    [Fact]
    public void DecideRetriesExactlyWhenTheOldRuleDidAndNamesEveryOtherReason()
    {
        string?[] messages =
        {
            null, "", "{\"type\":\"fsAsk\",\"activation\":false}",
            "{\"type\":\"fsDenied\",\"activation\":false}", "{\"type\":\"fsDenied\",\"activation\":true}",
            "{\"type\":\"fsDenied\",\"reason\":\"recheck TypeError\",\"activation\":false}",
            "{\"type\":\"fsDenied\",\"reason\":\"TypeError: not granted\",\"connected\":true,\"visibility\":\"visible\",\"activation\":false}",
        };
        foreach (var m in messages)
        foreach (var asked in new[] { false, true })
        foreach (var expired in new[] { false, true })
        foreach (var host in new[] { false, true })
        foreach (var retried in new[] { false, true })
        {
            bool old = asked && !expired && host && TakeoverFullscreenRetry.ShouldRetryWithGesture(m, retried);
            var step = TakeoverFullscreenRetry.Decide(m, asked, expired, host, retried);
            Assert.Equal(old, step == TakeoverFullscreenRetry.DenyStep.GestureRetry);
        }
        const string denied = "{\"type\":\"fsDenied\",\"activation\":false}";
        Assert.Equal(TakeoverFullscreenRetry.DenyStep.NotAsked, TakeoverFullscreenRetry.Decide(denied, false, false, true, false));
        Assert.Equal(TakeoverFullscreenRetry.DenyStep.AskExpired, TakeoverFullscreenRetry.Decide(denied, true, true, true, false));
        Assert.Equal(TakeoverFullscreenRetry.DenyStep.NoTakeoverHost, TakeoverFullscreenRetry.Decide(denied, true, false, false, false));
        Assert.Equal(TakeoverFullscreenRetry.DenyStep.AlreadyRetried, TakeoverFullscreenRetry.Decide(denied, true, false, true, true));
        Assert.Equal(TakeoverFullscreenRetry.DenyStep.RecheckRefused,
            TakeoverFullscreenRetry.Decide("{\"type\":\"fsDenied\",\"reason\":\"recheck x\",\"activation\":false}", true, false, true, false));
        Assert.Equal(TakeoverFullscreenRetry.DenyStep.PageHadActivation,
            TakeoverFullscreenRetry.Decide("{\"type\":\"fsDenied\",\"activation\":true}", true, false, true, false));
        Assert.Equal(TakeoverFullscreenRetry.DenyStep.NotADenial, TakeoverFullscreenRetry.Decide("{\"type\":\"fsAsk\"}", true, false, true, false));
    }

    [Fact]
    public void PageStateReadsQuotedAndRawAnswersAndRefusesJunk()
    {
        const string raw = "{\"fs\":false,\"vw\":640,\"vh\":360,\"ww\":2560,\"wh\":1440,\"focus\":true,\"act\":false,\"stopped\":false}";
        var quoted = JsonSerializer.Serialize(raw);
        foreach (var answer in new[] { raw, quoted })
        {
            var s = Assert.NotNull(TakeoverFullscreenRetry.ReadPageState(answer));
            Assert.Equal((false, 640, 360, 2560, 1440, true, false, false),
                (s.PageFullscreen, s.VideoWidth, s.VideoHeight, s.WindowWidth, s.WindowHeight, s.Focus, s.Activation, s.Stopped));
            Assert.False(s.VideoFillsWindow);   // the not-fullscreen video SOD saw: a small player in a big window
        }
        Assert.True(Assert.NotNull(TakeoverFullscreenRetry.ReadPageState(
            "{\"fs\":true,\"vw\":2560,\"vh\":1080,\"ww\":2560,\"wh\":1440}")).VideoFillsWindow);   // letterboxed counts
        Assert.False(Assert.NotNull(TakeoverFullscreenRetry.ReadPageState("{\"vw\":0,\"vh\":0,\"ww\":0,\"wh\":0}")).VideoFillsWindow);
        Assert.Null(TakeoverFullscreenRetry.ReadPageState(null));
        Assert.Null(TakeoverFullscreenRetry.ReadPageState("null"));
        Assert.Null(TakeoverFullscreenRetry.ReadPageState("not json"));
        Assert.Null(TakeoverFullscreenRetry.ReadPageState("[1,2]"));
    }

    /// <summary>Preview bug 8, option A: on the gesture engine a refusal that the gesture did not fix takes the
    /// host fallback once; a fullscreen host or page, a stopped takeover and the Linux engine never do.</summary>
    [Fact]
    public void HostFallbackOnlyWhenTheGestureDidNotLandAndOnlyOnce()
    {
        Assert.True(TakeoverFullscreenRetry.ShouldTakeHostFallback(gestureEngine: true, alreadyTried: false, hostFullscreen: false, pageFullscreen: false, takeoverStopped: false));
        Assert.False(TakeoverFullscreenRetry.ShouldTakeHostFallback(true, alreadyTried: true, false, false, false));
        Assert.False(TakeoverFullscreenRetry.ShouldTakeHostFallback(true, false, hostFullscreen: true, false, false));
        Assert.False(TakeoverFullscreenRetry.ShouldTakeHostFallback(true, false, false, pageFullscreen: true, false));
        Assert.False(TakeoverFullscreenRetry.ShouldTakeHostFallback(true, false, false, false, takeoverStopped: true));
        Assert.False(TakeoverFullscreenRetry.ShouldTakeHostFallback(gestureEngine: false, false, false, false, false));
        // The re-check's refusal is named as such even after the retry, which is when it always arrives.
        Assert.Equal(TakeoverFullscreenRetry.DenyStep.RecheckRefused, TakeoverFullscreenRetry.Decide(
            "{\"type\":\"fsDenied\",\"reason\":\"recheck TypeError: not granted\",\"activation\":false}", true, false, true, alreadyRetried: true));
    }

    [Fact]
    public void StateProbeReadsNoAddress()
    {
        Assert.DoesNotContain("location", TakeoverFullscreenRetry.StateProbeScript);
        Assert.DoesNotContain("href", TakeoverFullscreenRetry.StateProbeScript);
        Assert.DoesNotContain("src", TakeoverFullscreenRetry.StateProbeScript);
        Assert.DoesNotContain("requestFullscreen", TakeoverFullscreenRetry.StateProbeScript);
    }
}
