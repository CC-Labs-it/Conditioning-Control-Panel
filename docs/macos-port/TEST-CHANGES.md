# Mac port test changes

## Diagnostic fixture

- `UiThreadStackCaptureTests.LinuxNamesWhyThereIsNoStack` reached the non-Windows branch on Mac. There is no Linux thread count in procfs there. Require the Mac explanation and thread total, and reject a Linux label on Mac. [Diagnostic fixture run](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53236495414/job/164861620008).
