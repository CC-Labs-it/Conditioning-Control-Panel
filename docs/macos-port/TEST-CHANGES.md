# Mac port test changes

## OCR foreground fixture

`KeywordAudioRuntimeTests.OcrScopeReadsLinuxForegroundAndFeedsRecentApps` [failed on Mac](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53240914340/job/164875730214) when the first recent app was missing. The fake OCR words reached the scanner, but the test supplied only an X11 foreground reader. The new Mac reader correctly returns no process in the isolated test profile. Pass the same simulated blocked, absent and allowed app through the Mac foreground provider and restore it during cleanup. Keep all existing delivery and recent-app assertions, the X11 source and the actual Mac PID and own-process checks. No system window is read by this fixture.
