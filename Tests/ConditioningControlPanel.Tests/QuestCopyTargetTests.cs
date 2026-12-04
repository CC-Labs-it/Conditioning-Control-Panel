using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1773: the June quest refresh raised Flash Monsoon from 500 to 600 images but kept
/// the old loc key, so the card read "View 500 flash images" over a bar counting to 600. A
/// built-in quest whose description has a loc key must name the same target in every language.
/// </summary>
public class QuestCopyTargetTests
{
    private static string LanguagesDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "ConditioningControlPanel", "Localization", "Languages");
            if (Directory.Exists(p)) return p;
        }
        throw new DirectoryNotFoundException("Localization/Languages not found");
    }

    [Fact]
    public void Every_localized_quest_description_names_the_quest_target()
    {
        var files = Directory.GetFiles(LanguagesDir(), "*.json");
        Assert.Equal(10, files.Length);

        var bad = (from file in files
                   let json = JObject.Parse(File.ReadAllText(file))
                   from def in QuestDefinition.DailyQuests.Concat(QuestDefinition.WeeklyQuests)
                   let desc = (string?)json[$"quest_{def.Id}_desc"]
                   where desc != null && !desc.Contains(def.TargetValue.ToString())
                   select $"{Path.GetFileName(file)} {def.Id}: target {def.TargetValue}, text '{desc}'").ToList();

        Assert.True(bad.Count == 0, string.Join(Environment.NewLine, bad));
    }

    [Fact]
    public void Flash_monsoon_counts_to_600_and_says_so()
    {
        var def = QuestDefinition.WeeklyQuests.Single(q => q.Id == "flash_monsoon_w");
        Assert.Equal(600, def.TargetValue);
        var en = JObject.Parse(File.ReadAllText(Path.Combine(LanguagesDir(), "en.json")));
        Assert.Equal("View 600 flash images", (string?)en["quest_flash_monsoon_w_desc"]);
    }
}
