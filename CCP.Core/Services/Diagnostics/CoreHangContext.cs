using System;

namespace ConditioningControlPanel.Services.Diagnostics;

/// <summary>
/// Core's door to the head's hang context (the WPF head's <c>Services/UI/HangContext.cs</c>): which feature was
/// live when the UI thread stopped answering. Core's session runner marks the session here at the place WPF's
/// SessionEngine does (SessionEngine.cs:158 and :337). A head seeds <see cref="EnterHandler"/> and
/// <see cref="LeaveHandler"/> at startup; unseeded (the WPF head, which keeps its own SessionEngine, and tests)
/// nothing is recorded. Never throws: it rides on the session's start and stop paths.
/// </summary>
public static class CoreHangContext
{
    public static Action<string>? EnterHandler { get; set; }
    public static Action<string>? LeaveHandler { get; set; }

    public static void Enter(string feature)
    {
        try { EnterHandler?.Invoke(feature); } catch { }
    }

    public static void Leave(string feature)
    {
        try { LeaveHandler?.Invoke(feature); } catch { }
    }
}
