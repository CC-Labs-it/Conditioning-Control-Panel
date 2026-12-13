using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Preview bug 22 (owner's call): the delete-account warning ends with "THERE IS NO UNDO" in capitals, in each
/// language's own words and in capitals wherever the script has them, and makes no legal or GDPR claim.</summary>
public class DeleteAccountWarningTests
{
    private static readonly string[] Caseless = { "ja", "ko", "zh-CN" };

    [Fact]
    public void TheWarningEndsInCapitalsAndClaimsNothingLegal()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Localization", "Languages");
        var files = Directory.GetFiles(directory, "*.json");
        Assert.Equal(10, files.Length);
        foreach (var file in files)
        {
            var code = Path.GetFileNameWithoutExtension(file);
            var body = JObject.Parse(File.ReadAllText(file)).Value<string>("set2_data_delete_account_body");
            Assert.False(string.IsNullOrWhiteSpace(body), code);
            Assert.DoesNotContain("GDPR", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("DSGVO", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("RGPD", body, StringComparison.OrdinalIgnoreCase);
            if (Caseless.Contains(code)) continue;
            var last = LastSentence(body!);
            Assert.True(last.Any(char.IsLetter) && last == last.ToUpperInvariant(), $"{code}: \"{last}\" is not in capitals");
            // Only the last sentence shouts: the rest of the warning stays in sentence case.
            Assert.NotEqual(body, body!.ToUpperInvariant());
        }
        var en = JObject.Parse(File.ReadAllText(Path.Combine(directory, "en.json"))).Value<string>("set2_data_delete_account_body");
        Assert.EndsWith("THERE IS NO UNDO.", en);
    }

    private static string LastSentence(string text)
    {
        var trimmed = text.TrimEnd('.', ' ');
        var cut = trimmed.LastIndexOf(". ", StringComparison.Ordinal);
        return cut < 0 ? trimmed : trimmed[(cut + 2)..];
    }
}
