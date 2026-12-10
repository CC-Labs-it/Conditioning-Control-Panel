# How DtRH sounds today, by file (VR wave 9, lane S)

Written from the code on `feat/vr-dtrh-sound` (base b298ec1bbd). Every page sound goes through one shared
AudioContext (`engine/audioBus.js getAudioCtx`) and one master lowpass (`getMasterOut`, which carries the biome
colour, the depth tone and the failure dip), except where a line below says otherwise.

| File | What it plays | Route |
|---|---|---|
| `engine/audioBus.js` `makeSfxPlayer` | decoded one-shots (pops, chimes, drops) | BufferSource -> gain -> master |
| `game/chaosField.js` (via `popVisual` -> `playPop`) | the bubble pop samples `assets/bubbles/sfx/Pop.mp3`, `Pop2`, `Pop3` at `0.25 x 0.6 x fx` | makeSfxPlayer; fires `dtrh:field {kind:'pop',x,y,bubble}` in the same task, just before |
| `game/feelAudio.js` | generated sine tones: the pop ladder, arrival, hold tone, resolve | its own oscillators -> master (kept as shipped, flat) |
| `engine/driftChain.js` | the drift whisper lines (`assets/barks/<mod>/fall_drift_*.mp3`), one `<audio>` bound once at the first line, 0.9-2.2 s gaps; the resolve chime | element -> MediaElementSource -> voiceGain -> master; chime via makeSfxPlayer |
| `engine/scene.js` | drone `assets/audio/drone1.mp3`; music box `assets/audio/musicbox1.mp3` | drone: element -> gain -> master; music box: plain element `.volume`, not on the bus |
| `engine/spawner.js` `routeVideoGain` | video card audio | MediaElementSource -> per-card gain (`rec.gainNode`, starts 0, distance fade AUDIO_NEAR 14 / AUDIO_FAR 26 cubed x video level) -> master |
| `engine/bubbles.js` | veils and the older field: pops, chimes, GG, subliminal drops at the drops level | makeSfxPlayer |
| `game/payloadFx.js` | the DOM video card | a `<video>` element, not on WebAudio |
| `game/cheshireVn.js`, `game/vnPortrait.js` | the Cheshire's voice | their OWN `new AudioContext` -> analyser -> gain -> destination |
| `engine/audioLevels.js`, `shared/audioMute.js` | sliders (video 0.45, voice 0.85, tutorial 0.51, fx 0.48, drops 0.4, music 0.5), mute and the VN duck | read by everything above |

## Messages to the host that were only logged in web mode

Before this lane `webhost/host.js` logged every `sfx` and `bark` message and played nothing. The page sends
`{type:'sfx', name, scale}` with `scale = (scale ?? 0.6) x 0.5 x fx` after checking mute; inside the app
`ChaosSfx.Play` plays `Resources/sounds/chaos/<name>.mp3` at `clamp(MasterVolume/100 x scale)` (wave_clear fixed
0.8, ripple_cast fixed 0.6) and holds every sfx while the VN speaks. Barks go to `RouteBark`, whose rule tables
and mod manifests are not ported to the web, so they stay silent.

Now `webhost/sfxRouter.js` plays the same recorded files from the kit server's read-only `/__sfx/` mount with
the same level rule and the same VN hold. Names with no file stay silent: `detonate_thud`, `dive`, and
`wave_clear` (its C# fallback `lvup.mp3` lives outside the chaos folder). Barks are counted and stay silent.

## In the headset (wave 9)

`game/xrSound.js` places pop samples and stingers at their bubble, video card audio at its card and the drift
whisper beside the ear; the drone, the music box, feelAudio's tones, the Cheshire and stingers with no moment
stay flat stereo. Nothing changes level or timing.
