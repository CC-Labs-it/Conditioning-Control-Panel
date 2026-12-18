using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public class WindowsHelperSafetyTests
{
    [Fact]
    public async Task ClosingTheJobEndsItsChild()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /q")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        try
        {
            using (var job = WindowsHelperJob.Attach(child))
            {
                Assert.NotNull(job);
                Assert.False(child.HasExited);
            }
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    private static string Root([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));

    [Fact]
    public void NoBareWindowsProgramLaunches()
    {
        var launch = new Regex(@"(?:\b(?:new\s+ProcessStartInfo|Process\.Start|Try)\s*\(\s*|^\s*(?:psi\.)?FileName\s*=\s*)""([^""/\\]+)""", RegexOptions.Multiline);
        foreach (var project in new[] { "CCP.Core", "CCP.Avalonia" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), project), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Replace('\\', '/') is var path && (path.Contains("/obj/") || path.Contains("/bin/"))) continue;
            foreach (Match match in launch.Matches(File.ReadAllText(file)))
            {
                if (match.Value.StartsWith("Try(", StringComparison.Ordinal) && !file.EndsWith("ExternalOpener.cs", StringComparison.Ordinal)) continue;
                Assert.True(match.Groups[1].Value is "pactl" or "parec" or "pw-record" or "dbus-send" or "open",
                    file + " launches " + match.Groups[1].Value + " without a full path.");
            }
        }
    }
}
