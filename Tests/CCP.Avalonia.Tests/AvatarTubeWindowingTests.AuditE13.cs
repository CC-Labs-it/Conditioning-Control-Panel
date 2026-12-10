using System;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit e13 (handoff-1209/linux-parity/audit-e13.md) part A: the tube's chat log, listening bubble and
/// idle fallback read as WPF.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    private sealed class SteppedSpeechClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>E13-1: WPF EnterChatHistoryMode (ChatInput.cs:471-477) stops the thinking dots and the wait
    /// for the reply, so a companion opened to its log is no longer "busy" for the bark system.</summary>
    [Fact]
    public System.Threading.Tasks.Task OpeningTheLogEndsTheThinkingWait() => Run(detached: false, (main, tube) =>
    {
        CoreSettings.Current.AvatarEnabled = true;
        tube.StartThinkingAnimation();
        Assert.NotNull(tube.ThinkingFrame);
        Assert.True(tube.IsCompanionBusy(0));
        tube.ShowChatHistory();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(tube.ThinkingFrame);
        Assert.False(tube.IsCompanionBusy(0));
    });

    /// <summary>E13-2: WPF HideListeningBubble (Speech.cs:812-831) starts the speech gap when it collapses the
    /// listening bubble, so the next line waits its two seconds as after any other line.</summary>
    [Fact]
    public System.Threading.Tasks.Task ClosingTheListeningBubbleStartsTheSpeechGap() => Run(detached: false, (main, tube) =>
    {
        CoreSettings.Current.AvatarEnabled = true;
        var clock = new SteppedSpeechClock();
        tube.SpeechClock = clock;
        tube.ShowListeningBubble("listening");
        Dispatcher.UIThread.RunJobs();
        tube.HideListeningBubble();
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
        Assert.False(tube.IsSpeechReady());
        clock.Now = clock.Now.AddSeconds(2.1);
        Assert.True(tube.IsSpeechReady());
    });

    /// <summary>E13-3: WPF IdleTick (Speech.cs:1660-1661) falls back to a preset phrase when there is no bark
    /// engine; the phrase comes from the same mod-aware pool as the double-click and no-AI replies.</summary>
    [Fact]
    public System.Threading.Tasks.Task IdleTickWithNoBarkEngineSpeaksAPresetPhrase() => Run(detached: false, (main, tube) =>
    {
        CoreSettings.Current.AvatarEnabled = true;
        var oldEngine = BarkHead.Engine;
        try
        {
            BarkHead.Engine = null;
            tube.SpeechDelayScheduler = (_, fire) => { fire(); return static () => { }; };   // the preset lead-in at once
            Assert.False(tube.IsSpeaking);
            tube.IdleTick();
            Dispatcher.UIThread.RunJobs();
            Assert.True(tube.IsSpeaking);
            Assert.False(string.IsNullOrWhiteSpace(NoteLine(tube)));
        }
        finally { BarkHead.Engine = oldEngine; }
    });
}
