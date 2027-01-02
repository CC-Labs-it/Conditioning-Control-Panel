# Linux assumptions reviewed for macOS

The reference is the 7.5.4 tree at `9fcb7eae`. Each table records a source review at the revision it names. These are decisions about where to keep a Linux check, use a shared path, add an adapter or hold a feature. A review does not certify that the adapter is installed or works on hardware.

| Area | Files calling or naming OperatingSystem.IsLinux |
| --- | ---: |
| [Avalonia platform](SWEEP-PLATFORM.md) | 67 |
| [Other Avalonia folders](SWEEP-REMAINDER.md) | 21 |
| [Views](SWEEP-VIEWS.md) | 14 |
| [Core](SWEEP-VIEWS.md) | 2 |
| [Tests](SWEEP-TESTS.md) | 56 |
| Total | 160 |

The views review includes an extra alias-only caller so the final routing decision is visible. The [inventory](INVENTORY.md) records the source search and [device notes](DEVICES.md) separate local device discovery from hosted relay pairing. Use the [real Mac checks](REAL-MAC-CHECKLIST.md) for outstanding hardware work.
