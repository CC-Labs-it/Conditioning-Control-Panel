// Moved to CCP.Core on the port line (lane zvr, 2026-12-11) from ConditioningControlPanel/Services/Vr: both heads
// share it. App.* locators became Core seams (Serilog Log, CoreSettings, CorePaths, CoreAccount, LockdownService.Current).
using System;

namespace ConditioningControlPanel.Services.Vr
{
    /// <summary>
    /// When the in-app browser's catalogue toast may carry its quiet second action, "See it in VR".
    /// Owner, 2026-12-10: "a nudge (subtle and not annoying) when they browse the in-built browser and
    /// land on a catalogue video ... we just need to link also the option to see it in VR".
    ///
    /// <para>Pure on purpose: every input is a parameter, so the frequency is pinned by tests and no
    /// window is needed. The rules:</para>
    /// <list type="bullet">
    /// <item>Never a second toast and never a sound: the action only ever rides on the catalogue toast
    /// that was already going to show (the head's ShowCatalogueLookupToast), so this class
    /// answers "add the button or not" and has no way to raise anything of its own.</item>
    /// <item>Only on a catalogue video that has VR (<see cref="VrCaps.Any"/>).</item>
    /// <item>Never while the engine or a session runs, and never during Lockdown.</item>
    /// <item>The off switch on the VR page wins over everything.</item>
    /// <item>A paired headset: on every VR-capable video.</item>
    /// <item>No headset paired: at most once a week, and three times in all.</item>
    /// </list>
    /// </summary>
    public static class VrNudgeRules
    {
        public const int UnpairedLifetimeCap = 3;
        public static readonly TimeSpan UnpairedGap = TimeSpan.FromDays(7);

        public readonly record struct Inputs(
            bool HasVr,
            bool NudgeOn,
            bool ShowRunning,
            bool Lockdown,
            bool Paired,
            int ShownCount,
            DateTime? LastShownUtc,
            DateTime NowUtc);

        /// <summary>True when the toast may carry "See it in VR".</summary>
        public static bool MayOffer(in Inputs i)
        {
            if (!i.HasVr || !i.NudgeOn) return false;
            if (i.ShowRunning || i.Lockdown) return false;
            if (i.Paired) return true;
            if (i.ShownCount >= UnpairedLifetimeCap) return false;
            if (i.LastShownUtc is { } last && i.NowUtc - last < UnpairedGap) return false;
            return true;
        }

        /// <summary>True when showing the action uses up one of the unpaired allowance (paired accounts
        /// are not counted, so pairing later never finds the allowance already spent).</summary>
        public static bool CountsAgainstAllowance(bool paired) => !paired;

        /// <summary>What a click on "See it in VR" does.</summary>
        public enum ClickResult
        {
            /// <summary>Send the video to the paired headset at once: one click from the toast.</summary>
            SendNow,
            /// <summary>Open the VR page on that video (no headset yet, not Prime, or Lockdown since).</summary>
            OpenPage,
        }

        public static ClickResult OnClick(bool paired, bool prime, bool lockdown) =>
            paired && prime && !lockdown ? ClickResult.SendNow : ClickResult.OpenPage;
    }
}
