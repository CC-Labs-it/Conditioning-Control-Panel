# Linux Electron 3D game shell (`glassroad-shell`)

Generalized Linux Electron host shell for Racing Thoughts (`glassroad`) and the
other heavy 3D games (`dtrh`, `backroom`, `dressing`, `piecebypiece`,
`prizecounter`, `fuzz`/expo). The folder retains the `glassroad-shell` path for
packaging and workflow compatibility.

Electron is launched by `LinuxRaceHost` with `--ozone-platform=x11`, NVIDIA/dGPU
PRIME offload (excluding AMD 9800X3D and other integrated APUs when a discrete
GPU is present), and `pickHorizontalDisplay` (centered on the horizontal primary
display such as DP-3, never a portrait display).

Protocol (stdin/stdout JSON lines, EOF closes the shell):
- First stdin line: `{"type":"launch","url":"http://127.0.0.1:<port>/<game>?ccp_t=<token>","relay":"http://127.0.0.1:<relayPort>"}`
- Later stdin lines: `focus`, `shell-reload`, `shell-fullscreen` (`{on}`), `shell-close`, or page messages.
- Stdout lines: page messages, `shell-loaded` (`displayBackend`, optional GPU metadata), `shell-focus` (`active`), `shell-escape` (increasing `sequence`, `displayBackend`), `shell-escape-up`, `shell-unresponsive`.

Each game gets its own persistent Chromium session partition (`persist:glassroad-race`
for Racing Thoughts, `persist:ccp-<game>` for the others). The preload extends
`window.chrome.webview` with the WebView2-shaped bridge. `https://ccp.assets`
routes library assets, `/ccp.media-atlas/`, `/ccp.race-atlas/`,
`/ccp.race-folder/`, `/ccp.race-scrolller/`, `/ccp.expo/`, and `/ccp.tc-folder/`
back to the loopback asset server with the run's token gate intact.
No Electron installation is needed for the Node tests (`node --test Assets/web/glassroad-shell/tests/shell.test.cjs`).
