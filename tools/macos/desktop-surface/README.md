# Desktop surface experiment

The explicit hosted entry point is
`bash tools/macos/desktop-surface/trial.sh --static-tile` from the repository root.
It needs macOS 15 or later on a GitHub-hosted arm64 runner with WindowServer
and the Apple command line tools. The only PR accepted is same-repository draft
#6899 on its diagnostic merge ref. A branch push or manual branch dispatch in
this repository can also invoke it. No workflow runs this script automatically.

The script first compiles and runs portable C tests with synthetic levels,
panel properties and cleanup counts. It builds and runs the AppKit trial in
a temporary directory with network denied. For independent compilation only,
these are the corresponding commands in this folder with a scratch output
directory in `$out`.

```sh
clang -std=c11 -Wall -Wextra SurfaceTests.c -o "$out/rules"
xcrun --sdk macosx clang -arch arm64 -mmacosx-version-min=15.0 -fobjc-arc \
    -Wall -Wextra -framework AppKit -framework Foundation -framework CoreGraphics \
    -framework CoreFoundation Surface.m Trial.m -o "$out/trial"
```

The trial places one small stationary tile on each of up to four disjoint
screens. Each panel is nonactivating and ignores the mouse. Its level must be
exactly one above the public desktop level and strictly below the public icon
level. It requests no cross-Space or full-screen role. The
content is static, with no transition, fade, animation or user media.

The three levels are desktop, requested panel and icons. Each successful check
compares the actual level and panel properties. The visible count requires a
draw callback and AppKit reporting at least partial visibility. Three checks
per panel and a successful close are required for exit 0. Exit 3 means the
trial was inconclusive. Setup, execution and cleanup failures are nonzero.

These checks cannot establish Finder icon ordering, actual pixels or behaviour
across Spaces, Stage Manager and display changes. Only normal cleanup is
measured. An eight-second alarm bounds the process. A crash or timeout cannot
pass the trial or prove removal of the last displayed frame. No desktop image
is read or set, and no other application's windows are inspected.
