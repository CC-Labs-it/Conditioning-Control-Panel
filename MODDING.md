# CCP Modding Guide

A mod (`.ccpmod`) is a content pack for the Conditioning Control Panel desktop app. It can give
the companion a new name, look, voice and AI personality, recolour the app, and replace
almost any picture, sound or line of text. You build it in the app's **Mod Creator**, export it as
one file, and anyone can install that file.

This guide covers:

1. [The checklist](#1-the-checklist)
2. [What a mod can contain](#2-what-a-mod-can-contain)
3. [The .ccpmod format](#3-the-ccpmod-format)
4. [Step by step: from empty to an exported .ccpmod](#4-step-by-step-from-empty-to-an-exported-ccpmod)
5. [Install and test your mod](#5-install-and-test-your-mod)
6. [Worked example: how CCP Default is set up](#6-worked-example-how-ccp-default-is-set-up)
7. [Art overrides (every picture slot)](#7-art-overrides)
8. [Animated avatars: emote sets and portraits](#8-animated-avatars)
9. [Sharing your mod to the catalogue](#9-sharing-your-mod-to-the-catalogue)
10. [Troubleshooting](#10-troubleshooting)

> **Sharing in one line:** mods are made and hosted by their creators. CC Labs does not host
> mod files. You upload your `.ccpmod` to MEGA; the community catalogue lists it with a link to
> *your* upload. If you take the file down, the download stops working.

---

## 1. The checklist

The only required fields are the mod's **name** and **author**. Everything else is optional:
anything you leave out falls back to the app's own content, so a mod can be as small as a colour
change.

**Minimum (a working mod)**
- [ ] Info: name, author, version (starts at `1.0.0`)
- [ ] Theme: at least an accent colour
- [ ] Identity: companion name and what the companion calls the user
- [ ] Export as `.ccpmod`, install it, switch to it

**A complete companion mod**
- [ ] Preview image (shown as the mod's thumbnail)
- [ ] Avatar: set 1, all **4 poses** (`avatar_pose1.png` to `avatar_pose4.png`)
- [ ] Optional: more avatar sets that unlock at higher levels, or an animated emote set / portraits
- [ ] At least one AI **personality** (who the companion is, how they talk)
- [ ] **Phrases** for the speech bubbles (greeting, idle, level up...)
- [ ] Pools: subliminal words, lock card phrases, bouncing text, trigger words
- [ ] Triggers and messages in your mod's wording
- [ ] Art: achievement badges, feature icons, skill icons, UI Art (all optional, slot by slot)
- [ ] Floating bubble art (`bubble.png`) and its size multiplier
- [ ] Audio: giggles, bubble pops, voice lines, barks, mantras (optional)
- [ ] Text replacements for any word the app still says in its own voice
- [ ] Description and tags, then export, install, and test every surface you changed

---

## 2. What a mod can contain

Each row is a section in the Mod Creator's left sidebar. "Package path" is where the file lands
inside the `.ccpmod` (all art and audio sit under `resources/`).

| Part | Mod Creator section | What goes in | Package path / manifest field | Format and size |
|------|--------------------|--------------|-------------------------------|-----------------|
| Name, author, version | Info | Required name and author; version, description, tags, minimum app version | `mod.json`: `name`, `author`, `version`, `description`, `tags`, `minAppVersion` | Text, see [limits](#limits-checked-on-install) |
| Preview | Info | Thumbnail for the mod list and catalogue | `resources/preview.<ext>`, `previewImage` | Any image; landscape reads best |
| Colours | Theme | Accent, light, dark, filter, background, panel, surface; optional fog / particle / glow / flash colours | `theme`, `fxPalette` | `#RRGGBB` only |
| Names and labels | Identity | Companion name, user term, mode name, Talk To / Takeover labels, affirmation, rank subject | `identity` | Text, up to 200 characters each |
| **Avatar** | Avatars | Sets 1-7 (Default, Level 20, 35, 50, 125, 150, 175), each **4 poses**; extra custom sets numbered 8 and up with your own unlock level | `resources/avatar_pose1.png`...`avatar_pose4.png` (set 1), `resources/avatar2_pose1.png`... (set N), `supportedAvatarSets`, `customAvatarSets` | PNG with transparency. The shipped poses are 540x960 (portrait); match that shape |
| **Animated avatar** | Animated Emotes, Portraits | GIF clips that replace one avatar set, or emotion-driven portraits | `resources/emotes/set<N>/`, `resources/sounds/companion_audio/avatar_manifest.json` | See [section 8](#8-animated-avatars) |
| **Personality** | Personalities | Up to 20 AI personalities; the first is the mod's default | `personalities` | Prompt fields up to 5000 characters each |
| **Achievement art** | Achievements | One badge per achievement in the Trophy Case | `resources/achievements/<file>.png` | Square PNG, 128x128 recommended |
| **Feature art** | Features | Icons for the feature tiles (Flash, Videos, Subliminals, Bubbles...) | `resources/features/<name>.png` | Square PNG, transparent background |
| **Skill art** | Skills | One icon per skill tree node | `resources/skills/<name>.png` | Square PNG |
| UI assets | UI Assets | Floating bubble, avatar tube (and alt), spiral overlay, logo | `resources/bubble.png`, `tube.png`, `tube2.png` (optional `tube_front.png`, `tube2_front.png`: the part drawn in front of the companion), `spiral.gif`, `logo.png` | PNG (the spiral is a GIF) |
| Bubble size | Advanced | Size multiplier for your `bubble.png` | `bubbleScale` | 0.5 to 1.5 (e.g. 0.85) |
| UI Art | UI Art | Nav rail doors, Play wall heroes, vault and dashboard tiles, session and intake cards, with a Frame tool per slot | `resources/nav/...`, `resources/features/...`, `artFraming` | See [section 7](#7-art-overrides) |
| Sounds | Audio | 8 giggles, 3 bubble pops, 3 lucky chimes | `resources/sounds/giggle1.wav`...`giggle8.wav`, `sounds/bubbles/Pop.wav`, `Pop2.wav`, `Pop3.wav`, `sounds/chime1.mp3`...`chime3.mp3` | Same format as the slot's file name |
| Voice lines | Audio | Short spoken lines; **the file name is the text shown** (`COMPLY.mp3` shows "COMPLY") | `resources/sounds/flashes_audio/` | mp3 / wav / ogg / flac. A mod's set **replaces** the default set |
| Barks | Barks | Spoken one-liners on app events (bubble pop, level up...), text only or text + mp3 | `resources/sounds/companion_audio/bark_rules.json` + mp3s | mp3 |
| Mantras | Mantras | Takeover "say it for me": prompt, phrase, response, optional clips | `resources/sounds/companion_audio/mantras.json` + clips | mp3 / wav; the prompt must contain the phrase word for word |
| Event audio | Event Audio | A clip that plays when the companion says an exact phrase | `resources/sounds/event_audio/<slug>.mp3` | mp3; the text must match the phrase exactly |
| Browser | Browser | Start page, site name, suggested video links | `browser` | **HTTPS only**, up to 100 links |
| Trigger words | Triggers, Pools & Triggers | Freeze / Reset / Release / Autonomy texts; subliminal pool, lock card phrases, bouncing text, custom trigger words | `triggers`, `subliminalPool`, `lockCardPhrases`, `bouncingTextPool`, `customTriggers` | Text, see limits |
| Messages | Messages | Attention check, bubble count, gaze, Pop Quiz praise and questions, marquee banner | `messages` | Text |
| Speech bubbles | Phrases | The companion's lines per situation (28 categories: Greeting, Idle, Gaming, LevelUp...) | `phrases` | Up to 500 lines per category, 500 characters each. `{0}` is replaced by the app or site name in Gaming, Browsing, Shopping, Social, Working, Media and Learning |
| Word swaps | Text Replacements | Find-and-replace pairs applied across the app's wording (also how you rename achievements, features and skills) | `textReplacements` | Up to 200 pairs |
| Skill tree labels, tube fit | Advanced | Tree title, subtitle, points label, tooltips; avatar offsets inside a custom tube | `enhancementOverrides`, `tubeLayout` | Text, numbers |

**Bubble skins:** a mod changes the floating bubble picture (`bubble.png`) and its size
(`bubbleScale`). The bubble skins you collect in the Back Room games are not part of a mod.

---

## 3. The .ccpmod format

A `.ccpmod` is a **ZIP file with a different extension**. At its root there is one `mod.json`
(the manifest) and an optional `resources/` folder:

```
my-mod.ccpmod
├── mod.json
└── resources/
    ├── preview.png
    ├── avatar_pose1.png ... avatar_pose4.png      (avatar set 1)
    ├── avatar2_pose1.png ... avatar2_pose4.png    (avatar set 2, optional)
    ├── bubble.png  tube.png  logo.png  spiral.gif
    ├── achievements/  features/  skills/  nav/  Cards/  intake/  exclusives/
    ├── emotes/set1/  (emotes.json, clip_timing.json, *.gif)
    └── sounds/
        ├── giggle1.wav ... chime1.mp3 ...
        ├── bubbles/Pop.wav ...
        ├── flashes_audio/        (voice lines)
        ├── event_audio/          (phrase clips)
        └── companion_audio/      (bark_rules.json, mantras.json, avatar_manifest.json + clips)
```

A minimal `mod.json` that installs:

```json
{
  "id": "velvet-room",
  "name": "Velvet Room",
  "version": "1.0.0",
  "author": "your name",
  "description": "A soft purple companion.",
  "theme": { "accentColor": "#9B59B6", "accentLightColor": "#C39BD3", "accentDarkColor": "#6C3483" },
  "identity": { "companionName": "Velvet", "userTerm": "pet" }
}
```

The Mod Creator writes this file for you; you never have to edit JSON by hand.

### Rules checked on install

- `id`, `name`, `version` and `author` must be present. The Mod Creator makes the `id` from the
  name: lowercase letters, digits and hyphens (`Velvet Room` becomes `velvet-room`).
- The `id` cannot start with `builtin-` or reuse a built-in mod's id.
- If `minAppVersion` is set (for example `7.4.0`), older apps refuse the mod with a message.
- Every colour must be `#RRGGBB`. Browser and video links must be `https://`.
- Installing a mod with the same `id` again **replaces** the installed copy (that is how updates work).

### Limits checked on install

| Field | Limit |
|-------|-------|
| Name / author | 100 characters (longer is refused) |
| Id | 50 characters |
| Description | 1000 characters (cut) |
| Tags | 20 tags, 50 characters each (the Mod Creator keeps the first 12) |
| Text replacements | 200 pairs, 200 characters to find, 500 to replace with |
| Phrases | 50 categories, 500 lines each, 500 characters per line |
| Subliminal pool / bouncing text | 500 lines, 500 characters each |
| Lock card phrases | 200, 500 characters each |
| Custom triggers | 50, 200 characters each |
| Personalities | 20, name 100 characters, each prompt field 5000 characters |
| Avatar sets | built-in sets 1-7; custom sets 8 or higher, up to 20, unlock level 1-9999 |
| Video links | 100, name 200 characters, link 500 characters |
| Pictures | the file type must match the slot (a `.png` slot takes a real PNG); the Mod Creator asks before accepting a file over 4 MB |
| Emote set folder | soft limit 50 MB per set |

---

## 4. Step by step: from empty to an exported .ccpmod

1. **Open the Mod Creator.** Open the Customise window (where you pick your mod) and press
   **Create New**. The **?** button in the Mod Creator's title bar starts a guided tour of the
   sections. If your active mod is one you installed yourself, the Mod Creator opens filled in
   with it; with a built-in mod active it opens empty.
2. **Optional head start.** To start from CCP Default's neutral text instead of a blank form,
   switch to CCP Default, press **Export current...** in the Customise window, then press
   **Load .ccpmod** in the Mod Creator and pick that file. You get CCP Default's colours,
   names, triggers, messages and pools to edit (no art).
3. **Info.** Type the name and author. Set the version to `1.0.0`. Add a description, a few tags
   and a preview image.
4. **Theme.** Pick the accent, light and dark colours. Leave the Ambient FX rows alone unless
   you want the fog and particles a different colour from the buttons.
5. **Identity.** Companion name, what they call the user, the mode name shown in the title bar,
   and the two button labels.
6. **Avatars.** Drop your 4 poses on Set 1 (Pose 1 to Pose 4). Untick the sets you have no art
   for, or fill them too: they swap in as the user levels up. **+ Add Custom Avatar Set** adds a
   set with your own label and unlock level.
7. **Personalities.** Add one, give it a name and write the **Personality** prompt: who the
   companion is, their voice, how they address the user. The other prompt fields (Explicit
   Reaction, Slut Mode Personality, Knowledge Base, Context Reactions, Output Rules) are optional;
   empty ones use the app's defaults. The first personality in the list is the default.
8. **Phrases, Pools, Triggers, Messages.** Open each phrase category and add lines. Fill the
   subliminal words, lock card phrases, bouncing text and trigger words in Pools & Triggers.
9. **Art.** Fill only the slots you want to change in Achievements, Features, Skills, UI Assets
   and UI Art. Each empty slot shows the picture it would replace, dimmed. In UI Art, use
   **Frame** to choose which part of a wide picture each card shows.
10. **Audio.** Replace giggles and pops, add voice lines (name each file as the text it should
    show), and add barks, mantras or event audio if you have recordings.
11. **Text Replacements.** Add a pair for every word the app still says in its own voice
    (for example `Subject` to `pet`).
12. **Export.** Press **Export as .ccpmod** and save the file. The Mod Creator also keeps a draft
    on your PC while you work and offers to restore it next time, so closing the window does
    not lose your edits.

To edit a mod later, press **Load .ccpmod**, change what you need, raise the version
(`1.0.0` to `1.0.1`) and export again.

---

## 5. Install and test your mod

**Install.** Drag the `.ccpmod` onto the main window and confirm, or press
**Install from file...** in the Customise window. Then select it and press **Use this mod**.

Installed mods live in `%LOCALAPPDATA%\ConditioningControlPanel\mods\<mod-id>\`, unpacked, one
folder per mod. Built-in mods live in `...\builtin_mods\` and are managed by the app.

**Test.** Go through each surface you changed:

- [ ] The colours across Home, Play and Settings; text is readable on your background colour
- [ ] The avatar tube: all 4 poses, and a later set if you added one
- [ ] Talk to the companion: the personality and name are yours
- [ ] Start a short session: flashes, subliminals, bubbles, lock cards and trigger texts
- [ ] Trophy Case, feature tiles and the skill tree, if you replaced their art
- [ ] Voice lines, barks and sounds play
- [ ] In the Customise window your mod's details show a line like
      `Overrides: 19 files (features 12, nav 7)`: a folder you filled that is missing there did
      not make it into the package

Install the same `id` again after a fix: it replaces the installed copy.

---

## 6. Worked example: how CCP Default is set up

CCP Default is the neutral base that every mod falls back to. It is built into the app (its
manifest lives in the app's code, `Models/BuiltInMods.cs`) rather than shipped as a `.ccpmod`,
but its fields are the same ones your mod sets. This is how it fills them:

| Field | CCP Default's value |
|-------|---------------------|
| `id` / `name` / `author` / `version` | `builtin-ccp-default` / CCP Default / CC Labs / 1.0.0 |
| `theme` | accent `#E84393`, light `#FF6FB5`, dark `#B83078`, background `#08080C`, panel `#11111A`, surface `#0C0C13` (no filter colour, so it follows the accent) |
| `identity` | companionName "Companion", userTerm "Subject", modeDisplayName "CCP Default", talkToLabel "Talk to Companion", takeoverLabel "Takeover", affirmation "Subject" |
| `subliminalPool` | 11 words: FOCUS, BREATHE, RELAX, LISTEN, DEEPER, OBEY, SUBMIT, QUIET MIND, EMPTY, DROP, TRANCE (all on) |
| `lockCardPhrases` | FOCUS, OBEY, DROP DEEPER, EMPTY AND READY |
| `customTriggers` | FOCUS, BREATHE, RELAX, DEEPER, OBEY, DROP, TRANCE |
| `bouncingTextPool` | 10 classic trance words (DEEPER, OBEY, SUBMIT, BLANK...) |
| `triggers` | freeze "Freeze", reset "Reset", cumAndCollapse "RELEASE", autonomyOn "Autonomous mode engaged." |
| `messages` | attention check "ATTENTION REQUIRED / TRY AGAIN", mercy "MERCY GRANTED", bubble count "INCORRECT / TRY AGAIN", gaze "GOOD", marquee "CONDITION DAILY" |
| `browser` | a start page, a site name and a list of suggested video links |
| `phrases` | all 28 categories, 3 to 10 short neutral lines each, for example Greeting: "Welcome back.", "Ready when you are."; Gaming: "Playing {0}. Schedule a session afterward?" |
| `textReplacements` | none (it is the baseline, so there is nothing to rename) |
| `personalities` | none in the manifest, so the app's stock personalities are offered |
| Barks and mantras | side files: `bark_rules.json` (rules such as `egg_avatar_pop_flash`, each with a trigger, mood, cooldown and a pool of `{ "text", "audio" }` lines) and `mantras.json` (entries with `phrase`, `promptText`, `response` and their clips) |
| Avatar | the app's own 4-pose sets (`avatar_pose1.png`...`avatar_pose4.png`, then `avatar2_`...`avatar7_`) plus a shared animated emote set |

To build your own from it: copy that shape and change the values. Fields you leave unset keep
CCP Default's value, art you leave out keeps the app's picture, and phrase categories you leave
empty keep CCP Default's lines.

---

## 7. Art overrides

Mod art is **path shadowing**, and that is the whole contract. Any file you put at
`resources/<path>` inside your mod replaces the app's own `Resources/<same path>`. There is no
registry to declare, no manifest entry to add, and nothing to name:
`resources/features/vault.png` becomes the Velvet Vault tile. Leave a file out and the built-in art
stays.

Three consequences worth knowing:

- **The path is the compatibility surface, so the app never renames one.** Several files still
  carry historical names: `features/lab_gaze_hero.png`, `features/lab_focusgaze_hero.png` and
  `features/lab_aimemory_hero.png` say "lab" but now hang on the Play and Companion doors. Ship
  them under those exact names.
- **One file can feed several places.** `features/dtrh.png` paints both the dashboard tile and the
  Play wall hero; `features/lab_quiz_hero.png` paints the Play card, the Graded Intake header and
  the quick-launch rail chip. One upload repaints all of them; **Frame** sets the crop per place.
- **Format matters, not just the picture.** The file name inside the package is fixed, so a JPEG
  saved as `.png` ships bytes that lie about their format. The Mod Creator rejects a picked file
  whose extension does not match the slot, and warns above 4 MB.

The **UI Art** section covers these slots (the sizes are the shipped art's real pixels, not a hard
requirement):

| Group | Slots | Geometry |
|-------|-------|----------|
| Nav doors | `nav/door_home.png`, `nav/door_play.png`, `nav/door_companion.png`, `nav/door_library.png`, `nav/door_studio.png`, `nav/door_you.png`, `nav/door_settings.png` | Square transparent PNG, 64x64 shipped (128 for HiDPI) |
| Play wall | `features/dtrh.png`, `features/loom.png`, `features/goon_game.png`, `features/lab_gaze_hero.png`, `features/lab_focusgaze_hero.png`, `features/lab_quiz_hero.png`, `features/lab_aimemory_hero.png` | Wide 16:9, 1376x768 (`goon_game.png` ships 1024 square) |
| Vault & dashboard | `features/vault.png`, `features/mysterybox.png`, `features/justdrop.png`, `features/fyp.png`, `features/fyp_banner.png`, `features/awareness.png`, `features/remote_control.png`, `features/blink_trainer.png`, `features/deeper.png`, `lockdown_icon.png`, `exclusives/vault_backdrop.png` | Wide 16:9, 1376x768; the strips are wider: `fyp_banner.png` 1376x459, `lockdown_icon.png` 1527x343 |
| Session & intake | `Cards/fireworks.png`, `Cards/hearth.png`, `Cards/spotlight.png`, `intake/pass_card.png`, `intake/pass_card_bambi.png`, `intake/pass_card_sissy.png`, `intake/pass_card_circe.png`, `intake/pass_card_drone.png` | Square: session cards about 512, pass cards 1024 |

`lockdown_icon.png` lives at the **root** of `resources/`, not under `features/`.
`intake/pass_card.png` is the catch-all: supply it and it wins for every niche, so the four
per-niche cards are never reached. `features/takeover.png` is the Takeover page and rail chip for
every mod; `features/bambi takeover.png` is only used by the BambiSleep mod.

The same shadowing covers `resources/achievements/`, `resources/features/`, `resources/skills/`,
`resources/spirals/`, `resources/Cards/`, `resources/nav/`, `resources/programs/`,
`resources/quests/`, `resources/intake/`, `resources/exclusives/` and the avatar poses at the root.

---

## 8. Animated avatars

A mod's avatar can be still (the 4 poses) or animated, in one of two ways.

**Animated emote set (GIF clips).** In **Animated Emotes**, import a prepared folder for one avatar
set number (1-7). The clips replace that set's still poses: a weighted idle rotation, talking
clips while a voice line plays, and reaction clips. The folder holds:

- transparent `.gif` clips, named freely (`idle.gif`, `talkA.gif`, `shy.gif`...)
- `emotes.json` (required), which names the clip that plays when:

```json
{
  "fps": 15,
  "idleRotation": [ { "clip": "idle", "weight": 6 }, { "clip": "shy", "weight": 1 } ],
  "talking": { "pool": ["talkA", "talkB"], "maxTalkClips": 3 },
  "expressive": { "pool": ["giggle", "wink"] },
  "clickEmotes": ["shy", "wink"],
  "mood": { "playful": "wink" },
  "stemPrefix": { "greeting": "wink" }
}
```

- `clip_timing.json` (optional) for talk timing; without it a fallback timing is used.

The Mod Creator checks the folder on import: every clip `emotes.json` names must exist as a
`.gif` (an error), and it warns about unused GIFs, a missing talking pool (with no `talkA.gif`
either, the mouth does not move) and folders over 50 MB. The editor does not draw the clips;
you make them in your own tools. It packs them as `resources/emotes/set<N>/`.

**Portraits (emotion-driven).** In **Portraits**, either import a hand-written
`avatar_manifest.json`, or build one from folders of PNGs: one folder per outfit skin (the folder
name becomes the skin id) and one PNG per emotion (`neutral.png` becomes the emotion
"neutral"). Pick the idle and default emotions. When a mod ships portraits, the avatar tube shows
them instead of the 4-pose set. Emotions missing from a skin fall back to the first skin.

---

## 9. Sharing your mod to the catalogue

1. Install your own exported `.ccpmod` (the Share button only appears on installed mods, not on
   built-in ones).
2. Upload the `.ccpmod` to **MEGA** (mega.nz) and copy the share link. MEGA is the only host the
   catalogue accepts.
3. In the Customise window, select your mod and press **Share**.
4. Fill in your creator name and tags, paste the MEGA link, accept the guidelines, and submit.

Your submission goes into a **review queue**; the status on your mod's row tracks it (pending,
then approved or rejected). Once approved it is listed at
**https://app.cclabs.app/catalogue/mods** with its name, preview, description, version, size and a
"Download on MEGA" button that goes to your link. The catalogue never stores the file itself:
keep the MEGA file up for as long as you want the mod downloadable.

What gets approved: your own work (or clearly credited remixes), nothing targeting real people
without consent, and the catalogue guidelines at https://app.cclabs.app/catalogue/guidelines.

**Updating a shared mod:** raise the `version`, export, upload the new file to MEGA, and share
again. The same version a second time is refused as a duplicate.

To find other people's mods, press **🌐 Get Mods** in the Customise window (or open the catalogue
link above), download the `.ccpmod` from the creator's MEGA link and drag it onto the app. Only
install mods from creators you trust.

---

## 10. Troubleshooting

| What you see | Why, and the fix |
|--------------|------------------|
| "No mod.json found in package." | The ZIP has a folder at its root. `mod.json` must sit at the top level of the ZIP, not inside a folder. Export from the Mod Creator, or zip the *contents* of your folder. |
| "Mod ID must be lowercase alphanumeric with hyphens" | A hand-edited `id`. Use only `a-z`, `0-9` and `-`, with no hyphen at the start or end. |
| "... must be a valid #RRGGBB hex code." | A colour written as a name or with transparency. Use six hex digits, for example `#9B59B6`. |
| "Browser URL must be a valid HTTPS URL." | Links must start with `https://`. |
| "This mod requires app version X or later." | Update the app, or lower `minAppVersion`. |
| "Wrong file type" when dropping a picture | The slot's file name decides the type. Save your art as that type (usually PNG). |
| A picture did not change | Check the exact path and spelling, including capital letters such as `Cards/`. Check the Overrides line in the Customise window. |
| The avatar does not animate while talking | The emote set has no `talking` pool and no `talkA.gif`. |
| My voice lines replaced all the default ones | By design: a mod's `flashes_audio` set replaces the default set. Include every line you want. |
