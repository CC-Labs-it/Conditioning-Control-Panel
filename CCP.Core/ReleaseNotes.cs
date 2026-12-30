namespace ConditioningControlPanel
{
    /// <summary>Canonical release notes for every head. Update with Version.props at release.</summary>
    public static class ReleaseNotes
    {
        public const string Current =
            "v7.5.4 - Profile Studio\n" +
            "\n" +
            "- A dialog or a game window no longer opens behind a panel that is pinned on top.\n" +
            "- HypnoTube videos in the browser follow your video volume, also right after the next one starts.\n" +
            "- Strokes and vibration follow the video in the browser more closely, the audio sync sliders work on the video that is playing, and the toy rests when the video is silent.\n" +
            "- The Handy moves with triggers and browser videos when it is connected through Intiface.\n" +
            "- Voice lines start on the audio output you picked, without cutting off their first moment.\n" +
            "- Full screen in the browser stays on the monitor you chose for videos.\n" +
            "- If your microphone drops out, the wake word and the spoken stop come back by themselves once it is there again.\n" +
            "- A network that is down or asks for a wifi login no longer signs you out or ends your membership early, and signing out sends your last progress first.\n" +
            "- A dare can be answered again after a panic, and the Poke, Invite and Watch choices scroll into view.\n" +
            "- Midnight Glass is back in the Prize Counter.\n" +
            "- A quest reroll gives you a different kind of quest.\n" +
            "- The webcam asks you to pick a picture less often.\n" +
            "- When someone else takes over your remote session, you get a notice.\n" +
            "- Pass codes say so when you need to sign in first.\n" +
            "- Your companion stays in place when Brain Drain is on, instead of blinking through the blur.\n" +
            "- Down the Rabbit Hole keeps its options and saved looks when you change the Motion setting.\n" +
            "- Presets, Sessions and Takeaway open and close from their own header, and Sessions gets most of the page.\n" +
            "- The Sessions button on the Play page is gone. Graded Intake, For You and Lockdown are still on that page.\n" +
            "- Linux: your own track in Racing Thoughts, the waveform in the Deeper editor and toys that follow a video's sound work again.\n" +
            "- Linux: menus and hover boxes keep working while a game is open, toys stop when CCP closes or the PC goes to sleep, and the microphone is found again after a slow start.\n" +
            "\n" +
            "v7.5.3 - Profile Studio\n" +
            "\n" +
            "- Terms & Conditioning, Racing Thoughts, the Back Room, Breakout, chess and the Goon Game get their Scrolller pictures when you choose them inside the game, also when your Library is set to your own files only.\n" +
            "- When Terms & Conditioning has no online picture to show, its picture frames say why.\n" +
            "- A tutorial that asks you to pick a session lets you pick one. The tutorial panel leaves Home once every tutorial is done, and Settings brings it back.\n" +
            "- V2 settings and switches stay as they are while a session runs.\n" +
            "- The next HypnoTube video in the browser starts when its haptics do.\n" +
            "- Draggable flash pictures stay under the Pink Filter instead of flickering above it.\n" +
            "- Themed Awareness presets stay in your list when you turn them off.\n" +
            "- A watch from a friend opens from the Inbox with friend notices switched off.\n" +
            "- Your own clips in Resources/sub_audio play under every mod, and the Drone mod has ten mantras.\n" +
            "- A Bubble Count round ends by itself if its answer card cannot open, and Escape does not end a round during a Lockdown.\n" +
            "- Right-click the Takeover, camera, microphone or radio pill at the top to switch it off.\n" +
            "- A bouncing word that the Whirlpool pushes against one wall earns XP for two hits a minute at most.\n" +
            "\n" +
            "v7.5.2 - Profile Studio\n" +
            "\n" +
            "- Try scenes, arrange your card and save looks in Profile Studio. When signed in, choose Share Profile on your profile to save a picture with or without your name.\n" +
            "- Home has a Things to explore strip with 30 short tutorials. EMI walks you along a map one chapter at a time and wins a new outfit at the end of each one. Every step is free, and you can skip a step, start with any of them or play it again.\n" +
            "- Every effect page in Studio has bigger text and controls, a preview that stays in view, and one big button that turns the effect on or off.\n" +
            "- The Library shows your own pictures and videos as a wall of folders, and the Catalogue opens inside CCP.\n" +
            "- The phrase manager sorts your phrases into categories, and each category has its own switch.\n" +
            "- The Companion page keeps your companion and the chat side by side, with Personality, Permissions, Links and AI on their own pages.\n" +
            "- Webcam calibration is now a set of bubbles that pop when you look at them and takes about 15 seconds. CCP remembers your eyes on this PC, which makes the gaze dot more precise, and it asks for your webcam consent once more because of that. Quick Recal is one bubble to follow.\n" +
            "- CCP needs less graphics memory when it stays open for a long time, and Home answers the mouse faster.\n" +
            "- Home has new neon icons that are easier to read and light up when their feature is on. Mods keep their own pictures unless you turn the neon icons on in Settings.\n" +
            "- The Tonight Board and Year One card fit on screens with larger Windows scaling, EMI is whole again at the top of the Year One card, and photos follow their camera orientation.\n" +
            "- Flash Images handles long GIFs and busy bursts more smoothly, and picture frames fade with the image.\n" +
            "- Device tests respect travel limits, and switching browser videos stops the previous haptic track.\n" +
            "- Webcam tracking keeps following you when you look at the bottom of the screen, and a mandatory video no longer drops its sound for a moment when it starts on a busy PC.\n" +
            "- With the panic key switched off, Escape no longer closes a strict video.\n" +
            "- Account changes and interrupted syncs have better protection against late replies.\n" +
            "- Linux keeps your chosen media folder and handles Brain Drain screen sharing and display placement more reliably. Sideways phone videos and uncompressed AVI files show their picture there, and media folders can be links to another place.\n" +
            "\n" +
            "v7.5.1 - Linux hotfix\n" +
            "\n" +
            "- Piece by Piece and the Back Room can lower their 3D resolution when frames keep taking too long. the controls stay sharp.\n" +
            "- Bubble Pop gets Scrolller pictures ready sooner and can show a preview while a clip loads.\n" +
            "- on Linux the Dressing Room loads the first time you open it. that first visit can take a little longer, but opening the panel uses less memory.\n" +
            "- the 3D tube fits beside the panel on smaller Linux screens, leaving Settings and EMI in reach.\n" +
            "- snowfall eases up when the panel struggles to keep up, and Tools opens the Deeper editor again.\n" +
            "- you can turn off Brain Drain blur, and switching haptics off stops a running device test.\n" +
            "\n" +
            "v7.5.0 - The Naughty List\n" +
            "\n" +
            "this is the biggest change under the hood CCP has had, and your companion steps out of it in 3D. the new things come first, with 7.4.7 and 7.4.6 recapped under them.\n" +
            "\n" +
            "FIXED IN 7.5.0\n" +
            "- if CCP stops answering, opening CCP again now closes the stuck copy and starts a fresh one, instead of leaving two copies open.\n" +
            "- if CCP crashes or is closed in the middle of a remote session or a Lockdown, your own Strict Lock and panic key settings are back at the next start.\n" +
            "- the panic key, the stop button and the end of a Lockdown now finish every one of their steps, even when one step hits an error.\n" +
            "- a HypnoTube video sent as a leash task plays again, where the task window used to stay black and close after about 20 seconds.\n" +
            "- the avatar's Classic / 3D pill switches to the half you press.\n" +
            "\n" +
            "YOUR COMPANION IN 3D\n" +
            "- the companion in the tube is now a 3D avatar on the Bambi, Sissy and CCP Default mods. if you prefer the drawn one, click the 3D button on the tube to go back to Classic.\n" +
            "- click the coat hanger under the tube to open the Dressing Room, where you change clothes, hair, makeup and mood, and save whole outfits in slots.\n" +
            "- two looks and the basics are free, more pieces are in the Prize Counter for Sparkles, and there are Santa, Reindeer, Maid, Nurse and Bunny looks for the season.\n" +
            "- most clothes take a colour of your choice, and the full colour wheel is Prime.\n" +
            "- drag her sideways to turn her, and click her head, face, tummy or legs to see what she thinks of it. to move a detached tube, drag the glass or the title.\n" +
            "- other mods can use the 3D avatar too, from the Customise window.\n" +
            "\n" +
            "ALSO NEW IN 7.4.9\n" +
            "- CCP was rebuilt from the inside, which makes it run smoother. your progress, settings and media stay where they are, and the websites you open inside CCP will ask you to sign in once more.\n" +
            "- Lockdown no longer freezes the app when a mandatory video ends, and if CCP stops answering for 15 seconds during a Lockdown, the Lockdown ends by itself and every effect and sound stops.\n" +
            "- every toy has its own timing setting, for the toy that always answers a little late.\n" +
            "- Terms & Conditioning, Racing Thoughts and Down the Rabbit Hole load their pictures in a lighter way and run smoother.\n" +
            "- voice lines, mantra chants and the sounds in Deeper play to their last word.\n" +
            "- videos the companion opens show up in the Media Log, and activating a prompt keeps your AI settings as you had them.\n" +
            "- in chess, a dragged piece lands on the square under the cursor.\n" +
            "- a pile of smaller repairs to games, lock cards, Deeper and the in-app browser.\n" +
            "\n" +
            "FROM 7.4.7: VR IN YOUR HEADSET (PRIME, IN TESTING)\n" +
            "- VR is still in testing, and everyone on Prime (Tier 2) can already use it.\n" +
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
