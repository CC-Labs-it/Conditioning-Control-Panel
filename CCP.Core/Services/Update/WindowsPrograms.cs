using System;
using System.IO;

namespace ConditioningControlPanel.Services;

// Windows launches never search the current directory. Unix desktop tools use the platform's PATH.
// The non-Windows values are only used to generate Windows scripts and exercise the opener through test seams.
internal static class WindowsPrograms
{
    internal static readonly string Windows = DirectoryFor(Environment.SpecialFolder.Windows, @"C:\Windows");
    internal static readonly string SystemDir = DirectoryFor(Environment.SpecialFolder.System, @"C:\Windows\System32");

    private static string DirectoryFor(Environment.SpecialFolder folder, string template)
    {
        if (!OperatingSystem.IsWindows()) return template;
        var path = Environment.GetFolderPath(folder);
        if (!Path.IsPathFullyQualified(path)) throw new IOException("Windows system directory unavailable");
        return path;
    }

    internal static string Cmd => SystemDir + @"\cmd.exe";
    internal static string Explorer => Windows + @"\explorer.exe";
    internal static string Rundll => SystemDir + @"\rundll32.exe";
    internal static string UrlHandler => SystemDir + @"\url.dll,FileProtocolHandler";
    internal static string Timeout => SystemDir + @"\timeout.exe";
    internal static string UseSystemDirectory => $"cd /d \"{SystemDir}\" || exit /b 1";
    internal static string WaitForPid(int pid) =>
        $"\"{SystemDir}\\tasklist.exe\" /FI \"PID eq {pid}\" /NH 2>nul | \"{SystemDir}\\find.exe\" \"{pid}\" >nul";
    internal static string Delay => $"\"{SystemDir}\\ping.exe\" 127.0.0.1 -n 2 >nul";
}
