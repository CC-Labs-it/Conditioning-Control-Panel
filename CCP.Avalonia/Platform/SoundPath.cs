using System.IO;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF <c>ModResourceResolver.ResolveAudioPath</c> (ModResourceResolver.cs:362-378): the active mod's replacement cue
/// first (with its .wav/.mp3 swap), then the shipped cue from the install folder, then from a downloaded content
/// pack. A miss everywhere comes back as the install-folder path, so a caller's "file missing" check stays silent.
/// </summary>
internal static class SoundPath
{
    /// <param name="soundRelative">A sounds-relative cue such as "chime1.mp3" or "sparkles/chord.wav".</param>
    internal static string Resolve(string soundRelative) =>
        CoreModArt.AudioOverridePath(soundRelative)
        ?? ContentLocator.Resolve(Path.Combine("Resources", "sounds", soundRelative.Replace('/', Path.DirectorySeparatorChar)));
}
