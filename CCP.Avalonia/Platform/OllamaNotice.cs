using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>One note for a user whose Local provider was Ollama: it points to the Local AI section.</summary>
internal static class OllamaNotice
{
    internal const string Key = "ollama-notice";
    internal static MessageDialog? Dialog { get; private set; }
    private static AppSettings? _notOwedAtStart;

    /// <summary>The first launch decides: whoever picks Local after it uses the new setup and never sees the note.
    /// Does not write settings on startup for non-Local profiles.</summary>
    internal static void Start(MainShellWindow shell)
    {
        if (Owed)
        {
            _notOwedAtStart = null;
            StartupLadder.EnqueueModal(Key, 30, () => ShowAsync(shell, shell.ShowLocalAi));
        }
        else
        {
            _notOwedAtStart = CoreSettings.Current;
        }
    }

    internal static bool Owed => CoreSettings.Current is { } s && !ReferenceEquals(s, _notOwedAtStart)
        && !s.SeenFeatureIntros.Contains(Key)
        && s.CompanionPrompt?.AiProvider == AiProviderType.Local;

    /// <summary>Records that Local was chosen in the new UI so future launches never show the old Ollama notice.</summary>
    internal static void MarkNotFormerOllama()
    {
        if (CoreSettings.Current is { } s && !s.SeenFeatureIntros.Contains(Key))
            s.SeenFeatureIntros.Add(Key);
    }

    private static void Spend()
    {
        if (CoreSettings.Current is not { } s || s.SeenFeatureIntros.Contains(Key)) return;
        s.SeenFeatureIntros.Add(Key);
        CoreSettings.Save();
    }

    internal static async Task ShowAsync(Window owner, Action openLocalAi)
    {
        // Never over a session, the engine, Lockdown or a panic's quiet; it stays owed for a later launch.
        if (!Owed || !CoreSettings.Current.HasAcceptedAgeVerification || CoreSession.IsSessionRunning || CoreEngine.IsRunning
            || MainShellWindow.LockdownActive || PanicAftermath.TriggersSilenced()) return;
        Spend();
        try
        {
            Dialog = new MessageDialog(Loc.Get("ollama_notice_title"), Loc.Get("ollama_notice_text"), showCancel: true,
                okText: Loc.Get("btn_lab_effects_setup_local"), cancelText: Loc.Get("btn_close"), icon: MessageIcon.Information);
            Dialog.FindControl<Button>("BtnCancel")!.IsCancel = true;
            if (await Dialog.ShowDialogSafe<bool?>(owner) == true) openLocalAi();
        }
        catch (Exception ex) { Log.Warning(ex, "The note about Ollama failed"); }
        finally { Dialog = null; }
    }
}
