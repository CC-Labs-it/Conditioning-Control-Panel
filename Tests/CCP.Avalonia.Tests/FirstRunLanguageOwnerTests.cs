using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF FirstRunWizard(MainWindow owner) reads the OS display language with its owner already known
/// (FirstRunWizard.xaml.cs:486, :763): a language defaulted from the OS goes through MainWindow.ApplyLanguageSelection,
/// so the shell's two selectors follow and the restart notice shows, and the wizard opens in that language. This head
/// built the wizard ownerless, switched the language statically, then re-applied the already-loaded code from Run, so
/// the shell never raised its restart notice.
/// </summary>
public class FirstRunLanguageOwnerTests
{
    [Fact]
    public Task AnOsLanguageDefaultGoesThroughTheShell() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var service = new SettingsService();
        var old = CoreSettings.ServiceProvider;
        var culture = FirstRunWizard.SystemUiCulture;
        CoreSettings.ServiceProvider = () => service;
        MainShellWindow? shell = null;
        FirstRunWizard? wizard = null;
        try
        {
            CoreSettings.Current.Welcomed = true;
            CoreSettings.Current.HasAcceptedAgeVerification = true;
            MainShellWindow.SetApplicationLanguage("en");
            shell = new MainShellWindow { OpenWelcomeShow = _ => false };
            shell.Show(); Dispatcher.UIThread.RunJobs();
            FirstRunWizard.SystemUiCulture = () => CultureInfo.GetCultureInfo("it-IT");
            wizard = new FirstRunWizard(shell);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("it", CoreSettings.Current.Language);
            Assert.Equal("it", (shell.Named<ComboBox>("CmbLanguagePill")?.SelectedItem as ComboBoxItem)?.Tag as string);
            Assert.Equal(Loc.Get("msg_restart_to_apply"), shell.Named<TextBlock>("TxtBannerSecondary")?.Text);
            Assert.Equal(Loc.Get("fr8_wizard_title"), wizard.Title);   // the wizard opens in the loaded language
        }
        finally
        {
            FirstRunWizard.SystemUiCulture = culture;
            wizard?.Close();
            MainShellWindow.SetApplicationLanguage("en");
            shell?.RequestExit(); Dispatcher.UIThread.RunJobs();
            service.SaveImmediate(); CoreSettings.ServiceProvider = old;
        }
        return Task.CompletedTask;
    });
}
