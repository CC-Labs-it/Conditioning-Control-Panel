using System;
using Serilog;

namespace ConditioningControlPanel.Services.Chaos;

/// <summary>Run-scoped narrative hooks ported from WPF ChaosNarrativeHooks.cs:15-61 (origin/main).</summary>
public static class ChaosNarrativeHooks
{
    private static bool _active;
    private static bool _sawBareDeto;
    public static Func<bool>? IsScripting { get; set; }
    public static Action? OnResetNarrator { get; set; }

    public static void OnRunStarted() { _active = true; _sawBareDeto = false; }

    public static void OnRunEnded()
    {
        _active = false; _sawBareDeto = false;
        try { OnResetNarrator?.Invoke(); } catch (Exception ex) { Log.Debug("ChaosNarrativeHooks.OnRunEnded: {E}", ex.Message); }
    }

    public static void OnMoment(string trigger, ChaosNarrativeContext ctx)
    {
        if (!_active || ctx == null || CoreSettings.Current?.NarrativeModeEnabled != true || IsScripting?.Invoke() == true) return;
        ctx.Trigger = trigger; ChaosNarrativeDirector.Fire(ctx);
    }

    public static void OnHubMoment(string trigger, ChaosNarrativeContext ctx)
    {
        if (ctx == null) return;
        ctx.Trigger = trigger; ChaosNarrativeDirector.FireHub(ctx);
    }

    public static bool TryFirstBareDeto() { if (_sawBareDeto) return false; _sawBareDeto = true; return true; }
}
