using System;
using System.Linq;
using System.Reflection;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Row B259: an activate that threw after the active mod moved left the old id on disk; the next pass of the
/// pending first-run choice saw "already active" and cleared the choice without saving, so it was lost at the next
/// launch. That branch now saves the active mod's id when the settings miss it.</summary>
public sealed class PendingModChoiceSaveTests
{
    [Fact]
    public void AChoiceAlreadyActive_IsSavedWhenTheSettingsMissIt() => AvaloniaTestDispatcher.Run(() =>
    {
        var oldMods = AvApp.Mods;
        var oldProvider = CoreSettings.ServiceProvider;
        var settings = CoreSettings.Service ?? new SettingsService();   // the pending choice lives in the service's settings
        CoreSettings.ServiceProvider = () => settings;
        var s = CoreSettings.Current;
        var old = (s.ActiveModId, s.PendingModActivationId);
        var mods = new ModService();
        try
        {
            SetMods(mods);
            var saved = mods.ActiveModId;
            var chosen = mods.InstalledMods.Keys.First(id => !string.Equals(id, saved, StringComparison.OrdinalIgnoreCase));
            mods.ActivateMod(chosen);                 // moved in memory, as an activate that threw after the move leaves it
            Assert.Equal(chosen, mods.ActiveModId);
            s.ActiveModId = saved;                    // ... with the old id still in the settings
            s.PendingModActivationId = chosen;
            MainShellWindow.ApplyPendingModChoice(MainShellWindow.ModChoiceTrigger.PackArrived);
            Assert.Equal(chosen, s.ActiveModId);
            Assert.Null(PendingModChoice.Pending);
        }
        finally
        {
            SetMods(oldMods);
            (s.ActiveModId, s.PendingModActivationId) = old;
            CoreSettings.ServiceProvider = oldProvider;
        }
    });

    private static void SetMods(ModService? mods) =>
        typeof(AvApp).GetProperty(nameof(AvApp.Mods), BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, mods);
}
