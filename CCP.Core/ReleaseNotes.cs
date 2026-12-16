namespace ConditioningControlPanel
{
    /// <summary>Canonical release notes for every head. Update with Version.props at release.</summary>
    public static class ReleaseNotes
    {
        public const string Current =
            "v7.4.5 - The Naughty List\n" +
            "\n" +
            "a small hotfix for 7.4.4. the new fix comes first, and everything 7.4.4 and 7.4.3 brought is recapped under it for anyone who skipped them.\n" +
            "\n" +
            "NEW IN 7.4.5\n" +
            "- opening EMI's present no longer ends in a stuttering noise: the winter sounds had a fast audio line of their own that tripped over itself, and they now play like every other sound in the app.\n" +
            "\n" +
            "FROM 7.4.4\n" +
            "- the app stays smooth when a lot is on screen: bubbles on the classic renderer pop on the first click again, and the frame rate under a busy show went from about 22 to about 72 on our test PC.\n" +
            "- the winter dressing and the panel's logo and backdrop hold still while a session, the engine or a Lockdown runs, so the show gets the whole machine.\n" +
            "- a freeze in the app no longer holds up your mouse everywhere else.\n" +
            "- the Graded Intake no longer says the mic is busy when the wake word was just letting go of it.\n" +
            "- everything that listens to your voice works straight after install: the speech model comes with the installer now, so there is nothing to download and unpack by hand.\n" +
            "- floating videos cost less while they move.\n" +
            "- a running Lockdown now shows how to leave it, and the Dares cards stop saying the panic key ends one early.\n" +
            "- Terms & Conditioning 1.0.1: the map stopped pointing somewhere you can no longer go.\n" +
            "\n" +
            "FROM 7.4.3, IN CASE YOU MISSED IT\n" +
            "\n" +
            "EMI is keeping a list this year, and she checks it every day you open the panel. sit still, stare at the snow, pop what she hangs in front of you, and there is a present waiting each day until the year runs out.\n" +
            "\n" +
            "TERMS & CONDITIONING\n" +
            "- the game is 1.0 now, and the notepad on its main menu confesses what changed.\n" +
            "\n" +
            "BEING GOOD FOR EMI\n" +
            "- EMI, in a hat like the logo, wraps a gift every day of the season and leaves it in the title bar with Sparkles inside, one a day while signed in. some days she is more generous than others.\n" +
            "- a holiday card arrives once, carrying her thank-you for a year of doing as you were told.\n" +
            "\n" +
            "SNOW ON EVERYTHING\n" +
            "- winter runs until 6 January, then packs itself up. snow settles on the buttons and tiles of the panel and launcher while you stare, frost creeps in from the corners and lights hang along the top.\n" +
            "- a click knocks the snow off and frost wipes away where your pointer goes, so fidgeting shows.\n" +
            "- a Baubles bubble skin is free for everyone: pick it on the Bubbles page beside Soap.\n" +
            "- the Winter card in Settings switches the whole look, falling snow, heavier snow and winter sounds. falling snow holds still during a session or with Gentle visuals on.\n" +
            "\n" +
            "A RADIO TO KEEP YOU UNDER\n" +
            "- a radio lives in the title bar all year: the game's lo-fi stations, a Mix of them all and, for now, Winter Holidays with new Christmas songs.\n" +
            "- it starts on the station that fits your mod until you pick one, then remembers yours. it never starts itself, and pauses for a session and returns after.\n" +
            "- songs outside the installer download on first play and stay on your PC, and Offline Mode keeps to the ones you have.\n" +
            "- one mute button covers the radio and every winter sound, the launcher's speaker included.\n" +
            "\n" +
            "FIXES\n" +
            "- fullscreen web videos show on every content screen you picked again.\n" +
            "- Wallpaper Save goes to the wallpapers folder in your CCP assets, and Dynamic says why it has nothing to save.\n" +
            "- the in-app browser takes fullscreen, takeover and audio sync requests from the page itself only, never an ad or frame.\n" +
            "- toy audio sync listens only to Hypnotube and BambiCloud, over public https, up to 1.5 GB.\n" +
            "- EMI's desk bubble no longer buzzes under her greeting.\n" +
            "- the app is about 300 MB smaller, and an update clears about 240 MB of old files earlier installs left behind.\n" +
            "- the Mod Creator links to the full modding guide.";
    }
}
