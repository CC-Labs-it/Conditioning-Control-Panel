# Mac port test changes

## Platform release feeds

[Updater and content tests](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53237340546/job/164864319553) check fixture feeds without downloading an update.

- `AppUpdaterTests.LinuxPillShowsVersionOpensPageAndNeverDownloads` previously offered only Linux and Windows. Add a Mac package with a misleading page URL. On Mac require the canonical Mac release page. Linux must still open the same Linux page, Windows keeps the existing skip and neither notification path may fetch an installer.
- `UpdateCheckFallbackTests.TheFallbackPageIsWpfsOnWindowsAndNeverTheWindowsBuildOnLinux` follows the renamed offered-package field. The condition, expected URLs and fallback calls are otherwise unchanged.
