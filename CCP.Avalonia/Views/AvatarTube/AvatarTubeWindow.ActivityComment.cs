// WPF AvatarTubeWindow.ChatInput.cs:104-111, 189-357: the double-click comment when AI chat cannot open.
using System;
using System.Threading.Tasks;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Awareness;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    public partial class AvatarTubeWindow
    {
        private DateTime _avatarLastInteraction = DateTime.MinValue;
        private int _avatarInteractionCount;

        private void TryAvatarActivityComment(DateTime now)
        {
            // Stricter than WPF: the panic quiet window silences the double-click comment too.
            if (_isGiggling || _isWaitingForAi || PanicAftermath.TriggersSilenced()
                || (now - _avatarLastInteraction).TotalSeconds < 1.5) return;
            _avatarLastInteraction = now;
            _ = TriggerAvatarActivityCommentAsync();
        }

        // WPF ChatInput.cs:189-357. Only reached when AI chat is off or unavailable, so WPF's AI
        // branches there never run; what is left is triggers, presets and the v2 arbiter.
        private async Task TriggerAvatarActivityCommentAsync()
        {
            var settings = CoreSettings.Current;
            if (settings.TriggerModeEnabled && settings.CustomTriggers is { Count: > 0 } triggers)
            {
                GigglePriority(triggers[_random.Next(triggers.Count)], aiGenerated: false);
                return;
            }

            if (++_avatarInteractionCount % 4 != 0)
            {
                GigglePriority(RandomBambiPhrase(), aiGenerated: false);
                return;
            }

            var category = App.WindowAwareness.CurrentActivity;
            if (category == ActivityCategory.Unknown || category == ActivityCategory.Idle)
            {
                GigglePriority(RandomBambiPhrase(), aiGenerated: false);
                return;
            }

            var detectedName = App.WindowAwareness.CurrentDetectedName;
            if (AwarenessV2Routing.IsActive && await TrySpeakAwarenessV2CommentAsync()) return;
            if (PanicAftermath.TriggersSilenced()) return;   // panic may land while the arbiter runs
            GigglePriority(AwarenessReactionPhrases.ForCategory(category, detectedName, _random,
                c => AwarenessReactionPhrases.Enabled(c)), aiGenerated: false);
        }

        // WPF ChatInput.cs:337-357: the last real frame goes through the arbiter (deny list, one ledger).
        private static async Task<bool> TrySpeakAwarenessV2CommentAsync()
        {
            try
            {
                var arbiter = AwarenessV2Routing.Arbiter;
                var frame = AwarenessLive.LastFrame;
                if (arbiter == null || frame == null) return false;
                var decision = await arbiter.SubmitAsync(frame).ConfigureAwait(true);
                return decision.Verdict != AwarenessVerdict.Silence;
            }
            catch (Exception ex)
            {
                Log.Debug("Double-click awareness comment failed: {Error}", ex.Message);
                return false;
            }
        }
    }
}
