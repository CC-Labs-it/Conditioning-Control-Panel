// Adapted from parity/trunk a4ee52d40cd347d288dcf7fdaa8445b79f8e5038, AvatarSets.cs;
// WPF AvatarTubeWindow.Avatar.cs:214,395,850-995 and CirceEmotes.cs:193-256.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    private bool _rosterAvatarSwitchPending;
    private int _avatarSwitchGeneration;
    private volatile bool _avatarSetsClosed;
    private int _maxUnlockedSet = 1;
    private Action _cancelAvatarSwitch = static () => { };

    /// <summary>WPF AvatarTubeWindow.Avatar.cs:197-200: feature level gating was removed in 7.1.5,
    /// so every base avatar set is unlocked from level 1.</summary>
    public static int GetAvatarSetForLevel(int level) => 7;

    // Test seam for the level-unlock auto-switch branch of UpdateAvatarForLevel.
    internal static Func<int, int> AvatarSetForLevel = GetAvatarSetForLevel;

    // Timer seam, like SpeechDelayScheduler: tests advance the fade boundary without sleeping.
    internal Func<TimeSpan, Action, Action> AvatarSwitchScheduler = static (delay, fire) =>
    {
        var timer = new DispatcherTimer { Interval = delay };
        timer.Tick += (_, _) => { timer.Stop(); fire(); };
        timer.Start();
        return timer.Stop;
    };

    private static bool SupportsAvatarSet(int set)
    {
        var supported = CoreMods.ActiveModPackage?.Manifest.SupportedAvatarSets;
        return supported == null || supported.Count == 0 || supported.Contains(set);
    }

    // 7.1.5 removed level gates. Keep the original unlock ORDER, including custom sets.
    private static int[] SupportedAvatarSets()
    {
        var sets = new[] { 1, 2, 3, 4, 7, 5, 6 }.Where(SupportsAvatarSet);
        var custom = CoreMods.ActiveModPackage?.Manifest.CustomAvatarSets;
        if (custom != null)
            sets = sets.Concat(custom.OrderBy(c => c.UnlockLevel).Select(c => c.SetNumber).Where(SupportsAvatarSet));
        return sets.ToArray();
    }

    // Parsed once and never fatal, like WPF CirceEmotes.cs:279-309.
    private static (string Mod, int Set)[]? _registeredEmoteSets;
    private static IEnumerable<(string Mod, int Set)> RegisteredEmoteSets()
    {
        if (_registeredEmoteSets != null) return _registeredEmoteSets;
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://CCP.Avalonia/Resources/avatar_emotes_registry.json"));
            using var reader = new StreamReader(stream);
            // Core rule: a "generation" row (Rain v2) is a whole avatar, never an avatar set.
            var (sets, _) = ConditioningControlPanel.Services.Companion.AvatarGenerationRule.ParseRegistry(reader.ReadToEnd());
            return _registeredEmoteSets = sets.Select(e => (e.modId, e.set)).ToArray();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Avatar emote registry unreadable; no emote sets");
            return _registeredEmoteSets = Array.Empty<(string, int)>();
        }
    }

    private static int? SingleEmoteSet()
    {
        var sets = new SortedSet<int>(RegisteredEmoteSets()
            .Where(e => string.Equals(e.Mod, CoreMods.ActiveModId, StringComparison.OrdinalIgnoreCase)).Select(e => e.Set));
        var installed = CoreMods.ActiveModPackage?.InstalledPath;
        try
        {
            if (!string.IsNullOrEmpty(installed))
            {
                var root = Path.Combine(installed, "resources", "emotes");
                if (Directory.Exists(root))
                    foreach (var folder in Directory.EnumerateDirectories(root, "set*"))
                        if (int.TryParse(Path.GetFileName(folder).AsSpan(3), out int n) && n > 0
                            && File.Exists(Path.Combine(folder, "emotes.json"))) sets.Add(n);
            }
        }
        catch (IOException) { } // a removed/unreadable user mod keeps the registry fallback
        catch (UnauthorizedAccessException) { }
        if (sets.Count != 1) return null;
        int only = sets.Single();
        var manifest = CoreMods.ActiveModPackage?.Manifest;
        bool others = (manifest?.SupportedAvatarSets?.Any(n => n != only) ?? false)
            || (manifest?.CustomAvatarSets?.Any(c => c.SetNumber != only) ?? false);
        return others ? null : only;
    }

    // Test seam: the active mod's companion name (WPF App.Mods.GetCompanionName()).
    internal static Func<string?> CompanionNameSource = static () => CoreMods.Service?.GetCompanionName();

    /// <summary>WPF NeutralTubeTitle (Avatar.cs:944-949): on CCP Default wearing the single animated
    /// avatar, the tube and the Look label read the mod's neutral companion name. Not upper-cased.</summary>
    internal static string? NeutralTubeTitle()
    {
        if (!CoreMods.IsCCPDefault || SingleEmoteSet() == null) return null;
        string? name;
        try { name = CompanionNameSource(); } catch { name = null; }
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    internal int[] PickableAvatarSets() => SingleEmoteSet() is int only ? new[] { only }
        : _portrait != null ? Enumerable.Range(1, _portrait.Manifest.Skins.Count).ToArray() : SupportedAvatarSets();

    private int ResolveStartAvatarSet()
    {
        var s = CoreSettings.Current;
        var sets = PickableAvatarSets();
        int set = ModAvatarLooks.StoredFor(s.ModAvatarSet, CoreMods.ActiveModId, sets) ?? s.SelectedAvatarSet;
        if (_portrait == null && CoreMods.ActiveModPackage?.Manifest.CustomAvatarSets?.Any(c => c.SetNumber == set) != true)
            set = Math.Clamp(set, 1, 7);
        return sets.Contains(set) || sets.Length == 0 ? set : sets[^1];
    }

    private void UpdateNavigationArrows()
    {
        var sets = PickableAvatarSets();
        int i = Array.IndexOf(sets, _currentAvatarSet);
        this.FindControl<Border>("BtnPrevAvatar")!.IsVisible = sets.Length > 1 && i > 0;
        this.FindControl<Border>("BtnNextAvatar")!.IsVisible = sets.Length > 1 && i >= 0 && i < sets.Length - 1;
        UpdateGenerationPill();
    }

    private void StepAvatarSet(int delta)
    {
        var sets = PickableAvatarSets();
        int i = Array.IndexOf(sets, _currentAvatarSet), next = i + delta;
        if (i >= 0 && next >= 0 && next < sets.Length) SelectAvatarSet(sets[next]);
    }

    internal bool SelectAvatarSet(int setNumber)
    {
        if (_avatarSetsClosed || setNumber == _currentAvatarSet || !PickableAvatarSets().Contains(setNumber)) return false;
        SwitchToAvatarSet(setNumber, notifyBark: true);
        return true;
    }

    // WPF AvatarTubeWindow.Avatar.cs:395-502: persisted switch with 200 ms fade and companion coupling.
    private void SwitchToAvatarSet(int setNumber, bool notifyBark = false)
    {
        CancelAvatarSwitch();
        _currentAvatarSet = setNumber;
        var s = CoreSettings.Current;
        s.SelectedAvatarSet = setNumber;
        ModAvatarLooks.Store(s.ModAvatarSet, CoreMods.ActiveModId, setNumber);
        CoreSettings.Save();
        // WPF notifies as soon as the user picks; coupling waits until the fade settles.
        if (notifyBark) BarkHead.Engine?.Raise("AvatarChanged");
        FadeAvatarSwitch(() =>
        {
            if (_portrait == null && CompanionForAvatarSet(setNumber) is { } companion) CoreModsHooks.SwitchCompanion?.Invoke(companion);
            ApplyAvatarSet();
            UpdateNavigationArrows();
        });
    }

    /// <summary>WPF AvatarTubeWindow.Avatar.cs:243-268: update max unlocked avatar set for the player's
    /// level, auto-switching when a higher set unlocks, then refresh title display and navigation arrows.</summary>
    public void UpdateAvatarForLevel(int newLevel) => RunOnAvatar(() =>
    {
        if (_avatarSetsClosed) return;
        int newMaxSet = AvatarSetForLevel(newLevel);
        if (newMaxSet > _maxUnlockedSet)
        {
            Serilog.Log.Information("New avatar unlocked! Set {NewSet} at level {Level}", newMaxSet, newLevel);
            _maxUnlockedSet = newMaxSet;
            if (SingleEmoteSet() == null && PickableAvatarSets().Contains(newMaxSet))
                SwitchToAvatarSet(newMaxSet);
        }
        UpdateTitleDisplay();
        UpdateNavigationArrows();
    });

    // WPF AvatarTubeWindow.Avatar.cs:477-497: paint between two 200 ms opacity fades.
    private void FadeAvatarSwitch(Action paint)
    {
        int generation = _avatarSwitchGeneration;
        _avatarBorder.Transitions ??= new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(200) },
        };
        _avatarBorder.Opacity = 0;
        _cancelAvatarSwitch = AvatarSwitchScheduler(TimeSpan.FromMilliseconds(200), () =>
        {
            if (_avatarSetsClosed || generation != _avatarSwitchGeneration) return;
            _cancelAvatarSwitch = static () => { };
            _rosterAvatarSwitchPending = false;
            paint();
            _avatarBorder.Opacity = 1;
        });
    }

    private void CancelAvatarSwitch(bool finishRoster = false)
    {
        bool settle = finishRoster && _rosterAvatarSwitchPending && !_avatarSetsClosed;
        _rosterAvatarSwitchPending = false;
        ++_avatarSwitchGeneration;
        _cancelAvatarSwitch();
        _cancelAvatarSwitch = static () => { };
        _avatarBorder.Transitions = null; // cancellation restores visibility immediately, including panic
        _avatarBorder.Opacity = 1;
        if (settle)
        {
            ApplyAvatarSet();
            UpdateNavigationArrows();
        }
    }

    private void OnTubeModChanged(object? sender, ModPackage mod) => RunOnAvatar(() =>
    {
        if (_avatarSetsClosed) return;
        CancelAvatarSwitch();
        LoadPortrait();
        var s = CoreSettings.Current;
        var sets = PickableAvatarSets();
        var only = SingleEmoteSet();
        int next = only ?? ModAvatarLooks.ForModSwitch(s.ModAvatarSet, CoreMods.ActiveModId,
            s.SelectedAvatarSet, _currentAvatarSet, sets);
        // A single-emote mod pins its own look without replacing the last global pick.
        if (only == null && next != _currentAvatarSet) s.SelectedAvatarSet = next;
        _currentAvatarSet = next;
        ApplyAvatarSet();
        RefreshTubeGlass();
        RefreshTubeLayout();
        UpdateNavigationArrows();
        UpdateQuickMenuState();
        UpdatePosition();
    });
}
