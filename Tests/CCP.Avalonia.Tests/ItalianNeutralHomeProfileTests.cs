using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Italian chrome is gender neutral (AGENTS.md copy voice, glossary D:/wt-italian/_it/BRIEF.md). The Home browser
/// profile notice said "sei stato disconnesso" (masculine) to the reader; it now names the closed session instead.</summary>
public sealed class ItalianNeutralHomeProfileTests
{
    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    [Fact]
    public void TheHomeProfileNoticeDoesNotGenderTheReader()
    {
        var path = Path.Combine(RepoRoot(), "CCP.Core", "Localization", "Languages", "it.json");
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "it.json carries no BOM");
        var text = (string?)JObject.Parse(File.ReadAllText(path))["msg_home_profile_signed_out"];
        Assert.False(string.IsNullOrWhiteSpace(text));
        // "sei stato/stata ..." addresses the reader with a gendered participle.
        Assert.DoesNotMatch(new Regex(@"\bsei\s+stat[oa]\b", RegexOptions.IgnoreCase), text!);
        Assert.Contains("è stata chiusa", text);
    }
}
