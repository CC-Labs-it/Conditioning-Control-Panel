// PORTED from ConditioningControlPanel/Services/Chaos/ChaosStoryCards.cs (WPF 7.4.5) and the director wiring at
// ConditioningControlPanel/App.xaml.cs:509-513.
using System;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Services.Chaos;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Chaos;

/// <summary>
/// WPF ChaosStoryCards: opens a <see cref="ChaosConversation"/> as a character card in the existing
/// <see cref="ChaosOverlayWindow"/> card host. In a live descent <see cref="ChaosRunHost.PlayStoryCard"/> claims the
/// lesson-card pause and shows the card over the zone plate; at the hub a standalone overlay shows it over the hub
/// backdrop and closes itself when done. The director routes an eligible STORY trigger here.
/// </summary>
internal static class ChaosStoryCards
{
    /// <summary>WPF App.xaml.cs:509-513: the Core director and hooks get this head's run mode, voice and cards. The
    /// voice is the recorded Madam clip (<see cref="ChaosNarrator.Speak"/>); a line with no clip stays text only.</summary>
    internal static void WireDirector()
    {
        ChaosNarrativeDirector.ActiveMode = () => ChaosRunHost.ActiveMode;
        ChaosNarrativeDirector.OnSpeak = ChaosNarrator.Speak;
        ChaosNarrativeDirector.OnPlayConversation = Play;
        ChaosNarrativeHooks.IsScripting = () => ChaosRunHost.IsScripting;
        ChaosNarrativeHooks.OnResetNarrator = ChaosNarrator.Reset;
    }

    /// <summary>Tests: the standalone card's window, so a test can close it.</summary>
    internal static ChaosOverlayWindow? Standalone { get; private set; }

    public static void Play(ChaosConversation convo)
    {
        if (convo == null) return;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (ChaosRunHost.IsActive) ChaosRunHost.PlayStoryCard(convo);
                else PlayStandalone(convo);
            }
            catch (Exception ex) { Log.Warning("ChaosStoryCards.Play failed: {E}", ex.Message); }
        });
    }

    // Hub (or anywhere without a live run): a transient overlay instance that hosts the card and closes on completion.
    private static void PlayStandalone(ChaosConversation convo)
    {
        IImage? bg = ChaosArt.Resolve("hub", "backdrop") ?? ChaosArt.Resolve("backdrops", "depth1");
        var win = ChaosOverlayWindow.ForRun();
        Standalone = win;
        win.Show();
        win.ShowConversation(convo, bg, onComplete: () =>
        {
            if (ReferenceEquals(Standalone, win)) Standalone = null;
            try { win.Close(); } catch { }
        });
    }
}
