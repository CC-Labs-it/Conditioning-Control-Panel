using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Hard rule 6: Lockdown shows its exit phrase. Before 2026-12-02 the running Lockdown page never
/// printed "let me out" or how to enter it (the box only appears after five quick clicks on the
/// timer), while the Dares consent cards promised "the exit phrase stays on screen". The page now
/// prints the phrase and the gesture on every running Lockdown, and these checks keep it there.
/// The same round dropped the Dares "the panic key still works" variants: every key is held while
/// any Lockdown runs, so the panic key never ends one.
/// </summary>
public class LockdownExitShownTests
{
    private const string Key = "lockdown_exit_how";

    [Fact]
    public void The_running_Lockdown_panel_prints_the_way_out()
    {
        var xaml = AppFile("Views", "Tabs", "LockdownTabView.xaml");
        var start = xaml.IndexOf("x:Name=\"LockdownActivePanel\"", StringComparison.Ordinal);
        Assert.True(start > 0, "LockdownActivePanel is gone from LockdownTabView.xaml");
        var panel = xaml.Substring(start);

        var m = Regex.Match(panel, "<TextBlock[^>]*x:Name=\"TxtLockdownExitHow\"[^>]*/>", RegexOptions.Singleline);
        Assert.True(m.Success, "the running Lockdown panel no longer carries TxtLockdownExitHow");
        var tag = m.Value;
        Assert.Contains("{loc:Str " + Key + "}", tag, StringComparison.Ordinal);
        Assert.Contains("poss:Possession.Exclude=\"True\"", tag, StringComparison.Ordinal);
        Assert.DoesNotContain("Visibility=", tag, StringComparison.Ordinal);
        Assert.DoesNotContain("Opacity=", tag, StringComparison.Ordinal);

        // It sits ahead of the Emergency Exit button, inside the same panel.
        Assert.True(m.Index < panel.IndexOf("x:Name=\"BtnEmergencyExit\"", StringComparison.Ordinal),
            "the way-out line must sit above the Emergency Exit button on the running panel");
    }

    [Fact]
    public void No_code_hides_the_way_out_line()
    {
        var root = Path.Combine(RepoRoot(), "ConditioningControlPanel");
        var offenders = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)
                     && !p.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .Where(p => Regex.IsMatch(File.ReadAllText(p), @"TxtLockdownExitHow\s*\.\s*(Visibility|Opacity|Text)\s*="))
            .ToList();
        Assert.True(offenders.Count == 0, "code changes the Lockdown way-out line: " + string.Join(", ", offenders));
    }

    [Fact]
    public void Possession_never_takes_the_way_out_line()
    {
        var src = AppFile("MainWindow", "MainWindow.Possession.cs");
        var m = Regex.Match(src, @"PossessionNeverNames\s*=\s*new\(StringComparer\.Ordinal\)\s*\{(?<body>[^}]*)\}");
        Assert.True(m.Success, "PossessionNeverNames initializer not found");
        Assert.Contains("\"TxtLockdownExitHow\"", m.Groups["body"].Value, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_language_names_the_phrase_the_box_accepts()
    {
        // The box compares against the English words in every language (LockdownExitRule), so the
        // line must carry them untranslated or it would teach a phrase that never opens anything.
        var dir = Path.Combine(RepoRoot(), "ConditioningControlPanel", "Localization", "Languages");
        var files = Directory.GetFiles(dir, "*.json");
        Assert.Equal(10, files.Length);
        foreach (var f in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            Assert.True(doc.RootElement.TryGetProperty(Key, out var v), $"{Path.GetFileName(f)} has no {Key}");
            var text = v.GetString() ?? "";
            Assert.Contains(LockdownExitRule.Phrase, text, StringComparison.Ordinal);
            Assert.DoesNotContain("—", text);
            Assert.DoesNotContain("–", text);
            Assert.DoesNotContain("!", text);
        }
    }

    [Fact]
    public void Dares_consent_never_promises_the_panic_key_ends_a_Lockdown()
    {
        var dir = Path.Combine(RepoRoot(), "ConditioningControlPanel", "Dialogs", "Dares");
        foreach (var f in Directory.GetFiles(dir, "*.cs"))
        {
            var src = File.ReadAllText(f);
            Assert.DoesNotContain("dares_offer_consent_panic", src, StringComparison.Ordinal);
            Assert.DoesNotContain("dares_ld_length_panic", src, StringComparison.Ordinal);
        }
        var en = Path.Combine(RepoRoot(), "ConditioningControlPanel", "Localization", "Languages", "en.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(en));
        Assert.False(doc.RootElement.TryGetProperty("dares_offer_consent_panic", out _));
        Assert.False(doc.RootElement.TryGetProperty("dares_ld_length_panic", out _));
    }

    private static string AppFile(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepoRoot(), "ConditioningControlPanel" }.Concat(parts).ToArray()));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Resources")))
            dir = dir.Parent;
        Assert.True(dir != null, "could not locate the repo root from " + AppContext.BaseDirectory);
        return dir!.FullName;
    }
}
