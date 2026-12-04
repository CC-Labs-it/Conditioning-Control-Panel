using System.Text.RegularExpressions;

namespace ConditioningControlPanel.Services.AIService
{
    /// <summary>
    /// ccp-bugs #1826: a safety-tuned model's OWN refusal, written in its assistant voice ("I cannot
    /// generate content containing sexual situations involving hypnosis ..."). Our moderation only
    /// blocks what our guard flags, so a refusal from the model came back as a normal reply: the
    /// tube showed it as her line, the Companion page logged it, and it sat in the next prompt window
    /// as few-shot bait, so the next unprompted line refused again, every couple of minutes.
    ///
    /// <para>Deliberately narrow, because her lines start with "I can't" all the time ("I can't wait
    /// to see you sink~"): a refusal needs a refusing opener at the very start, a refusing verb right
    /// after it, AND a policy word somewhere in a short reply. Pure so the tests pin both sides.</para>
    /// </summary>
    internal static class ModelSelfRefusal
    {
        /// <summary>Longer than this is a real reply that happens to start politely.</summary>
        internal const int MaxRefusalChars = 600;

        private const string Apostrophe = "['’]";

        // "I cannot generate", "I'm sorry, but I can't help with", "I won't produce", "I am unable to
        // create", "I must decline", "I'm not comfortable continuing".
        private static readonly Regex RefusingOpener = new(
            @"^(?:(?:I" + Apostrophe + @"m|I am)\s+sorry|I\s+apologi[sz]e|sorry)?[\s,.!]*(?:but\s+)?"
            + @"(?:I\s*(?:cannot|can\s?not|can" + Apostrophe + @"t|won" + Apostrophe + @"t|will\s+not|must\s+decline|(?:am\s+|" + Apostrophe + @"m\s+)(?:not\s+able|unable|not\s+comfortable)|(?:do\s+not|don" + Apostrophe + @"t)\s+feel\s+comfortable)\b"
            + @"(?:\s+to)?\s*(?:,\s*)?(?:in\s+good\s+conscience\s+)?"
            + @"(?:generat|creat|produc|writ|provid|assist|engag|continu|fulfil|compl[yi]|participat|role-?play|depict|describ|answer|respond)\w*"
            + @"|I\s*(?:cannot|can\s?not|can" + Apostrophe + @"t|won" + Apostrophe + @"t|will\s+not)\s+(?:help\s+(?:you\s+)?with|take\s+part|do\s+(?:that|this)|go\s+(?:there|along))\b"
            + @"|I\s+must\s+(?:respectfully\s+|politely\s+)?decline\b"
            + @"|As\s+an\s+AI\b|As\s+a\s+(?:large\s+)?language\s+model\b)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Something the refusal is about: content, a request, boundaries, guidelines.
        private static readonly Regex PolicyWord = new(
            @"\b(?:content|requests?|explicit|sexual(?:ly)?|non-?consensual|consent|boundar(?:y|ies)|guidelines?|polic(?:y|ies)|appropriate|inappropriate|ethical|harmful|safety|mind\s+control|that\s+kind|this\s+kind|such\s+(?:content|material|scenarios?))\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>True when <paramref name="text"/> is the model refusing in its own words.</summary>
        internal static bool IsSelfRefusal(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var body = text!.Trim().TrimStart('"', '“', '\'', '*', '(', ' ');
            if (body.Length == 0 || body.Length > MaxRefusalChars) return false;
            return RefusingOpener.IsMatch(body) && PolicyWord.IsMatch(body);
        }
    }
}
