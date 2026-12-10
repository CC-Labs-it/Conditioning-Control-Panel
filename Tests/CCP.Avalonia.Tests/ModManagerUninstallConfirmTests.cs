using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>audit-c23 item 4: the Mod Manager's uninstall question is WPF's MessageBoxButton.YesNo with
/// MessageBoxImage.Warning (ModManagerDialog.xaml.cs:744-748); No keeps the mod on disk.</summary>
public sealed class ModManagerUninstallConfirmTests
{
    [Fact]
    public Task UninstallAsksYesNoWithAWarningAndNoKeepsTheMod() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (AvApp.Mods == null) AvApp.StartMods();
        var folder = Path.Combine(CorePaths.UserData, "uninstall-confirm-mod");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "payload.txt"), "payload");
        var mod = new ModPackage(new ModManifest { Id = "custom-uninstall", Name = "Custom", Author = "Author", Version = "1.0" }, folder, false);
        var oldMods = CoreMods.InstalledModsProvider;
        var builtin = CoreMods.InstalledMods.Values.First(m => m.IsBuiltIn);
        CoreMods.InstalledModsProvider = () => new Dictionary<string, ModPackage> { [mod.Id] = mod, [builtin.Id] = builtin };
        var owner = new Window();
        owner.Show();
        var manager = new ModManagerDialog();
        _ = manager.ShowDialogSafe(owner);
        Dispatcher.UIThread.RunJobs();
        try
        {
            var list = manager.FindControl<ListBox>("ModList")!;
            list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(i => (string)i.Tag! == mod.Id);
            manager.FindControl<MenuItem>("BtnUninstall")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            var ask = Assert.Single(manager.OwnedWindows.OfType<MessageDialog>());
            Assert.Equal(Loc.Get("title_confirm_uninstall"), ask.Title);
            Assert.Equal(MessageIcon.Warning, ask.Icon);
            var yes = ask.FindControl<Button>("BtnOk")!;
            var no = ask.FindControl<Button>("BtnCancel")!;
            Assert.Equal(Loc.Get("btn_yes"), (yes.Content as TextBlock)?.Text);
            Assert.Equal(Loc.Get("btn_no"), (no.Content as TextBlock)?.Text);
            Assert.True(Grid.GetColumn(yes) < Grid.GetColumn(no));
            Assert.True(no.IsDefault);   // row Y34-R: a deletion ask defaults to No here (WPF: Yes)
            Assert.True(no.IsCancel);
            Assert.False(yes.IsDefault);

            no.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
            Assert.True(Directory.Exists(folder));
            Assert.Contains(list.Items.OfType<ListBoxItem>(), i => (string)i.Tag! == mod.Id);
        }
        finally
        {
            manager.Close();
            owner.Close();
            CoreMods.InstalledModsProvider = oldMods;
            try { Directory.Delete(folder, true); } catch { }
        }
    });
}
