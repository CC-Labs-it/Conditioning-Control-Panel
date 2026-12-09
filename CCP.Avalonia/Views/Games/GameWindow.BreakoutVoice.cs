using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Services.BackRoom;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games;

/// <summary>
/// The Breakout page's spoken word. On WPF the standalone Breakout page rides the Back Room host and its bridge
/// (BackRoomHostService.cs:231,431, <c>Voice = Voice</c>), so its <c>word.speak</c> frames reach BackRoomVoice at
/// Breakout's own subliminal level and <c>word.stop</c>, panic, minimise, exit and close cut the line. This head runs
/// Breakout without a bridge, so the same 10.21 handling (<see cref="BackRoomBridge.SpeakWord"/>) is wired here.
/// </summary>
internal sealed partial class GameWindow
{
    private IBackRoomVoice? _breakoutVoice;
    private IBackRoomVoice BreakoutVoice => _breakoutVoice ??= RoomVoiceFactory(true);

    /// <summary>The bridge's <c>Quiet</c> for this page: closing, on its way out, minimised or held by a panic press.</summary>
    private bool BreakoutQuiet => _closing || _shellExiting || _roomMinimized || _breakoutPanicSuspended;

    /// <summary>Test seam: how the voice's blocking work leaves the UI thread (WPF OffUi = Task.Run).</summary>
    internal Action<Action> BreakoutVoiceOffUi = work => Task.Run(work);

    private void HandleBreakoutWord(JObject message) =>
        BackRoomBridge.SpeakWord(message, BreakoutVoice, BreakoutQuiet,
            reply =>
            {
                if (Dispatcher.UIThread.CheckAccess()) { if (!_closing) Post(reply); }
                else Dispatcher.UIThread.Post(() => { if (!_closing) Post(reply); });
            },
            BreakoutVoiceOffUi, () => _closing, msg => Log.Debug("[Breakout] {Msg}", msg));

    /// <summary>WPF BackRoomBridge.StopVoice: word.stop, a suspend (panic, minimise), exit and close drop the line.</summary>
    private void StopBreakoutVoice()
    {
        if (!IsBreakout || _breakoutVoice is not { } voice) return;
        try { voice.Stop(); } catch (Exception ex) { Log.Debug("[Breakout] voice stop: {E}", ex.Message); }
    }
}
