using System;
using System.Linq;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    private int _levelReactionVersion;
    private bool _levelReactionsAttached;
    private DispatcherTimer? _companionGreetingDebounce;

    // WPF AvatarTubeWindow.xaml.cs:310-315 and Reactions.cs:542-568.
    private void AttachCompanionLevels()
    {
        DetachCompanionLevels();
        _levelReactionsAttached = true;
        CompanionCore.LevelUp += OnTubeCompanionLevelUp;
        CompanionCore.Switched += OnTubeCompanionSwitched;
        ProgressionBank.LevelUp += OnTubePlayerLevelUp;
    }

    private void DetachCompanionLevels()
    {
        _levelReactionsAttached = false;
        Interlocked.Increment(ref _levelReactionVersion);
        CompanionCore.LevelUp -= OnTubeCompanionLevelUp;
        CompanionCore.Switched -= OnTubeCompanionSwitched;
        ProgressionBank.LevelUp -= OnTubePlayerLevelUp;
        _companionGreetingDebounce?.Stop();
    }

    private void OnTubeCompanionLevelUp(CompanionId companion, int level)
    {
        int version = Volatile.Read(ref _levelReactionVersion);
        RunOnAvatar(() =>
        {
            if (!_levelReactionsAttached) return;
            UpdateTitleDisplay();
            if (level != CompanionProgress.MaxLevel && level % 10 != 0)
            {
                if (version == Volatile.Read(ref _levelReactionVersion) && !PanicAftermath.TriggersSilenced()) SpeakLevelUpPhrase();
                return;
            }
            var name = CompanionDefinition.GetById(companion).Name;
            var modName = CoreMods.IsCCPDefault ? CoreMods.Service?.GetCompanionName() : null;
            name = !string.IsNullOrWhiteSpace(modName) ? modName : CoreMods.MakeModAware(name);
            var line = level == CompanionProgress.MaxLevel
                ? $"{name} reached MAX LEVEL."
                : $"{name} is now level {level}.";
            // Owner call A on #5440 (2026-11-18): a milestone earned in the post-panic quiet, or one a panic
            // retired on its way to the UI, is recorded silently in history: no bubble, no giggle.
            if (version != Volatile.Read(ref _levelReactionVersion) || PanicAftermath.TriggersSilenced())
            {
                AddToChatHistory(line, isUser: false);
                return;
            }
            GigglePriority(line, aiGenerated: false);   // WPF Reactions.cs:557,561: default playSound giggles
        });
    }
    private void OnTubePlayerLevelUp(int level)
    {
        int version = Volatile.Read(ref _levelReactionVersion);
        RunOnAvatar(() =>
        {
            if (_levelReactionsAttached && version == Volatile.Read(ref _levelReactionVersion) && !PanicAftermath.TriggersSilenced())
                SpeakLevelUpPhrase();
        });
    }

    private void SpeakLevelUpPhrase()
    {
        var phrases = CompanionPhraseEditorDialog.LoadPhrases().Where(p => p.Category == "LevelUp" && p.IsEnabled).ToArray();
        if (phrases.Length == 0) return;
        var phrase = phrases[_random.Next(phrases.Length)];
        Giggle(phrase.Text, phraseAudioPath: phrase.AudioFilePath ?? CompanionEventAudio.Resolve(phrase.Text));
    }

    private void OnTubeCompanionSwitched(CompanionId companion)
    {
        int version = Volatile.Read(ref _levelReactionVersion);
        RunOnAvatar(() =>
        {
            if (!_levelReactionsAttached || version != Volatile.Read(ref _levelReactionVersion) || PanicAftermath.TriggersSilenced()) return;
            UpdateTitleDisplay();
            ClearSpeechQueue();
            _speechTimer?.Stop();
            _isGiggling = false;
            _companionGreetingDebounce?.Stop();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _companionGreetingDebounce = timer;
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (!_levelReactionsAttached || version != Volatile.Read(ref _levelReactionVersion) || PanicAftermath.TriggersSilenced()) return;
                var name = CoreMods.MakeModAware(CompanionDefinition.GetById(companion).Name);
                Giggle(CoreMods.MakeModAware(Loc.GetF("avatar_companion_switch_greeting", name)));
            };
            timer.Start();
        });
    }

}
