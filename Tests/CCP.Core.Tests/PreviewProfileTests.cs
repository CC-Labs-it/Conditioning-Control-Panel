using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ConditioningControlPanel;
using Xunit;

namespace CCP.Core.Tests;

// The Windows preview beside WPF (owner, 2026-11-26): own data folder, WPF profile copied once on first start.
public class PreviewProfileTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "ccp-preview-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    string Write(string relative, string text = "x")
    {
        var path = Path.Combine(_root, relative.Replace('\\', Path.DirectorySeparatorChar));   // Core.Tests also runs on Linux
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void OnlyTheMarkerBesideANonWpfExeMeansPreview()
    {
        var dir = Path.Combine(_root, "app");
        Directory.CreateDirectory(dir);
        Assert.False(PreviewProfile.Detect(dir, Path.Combine(dir, "CCP.Avalonia.exe")));
        Write(Path.Combine("app", PreviewProfile.MarkerFile), "[preview]\nbuild=7.4.5.1207\n");
        Assert.True(PreviewProfile.Detect(dir, Path.Combine(dir, "CCP.Avalonia.exe")));
        Assert.False(PreviewProfile.Detect(dir, Path.Combine(dir, "ConditioningControlPanel.exe")));
        Assert.False(PreviewProfile.Detect(dir, Path.Combine(dir, "conditioningcontrolpanel.EXE")));
        Assert.False(PreviewProfile.Detect(null, null));
        // This test host has no marker: every head keeps WPF's folder.
        Assert.False(PreviewProfile.IsActive);
        Assert.Equal(CorePaths.WpfUserData, CorePaths.UserDataFor(null));
        Assert.Equal(CorePaths.RoamingData, CorePaths.LegacyRoamingData);
        if (CorePaths.UserData != CorePaths.WpfUserData)
            Assert.NotEqual(CorePaths.WpfRoamingData, CorePaths.LegacyRoamingData);
    }

    [Fact]
    public void FirstStartCopiesTheWpfProfileAndLeavesItUntouched()
    {
        var local = Path.Combine(_root, "wpf-local");
        var roaming = Path.Combine(_root, "wpf-roaming");
        var preview = Path.Combine(_root, "preview");
        Write(@"wpf-local\settings.json", "{\"a\":1}");
        Write(@"wpf-local\auth_token.dat", "token");
        Write(@"wpf-local\content\pack.bin", "pack");
        Write(@"wpf-local\assets\images\one.png", "png");
        Write(@"wpf-local\assets\.temp\scratch.bin");
        Write(@"wpf-local\browser_data\Default\Cookies");
        Write(@"wpf-local\browser_data_video\Default\Cache");
        Write(@"wpf-local\logs\app.log");
        Write(@"wpf-local\something.lock");
        Write(@"wpf-roaming\achievements.json", "{\"b\":2}");
        Write(@"wpf-roaming\CustomPresets\mine.json", "preset");
        var before = Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .Select(f => (f, File.ReadAllText(f), File.GetLastWriteTimeUtc(f))).ToArray();

        Assert.True(PreviewProfile.Seed(local, roaming, preview));

        Assert.Equal("{\"a\":1}", File.ReadAllText(Path.Combine(preview, "settings.json")));
        Assert.True(File.Exists(Path.Combine(preview, "auth_token.dat")));
        Assert.True(File.Exists(Path.Combine(preview, "content", "pack.bin")));
        Assert.True(File.Exists(Path.Combine(preview, "assets", "images", "one.png")));
        Assert.Equal("{\"b\":2}", File.ReadAllText(Path.Combine(preview, "roaming", "ConditioningControlPanel", "achievements.json")));
        Assert.True(File.Exists(Path.Combine(preview, "roaming", "ConditioningControlPanel", "CustomPresets", "mine.json")));
        Assert.True(File.Exists(Path.Combine(preview, PreviewProfile.SeedReportFile)));
        Assert.False(Directory.Exists(Path.Combine(preview, "browser_data")));
        Assert.False(Directory.Exists(Path.Combine(preview, "browser_data_video")));
        Assert.False(Directory.Exists(Path.Combine(preview, "logs")));
        Assert.False(Directory.Exists(Path.Combine(preview, "assets", ".temp")));
        Assert.False(File.Exists(Path.Combine(preview, "something.lock")));
        Assert.Empty(Directory.GetDirectories(_root, "preview.seeding-*"));

        // The source is read only: every WPF file is still there, unchanged.
        foreach (var (file, text, time) in before)
        {
            Assert.Equal(text, File.ReadAllText(file));
            Assert.Equal(time, File.GetLastWriteTimeUtc(file));
        }
    }

    [Fact]
    public void LaterStartsAndFreshMachinesCopyNothing()
    {
        var local = Path.Combine(_root, "wpf-local");
        var roaming = Path.Combine(_root, "wpf-roaming");
        var preview = Path.Combine(_root, "preview");
        Assert.False(PreviewProfile.Seed(local, roaming, preview));   // no WPF profile on this PC
        Assert.False(Directory.Exists(preview));

        Write(@"wpf-local\settings.json", "old");
        Write(@"preview\settings.json", "preview's own");
        Assert.False(PreviewProfile.Seed(local, roaming, preview));   // preview already has its folder
        Assert.Equal("preview's own", File.ReadAllText(Path.Combine(preview, "settings.json")));
    }
}

