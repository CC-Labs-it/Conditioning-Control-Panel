using System;
using System.IO;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Services.Audio;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF's <c>System.Media.SystemSounds.Asterisk.Play()</c> and <c>.Exclamation.Play()</c> (App.xaml.cs:527 quest
/// completion, :6091 achievement unlock, MainWindow.Roadmap.cs:461 roadmap step). On Windows this asks for the
/// same alert through <c>MessageBeep</c>, which is what .NET's SystemSound.Play calls, so the player hears the
/// sound their own Windows sound scheme assigns to that event, or nothing when they set it to none. Linux has
/// no system sound scheme to ask, so a bundled chime file at master volume stands in there.
/// Each cue is noted in the recent-sounds ring under WPF's player names (EngineOffAudioLog.Note).
/// </summary>
internal static class SystemSound
{
    /// <summary>The MessageBeep types WPF's SystemSounds use (MB_ICONASTERISK, MB_ICONEXCLAMATION), plus the two
    /// a native MessageBox sounds for its Error and Question icons (MB_ICONHAND, MB_ICONQUESTION).</summary>
    internal enum Kind : uint
    {
        Asterisk = 0x40,
        Exclamation = 0x30,
        Hand = 0x10,
        Question = 0x20,
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MessageBeep(uint type);

    /// <summary>Test seam: which branch runs.</summary>
    internal static Func<bool> IsWindows = OperatingSystem.IsWindows;

    /// <summary>The Windows alert. Null (silent) until <see cref="Arm"/>: Program arms it for a real launch only,
    /// so a test or probe on a Windows desk never sounds the owner's speakers.</summary>
    internal static Action<Kind>? Beep;

    /// <summary>A real launch: the Windows branch asks user32 MessageBeep.</summary>
    internal static void Arm() => Beep = kind => { if (OperatingSystem.IsWindows()) MessageBeep((uint)kind); };

    /// <summary>Test seam: the Linux stand-in (path, volume, tag). Default is the head's one-shot player.</summary>
    internal static Action<string, float, string> Chime = (path, volume, tag) => CoreAudio.PlayOneShot(path, volume, tag);

    /// <summary>
    /// Plays <paramref name="kind"/> as WPF does on Windows; elsewhere plays <paramref name="linuxChime"/> from
    /// Resources/sounds. <paramref name="player"/> is WPF's recent-sounds name ("system:achievement"),
    /// <paramref name="tag"/> the one-shot tag the Linux player logs under.
    /// </summary>
    internal static void Play(Kind kind, string player, string linuxChime, string tag)
    {
        try
        {
            if (IsWindows())
            {
                if (Beep is not { } beep) return;
                beep(kind);
                // WPF EngineOffAudioLog.Note(player, "Asterisk"): the ring takes every sound.
                RecentSounds.Shared.Note(player, kind.ToString(),
                    CoreEngine.IsRunning || CoreSession.IsSessionRunning, false, DateTime.Now);
                return;
            }
            Chime(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "sounds", linuxChime),
                Math.Clamp(CoreSettings.Current.MasterVolume / 100f, 0f, 1f), tag);
        }
        catch (Exception ex) { Serilog.Log.Debug("System sound {Kind} failed: {E}", kind, ex.Message); }   // WPF: "Ignore if sound fails"
    }
}
