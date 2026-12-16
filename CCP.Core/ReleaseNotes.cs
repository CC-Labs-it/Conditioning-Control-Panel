namespace ConditioningControlPanel
{
    /// <summary>Canonical release notes for every head. Update with Version.props at release.</summary>
    public static class ReleaseNotes
    {
        public const string Current =
            "v7.4.9 - The Naughty List\n" +
            "\n" +
            "this one is the big tidy-up after the tester rounds, with the Dressing Room growing a few new tricks on the side. the new things come first, and everything 7.4.7 and the 7.4.6 pre-release brought is recapped under them for anyone who skipped them.\n" +
            "\n" +
            "NEW IN 7.4.9\n" +
            "- CCP was rebuilt from the inside for this version, which makes it run smoother. your progress, settings and media stay where they are, and the websites you open inside CCP will ask you to sign in once more.\n" +
            "- Lockdown no longer freezes the app when a mandatory video ends, and if the app's windows ever stop answering for 15 seconds during a Lockdown, the Lockdown ends by itself and every effect and sound stops.\n" +
            "- the lock card stays on top while effects run instead of flashing, and the companion tube no longer flickers during a Deeper video.\n" +
            "- the Dressing Room saves whole outfits in slots, lets each mod keep its own 3D outfit, takes a photo of your look, frames the feet and filters to the items you own. any mod can now wear the 3D avatar in its tube, from the Customise window.\n" +
            "- every toy has its own timing setting, for the toy that always answers a little late.\n" +
            "- videos the companion opens show up in the Media Log, retired HypnoTube links are dropped from the companion's picks, and activating a prompt keeps your AI settings as you had them.\n" +
            "- pictures in the 3D games load through one shared picture sheet, which makes Terms & Conditioning, Racing Thoughts and Down the Rabbit Hole run smoother.\n" +
            "- on Linux, other apps get their volume back after CCP lowered them for a clip, and the 3D games open in their own window.\n" +
            "- a game window no longer closes by itself when Windows restarts the graphics process in the background, so Terms & Conditioning, the Back Room and the other games stay open.\n" +
            "- the Dressing Room fills its frame after the window is maximised, and maximising a Deeper video on three or more monitors no longer switches a monitor off.\n" +
            "- in chess, a dragged piece lands on the square under the cursor.\n" +
            "- Settings now says to run a game in borderless windowed mode when the effects do not show over the game.\n" +
            "- a lock card stays readable on top of the bouncing text, pink filter, spiral and bubbles on every monitor, and covers the whole screen on a second monitor with a different scale.\n" +
            "- in the Dressing Room, a saved outfit keeps the resting mood.\n" +
            "- the Dressing Room has Santa, Reindeer, Maid, Nurse and Bunny looks, made of twelve new pieces you can also mix with everything else.\n" +
            "- most clothes in the Dressing Room take a colour of your choice, and the skin tone now reaches her palms and the soles of her feet.\n" +
            "- you can turn the 3D avatar in the tube by dragging her sideways, and she reacts when you click her head, face, tummy or legs. to move a detached tube, drag the glass or the title.\n" +
            "- in the Dressing Room, her hands, stance, hair and heels sit better on the clothes, what she wears is listed in one column, and the tube fills with smoke while she changes.\n" +
            "- voice lines, mantra chants and the sounds in Deeper play to their last word on Windows.\n" +
            "- in the Deeper player, blink rules work in the first video opened after the app starts.\n" +
            "- when several sounds lower other apps at once, the other apps come back to their own volume when the last sound ends.\n" +
            "- the delete account warning says in capitals that there is no undo.\n" +
            "- a pile of smaller repairs from the tester rounds: the in-app browser after a maximise, EMI no longer covering the Clear button, snow on the Skill Tree icons, and the fog trail behind the bouncing words.\n" +
            "\n" +
            "FROM 7.4.7: VR IN YOUR HEADSET (PRIME)\n" +
            "- the panel has a new VR page. open app.cclabs.app/vr in the headset's browser and type the code the headset shows into the VR page on your PC to pair the two, and only ever type a code your own headset shows you, because that code signs the headset in to your account.\n" +
            "- once the headset is paired you can pick from the VR page on your PC or from inside the headset: Watch puts Drift or a catalogue session around you, and Play starts one of the 48 levels, each with its own picture in the list.\n" +
            "- when the headset plays a catalogue video, that video's HypnoTube page opens on your PC in plain view and muted while the headset plays the video, so keep the CCP app open while you are under.\n" +
            "- the headset and the PC need to share a Wi-Fi or a router, because sessions, levels and your own pictures play from the CCP app on your PC. Drift needs no video, so it works straight away.\n" +
            "- catalogue videos that have a VR version wear a VR tag, and the launcher, the Play page and Exclusives all have a door to the VR page.\n" +
            "- the panic key stops the headset too, and VR waits while a Lockdown runs.\n" +
            "\n" +
            "ALSO FROM 7.4.7\n" +
            "- twelve new picture niches from Scrolller show up in every picture picker: Men, Femboy, Trans, Chastity, Femdom, Feet, Bondage & Fetish, MILF, Curvy, Lingerie, Big Tits and Lesbian. BBC now pulls from more places than before.\n" +
            "- Terms & Conditioning has a Niches row in its Options, where you can keep the theme's own pictures, add up to three of CCP's niches beside them, or untick Keep to see only the niches you picked.\n" +
            "- the companion on the Bambi mod answers small talk again instead of handing you a video for every hello, and still names one when you ask for something to watch or hear.\n" +
            "- when the companion's AI cannot be reached, its comments on your screen pause for a couple of minutes and a little longer after each miss, and its simple lines fill the gap until the AI answers again.\n" +
            "\n" +
            "FROM 7.4.6\n" +
            "- the Whirlpool's spirals are drawn close to the size they fill on your screen instead of being blown up from a small picture, so a pool that has grown big stays crisp on a 1440p or 4K monitor. the work is shared over your PC's cores, and a slower PC quietly settles on a smaller size so the show keeps its pace.\n" +
            "- Neon Tube is back as a free pick on the Companion tab, under Midnight Glass: the original tube with its neon pipes and pink rim, for anyone who missed it. it is off until you switch it on, and only one glass is worn at a time.\n" +
            "- Mandatory Videos: \"Loop short videos\" and \"Fill the minimum with other videos\" now say they only work full screen, and they grey out while Floating is picked, because a floating video plays once.\n" +
            "- if the start-up video you chose has been moved or deleted, Settings now says it was not found and asks you to pick it again, and the Inbox gets one note with a door to that setting. a random video still plays so the start is never empty.";
    }
}
