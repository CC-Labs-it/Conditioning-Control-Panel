using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// First-run wizard "Choose a content folder", as WPF 7.4.5 (FirstRunWizard.xaml.cs:617-619,
/// 1198-1206, 511-520): the click queues the picker, the button says "The folder picker opens
/// right after this" and stays disabled (a language switch keeps saying it), and the shell's picker
/// opens once the wizard has closed; the folder it returns is applied like the shell's picker.
/// </summary>
public sealed class FirstRunFolderPickerTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/j7";

    [Fact]
    public Task WelcomeButtonQueuesThePickerUntilTheWizardCloses() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        ConditioningControlPanel.Localization.LocalizationManager.Instance.SetLanguage("en");
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;

        var provider = DispatchProxy.Create<IStorageProvider, PickerProxy>();
        var picker = (PickerProxy)(object)provider;
        var factory = new Factory(provider);
        FirstRunWizard? wizard = null;
        try
        {
            using var scope = BindStorageProvider(factory);
            wizard = new FirstRunWizard { Width = 1100 };
            wizard.Show();
            Dispatcher.UIThread.RunJobs();

            var button = wizard.FindControl<Button>("BtnPickFolder")!;
            var text = wizard.FindControl<TextBlock>("TxtPickFolder")!;
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("fr8_welcome_pick_folder"), text.Text);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            // Nothing opens over the wizard: the request is queued and the button says so.
            Assert.Equal(0, picker.Calls);
            Assert.True(wizard.PickAssetsFolderRequested);
            Assert.False(button.IsEnabled);
            var queued = ConditioningControlPanel.Localization.Loc.Get("fr8_welcome_pick_folder_queued");
            Assert.Equal("The folder picker opens right after this", queued);
            Assert.Equal(queued, text.Text);

            // A language repaint keeps the confirmation.
            typeof(FirstRunWizard).GetMethod("ApplyStaticText", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(wizard, null);
            Assert.Equal(queued, text.Text);

            if (Directory.Exists("C:/Projects"))
            {
                Directory.CreateDirectory(ProofDir);
                using var frame = wizard.CaptureRenderedFrame();
                frame?.Save(Path.Combine(ProofDir, "FirstRunWizard-folder-queued.png"));
            }
        }
        finally
        {
            wizard?.Close();
            CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheQueuedPickerOpensOnTheShellAfterTheWizard() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        var settingsPath = Path.Combine(CorePaths.UserData, "settings.json");
        var chosen = Path.Combine(TestUserDataProfile.Root, "my-assets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(chosen);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.Welcomed = true;
        CoreSettings.Current.HasAcceptedAgeVerification = true;
        CoreSettings.Current.FirstRunAssetsPromptShown = true;

        var provider = DispatchProxy.Create<IStorageProvider, PickerProxy>();
        var picker = (PickerProxy)(object)provider;
        picker.Result = NewFolder(new Uri(chosen));
        var factory = new Factory(provider);
        MainShellWindow? shell = null;
        try
        {
            using var scope = BindStorageProvider(factory);
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            // Not asked: the tail opens no picker.
            await FirstRunWizard.AfterAccepted(shell, pickFolder: false);
            Assert.Equal(0, picker.Calls);

            var tail = FirstRunWizard.AfterAccepted(shell, pickFolder: true);
            Assert.Equal(1, picker.Calls);
            Assert.Equal("Select a folder for your custom assets (images and videos)", picker.Title);
            Assert.Same(shell, factory.Owner);

            // The shell's follow-ups: settings written, images/ and videos/ made, then the
            // "folder set" dialog owned by the shell.
            await WaitFor(() => shell.OwnedWindows.OfType<MessageDialog>().Any(dialog =>
                dialog.IsVisible && dialog.Title == ConditioningControlPanel.Localization.Loc.Get("title_assets_folder_set")));
            Assert.Equal(chosen, CoreSettings.Current.CustomAssetsPath);
            Assert.True(Directory.Exists(Path.Combine(chosen, "images")));
            Assert.True(Directory.Exists(Path.Combine(chosen, "videos")));
            foreach (var w in shell.OwnedWindows.ToList()) w.Close();
            await WaitFor(() => tail.IsCompleted);
            await WaitFor(() => ReadShared(settingsPath).Contains(Path.GetFileName(chosen)));
        }
        finally
        {
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            ConditioningControlPanel.Avalonia.Platform.StartupLadder.ResetForTests();
            service.SaveImmediate(); CoreSettings.ServiceProvider = null;
        }
    });

    // Windows refuses an open that lands mid-publish (sharing violation) where Linux does not, and a
    // reader holding the file can fail the writer's replace, so open only when the write time moved
    // (metadata, no handle) and count a refused open as "not yet".
    private static DateTime _seen;
    private static string _last = "";
    private static string ReadShared(string path)
    {
        var stamp = File.GetLastWriteTimeUtc(path);   // a fixed sentinel while the file is absent
        if (stamp == _seen) return _last;
        try { _last = File.Exists(path) ? File.ReadAllText(path) : ""; _seen = stamp; }
        catch (IOException) { }
        return _last;
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.True(condition(), "timed out");
    }

    private static void EnsureAvalonia()
    {
        if (Application.Current is not null) return;
        global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
    }

    private sealed class Factory(IStorageProvider provider) : IStorageProviderFactory
    {
        internal TopLevel? Owner;
        public IStorageProvider CreateProvider(TopLevel topLevel) { Owner = topLevel; return provider; }
    }

    // Same locator binding as GeneralStartupVideoTests: Avalonia 12's net8 facade omits it.
    private static IDisposable BindStorageProvider(IStorageProviderFactory factory)
    {
        var locatorType = typeof(AvaloniaObject).Assembly.GetType("Avalonia.AvaloniaLocator")!;
        var locator = locatorType.GetProperty("CurrentMutable")!.GetValue(null)!;
        var scope = (IDisposable)locator.GetType().GetMethod("EnterScope")!.Invoke(locator, null)!;
        // EnterScope is static and swaps CurrentMutable: bind into the NEW scope, or the factory lands in
        // the root locator for good and every later window in this testhost gets the picker proxy.
        locator = locatorType.GetProperty("CurrentMutable")!.GetValue(null)!;
        var registration = locator.GetType().GetMethods()
            .Single(m => m.Name == "Bind" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0)
            .MakeGenericMethod(typeof(IStorageProviderFactory)).Invoke(locator, null)!;
        registration.GetType().GetMethods()
            .Single(m => m.Name == "ToConstant" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1)
            .MakeGenericMethod(factory.GetType()).Invoke(registration, new object[] { factory });
        return scope;
    }

    private static IStorageFolder NewFolder(Uri path)
    {
        var folder = DispatchProxy.Create<IStorageFolder, FolderProxy>();
        ((FolderProxy)(object)folder).PathValue = path;
        return folder;
    }

    // Avalonia's storage interfaces are NotClientImplementable; DispatchProxy feeds them anyway.
    private class PickerProxy : DispatchProxy
    {
        internal IStorageFolder? Result;
        internal int Calls;
        internal string? Title;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "get_CanPickFolder": return true;
                case "TryGetFolderFromPathAsync": return Task.FromResult<IStorageFolder?>(null);
                case "OpenFolderPickerAsync":
                    Calls++;
                    Title = ((FolderPickerOpenOptions)args![0]!).Title;
                    return Task.FromResult<IReadOnlyList<IStorageFolder>>(new[] { Result! });
                default: throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }

    private class FolderProxy : DispatchProxy
    {
        internal Uri PathValue = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_Name" => Path.GetFileName(PathValue.LocalPath),
            "get_Path" => PathValue,
            "get_CanBookmark" => false,
            "Dispose" => null,
            _ => throw new NotSupportedException(targetMethod?.Name),
        };
    }
}