// installer-preview.iss installs the Avalonia head beside WPF: nothing in it may name the WPF install.
public class InstallerPreviewContractTests
{
    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "installer-preview.iss"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
    static string Read(string path) => File.ReadAllText(Path.Combine(RepoRoot(), path));
    static string Define(string s, string name) => Regex.Match(s, "#define " + name + " \"([^\"]+)\"").Groups[1].Value;
    static string Directive(string s, string name) => Regex.Match(s, "(?m)^" + name + "=(.+)$").Groups[1].Value.Trim();
    static string Expand(string s, string text) => Regex.Replace(text, @"\{#(\w+)\}", m => Define(s, m.Groups[1].Value));

    [Fact]
    public void ThePreviewHasItsOwnIdentity()
    {
        var pv = Read("installer-preview.iss");
        var wpf = Read("installer.iss");
        Assert.NotEqual(Directive(wpf, "AppId"), Directive(pv, "AppId"));
        Assert.Matches(@"^\{\{[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}\}$", Directive(pv, "AppId"));
        Assert.Equal("Conditioning Control Panel Preview", Define(pv, "MyAppName"));
        Assert.Equal(@"{autopf}\Conditioning Control Panel Preview", Expand(pv, Directive(pv, "DefaultDirName")));
        Assert.Equal("Conditioning Control Panel Preview", Expand(pv, Directive(pv, "UninstallDisplayName")));
        var version = XDocument.Parse(Read("Version.props")).Descendants("Version").Single().Value;
        Assert.Equal(version, Define(pv, "MyAppVersion"));
        var build = XDocument.Parse(Read("Version.props")).Descendants("CcpBuild").Single().Value;
        Assert.Equal($"{version}.{build}", Expand(pv, Directive(pv, "AppVersion")));
        var setup = Expand(pv, Directive(pv, "OutputBaseFilename"));
        Assert.Equal($"ConditioningControlPanel-Preview-{version}-{build}-Setup", setup);
        Assert.NotEqual(Expand(wpf, Directive(wpf, "OutputBaseFilename")), setup);
        Assert.Equal("CCP.Avalonia.exe", Define(pv, "MyAppExeName"));
        Assert.DoesNotContain("DestName:", pv);

        var single = Read("CCP.Avalonia/Platform/SingleInstance.cs");
        var mutex = Regex.Match(single, "const string MutexName = \"([^\"]+)\"").Groups[1].Value;
        var suffix = Regex.Match(single, "const string PreviewSuffix = \"([^\"]+)\"").Groups[1].Value;
        Assert.Equal(mutex + suffix, Expand(pv, Directive(pv, "AppMutex")));
        Assert.NotEqual(mutex, Expand(pv, Directive(pv, "AppMutex")));

        Assert.Equal(PreviewProfile.MarkerFile, Define(pv, "PreviewMarker"));
        Assert.Contains("Filename: \"{app}\\{#PreviewMarker}\"", pv);
        Assert.Equal(PreviewProfile.FolderName, Define(pv, "PreviewDataFolder"));
        Assert.Contains("#ifdef SignRelease\nSignTool=ccpsign\nSignedUninstaller=yes\n#endif", pv.Replace("\r\n", "\n"));
    }

    [Fact]
    public void ThePreviewNeverTouchesTheWpfInstall()
    {
        var pv = Read("installer-preview.iss");
        var own = Regex.Replace(pv, @"(?m)^\s*;.*$", "");   // comments may name WPF things
        // No WPF ProgIDs, file associations, WPF registry key, WPF data folder or WPF code fragments that act on them.
        Assert.DoesNotContain("CCPanel.", own);
        Assert.DoesNotContain("fileassoc", own);
        Assert.DoesNotContain(@"Software\CodeBambi\Conditioning Control Panel""", own);
        Assert.DoesNotContain(@"{localappdata}\ConditioningControlPanel'", own);
        Assert.DoesNotContain(@"{localappdata}\ConditioningControlPanel\", own);
        foreach (var fragment in new[] { "code-2", "code-3", "code-4", "code-5", "code-6" })
            Assert.DoesNotContain($"installer-avalonia-{fragment}.iss", own);
        Assert.DoesNotContain("[InstallDelete]", own);
        Assert.DoesNotContain("taskkill", own);
        // WPF's exe is named only to refuse its folder.
        Assert.Equal("ConditioningControlPanel.exe", Define(pv, "WpfExeName"));
        Assert.Equal(1, Regex.Matches(own, @"\{#WpfExeName\}").Count);
        Assert.Contains("FileExists(ExpandConstant('{app}\\{#WpfExeName}'))", own);
        Assert.Contains("RestartApplications=no", own);
    }

    // The replacing Setup keeps the Preview profile as a local backup.
    [Fact]
    public void TheReplacingSetupRemovesThePreviewAndOnlyThePreview()
    {
        var pv = Read("installer-preview.iss");
        var code = Read("installer-avalonia.iss");
        int start = code.IndexOf("procedure RemovePreviewInstall();", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var body = code.Substring(start, code.IndexOf("// Remove file associations when the task is not selected", start, StringComparison.Ordinal) - start);
        // The same install the Preview script makes: its AppId and its data folder.
        Assert.Contains(Directive(pv, "AppId").Substring(1) + "_is1", body);
        Assert.Contains(@"{localappdata}\" + Define(pv, "PreviewDataFolder") + "'", body);
        Assert.Contains("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", body);
        Assert.DoesNotContain("DelTree(", body);
        Assert.Contains("RenameFile(PreviewData, BackupPath)", body);
        Assert.Contains("GetDateTimeString('yyyymmdd-hhnnss'", body);
        Assert.Contains("while DirExists(BackupPath) or FileExists(BackupPath)", body);
        Assert.DoesNotContain(@"\ConditioningControlPanel'", body);
        Assert.DoesNotContain("MsgBox", body);
        // It runs in the post-install step of the same Setup.
        Assert.Contains("    RemovePreviewInstall();", code.Substring(start + body.Length));
    }
}
