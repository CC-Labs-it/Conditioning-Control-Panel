using System;
using System.IO;
using ConditioningControlPanel.Services.Quiz;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Graded Intake told a player the mic was "busy somewhere else" while nothing else used it (support,
/// 2026-12-02): the listen loop gave up on the first refusal, which is usually the wake loop it just
/// borrowed the mic from still closing its session. It now asks again, like the lock card does.
/// </summary>
public class IntakeBusyRetryTests
{
    [Fact]
    public void A_busy_mic_is_asked_again_six_times_then_reported()
    {
        for (int i = 0; i < IntakeSpeechPolicy.BusyRetries; i++)
            Assert.True(IntakeSpeechPolicy.RetryBusy(IntakeSpeechPolicy.ReasonBusy, i));
        Assert.False(IntakeSpeechPolicy.RetryBusy(IntakeSpeechPolicy.ReasonBusy, IntakeSpeechPolicy.BusyRetries));
        Assert.Equal(6, IntakeSpeechPolicy.BusyRetries);
        Assert.Equal(350, IntakeSpeechPolicy.BusyRetryMs);
    }

    [Theory]
    [InlineData(IntakeSpeechPolicy.ReasonConsent)]
    [InlineData(IntakeSpeechPolicy.ReasonNoMic)]
    [InlineData(IntakeSpeechPolicy.ReasonNoModel)]
    [InlineData(IntakeSpeechPolicy.ReasonError)]
    [InlineData(null)]
    public void Only_busy_is_retried(string? reason)
        => Assert.False(IntakeSpeechPolicy.RetryBusy(reason, 0));

    [Fact]
    public void The_listen_loop_retries_both_busy_paths()
    {
        var src = File.ReadAllText(Path.Combine(AppDir(), "Services", "Quiz", "IntakeHostService.Speech.cs"));
        Assert.Contains("IntakeSpeechPolicy.RetryBusy(reason, busyTries)", src);
        Assert.Contains("IntakeSpeechPolicy.RetryBusy(IntakeSpeechPolicy.ReasonBusy, busyTries)", src);
    }

    [Fact]
    public void Speech_flips_not_listening_together_with_the_session_guard()
    {
        // The session loop is Core SpeechEngine on the Linux line (the WPF SpeechService wraps it).
        var src = SourceRoots.ReadProductFile("Services", "Speech", "SpeechEngine.cs");
        var guard = src.IndexOf("Interlocked.Exchange(ref _sessionActive, 0);", StringComparison.Ordinal);
        Assert.True(guard > 0);
        var before = src.LastIndexOf("IsListening = false;", guard, StringComparison.Ordinal);
        Assert.True(before > 0 && guard - before < 120, "IsListening = false must sit right before the guard release");
    }

    private static string AppDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Services")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "ConditioningControlPanel");
    }
}
