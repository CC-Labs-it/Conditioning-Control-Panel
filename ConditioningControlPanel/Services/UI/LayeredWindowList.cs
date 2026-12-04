using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace ConditioningControlPanel.Services;

/// <summary>
/// ccp-bugs #1823: the hang report names this process's visible top-level LAYERED windows. The
/// reported wedge is the UI thread waiting on the render thread inside
/// <c>HwndSource.Resize -> HwndTarget.OnResize -> MediaContext.CompleteRender</c>, and a layered
/// window being resized is the usual suspect, so the report says which ones were up.
///
/// <para>Runs on the watchdog thread while the UI thread is wedged, so it calls only APIs that
/// never send a window message: EnumWindows, GetWindowThreadProcessId, IsWindowVisible,
/// GetWindowLongPtr, GetClassName, GetWindowRect and InternalGetWindowText (GetWindowText would
/// send WM_GETTEXT to our own windows and block on the very thread that is stuck).</para>
/// </summary>
internal static class LayeredWindowList
{
    internal readonly record struct Row(string ClassName, int Width, int Height, string Title);

    /// <summary>At most this many rows go in a report (a bubble storm can hold hundreds).</summary>
    internal const int MaxRows = 40;
    internal const int MaxTitleChars = 80;

    /// <summary>Pure: the report block for these rows.</summary>
    internal static string Format(IReadOnlyList<Row> rows)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(256);
        sb.Append("layered windows (visible, top-level, this process): ")
          .Append(rows.Count.ToString(inv)).AppendLine();
        if (rows.Count == 0)
        {
            sb.AppendLine("  (none)");
            return sb.ToString();
        }
        int shown = Math.Min(rows.Count, MaxRows);
        for (int i = 0; i < shown; i++)
        {
            var r = rows[i];
            sb.Append("  ").Append(string.IsNullOrEmpty(r.ClassName) ? "(no class)" : Clean(r.ClassName))
              .Append("  ").Append(r.Width.ToString(inv)).Append('x').Append(r.Height.ToString(inv))
              .Append("  \"").Append(Clean(r.Title)).Append('"').AppendLine();
        }
        if (rows.Count > shown)
            sb.Append("  ... and ").Append((rows.Count - shown).ToString(inv)).AppendLine(" more");
        return sb.ToString();
    }

    /// <summary>One line, no control characters, capped.</summary>
    internal static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(Math.Min(text.Length, MaxTitleChars + 3));
        foreach (var c in text)
        {
            if (sb.Length >= MaxTitleChars) { sb.Append("..."); break; }
            sb.Append(char.IsControl(c) ? ' ' : c == '"' ? '\'' : c);
        }
        return sb.ToString();
    }

    /// <summary>The visible top-level layered windows of this process, in z-order. Sends no
    /// window message (see the class remarks).</summary>
    internal static List<Row> Capture()
    {
        var rows = new List<Row>();
        uint pid = (uint)Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            try
            {
                GetWindowThreadProcessId(hwnd, out var owner);
                if (owner != pid || !IsWindowVisible(hwnd)) return true;
                long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
                if ((ex & WS_EX_LAYERED) == 0) return true;

                var cls = new StringBuilder(256);
                GetClassName(hwnd, cls, cls.Capacity);
                int w = 0, h = 0;
                if (GetWindowRect(hwnd, out var rc)) { w = rc.Right - rc.Left; h = rc.Bottom - rc.Top; }
                var title = new StringBuilder(256);
                InternalGetWindowText(hwnd, title, title.Capacity);
                rows.Add(new Row(cls.ToString(), w, h, title.ToString()));
            }
            catch { /* one odd window must not cost the report the rest */ }
            return true;
        }, IntPtr.Zero);
        return rows;
    }

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_LAYERED = 0x00080000;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int InternalGetWindowText(IntPtr hWnd, StringBuilder pString, int cchMaxCount);
}
