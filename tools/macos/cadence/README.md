# Visible frame cadence on a hosted Mac

This optional diagnostic needs a GitHub-hosted arm64 Mac on macOS 15 or later, a
WindowServer session, .NET 10, the Apple command line tools and the Avalonia
project's packages already cached. It accepts a branch push or manual workflow
dispatch in this repository. The only pull request route is the #6899 diagnostic
merge ref while it is a draft from `mac/ci-preflight` into `port/macos`. The
script and host independently verify the event file and reject forks.
Ordinary probe discovery does not run it. Compiler failures report only known
diagnostic codes or fixed categories.

From a clean checkout in an isolated hosted job, run
`bash tools/macos/cadence/measure.sh --off-on`. On an equivalent clean runner
repeat with `--on-off` to check order effects. Keep the revision and runner image
fixed. The offline build has a four-minute limit. Each mode gets a fresh process,
a separate temporary profile, two seconds of warmup and a 90-second sample with
a 110-second process limit.

The test uses the application's actual Avalonia FrameClock at 30 Hz on a static,
non-activating 96 by 48 tile. It invalidates the unchanged tile on each tick.
During warmup the host asks its own application to deactivate once. This
does not identify or select an app to bring forward. The measured ticks still
have to show that this process was inactive. The on process requests one
NSActivityUserInitiatedAllowingIdleSystemSleep activity during measurement and
ends it before closing. Neither mode requests display or system sleep prevention.

Compare elapsed time, tick count, inactive samples, median, p95, longest gap,
gaps over 100 ms and first and last delays. Only interval summaries leave the
temporary directory. An invalid visibility or activity sample, less than 95%
inactive ticks, fewer than two ticks, an early end or a wall-clock discrepancy
over one second makes the result inconclusive (exit 3). A failed build, timeout,
missing activity or unbalanced cleanup fails the trial.

A sampled result (exit 0) reports timing only. Each tick checks this process's
activation and window visibility. It cannot establish continuous inactivity
between ticks, an actual App Nap transition, a displayed frame or a causal
effect. This experiment excludes the separate DispatcherTimer and direct
animation-frame paths. The product never acquires the trial activity.
