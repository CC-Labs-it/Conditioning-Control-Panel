# Inspecting the installed Mac components

This extra diagnostic is for a trusted, same-repository GitHub-hosted arm64 checkout containing the screen, wallpaper, WebKit and media changes together. Build the ad hoc disk image in the same job with [the internal procedure](DISK-IMAGE.md). Do not use a supplied image, a fork build, a signing identity or a notary account.

```bash
python3 -I -B -Werror packaging/macos/test_mounted_components.py
python3 -I -B packaging/macos/check_mounted_components.py
```

The first command tests a synthetic file tree with fake tool output. The second matches the checkout, image digest and two entry-point fingerprints to this job's package report. It mounts the image read-only and checks the signed app, the arm64 slices, exact aliases and 24 required exports in nine libraries. The OCR and speech runtimes must have different bytes and Sherpa must link to the versioned one.

This step only inspects the mounted files. It cannot establish that capture, voice commands, wallpaper, OCR or device prompts work. Keep the disk and private profile on the disposable runner. Only the aggregate result belongs in job evidence.

After the same job saves the checked, whitelisted package summary as `disk-result.json` in runner scratch space, `python3 -I -B packaging/macos/check_mounted_player.py` opens only that same freshly built app. It generates a ten-second local moving bar without an audio track and invokes the built-in player check in a fresh offline profile. Require seven positive results, exit zero and the app's own PNG. This is separate from the desktop capture and microphone checks, which must stay off. Keep the synthetic clip, application, profile and image on the runner. Only the player window PNG may accompany the check results.
