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
a separate temporary profile, two seconds of warmup plus helper startup and
a 90-second sample with a 110-second process limit.

The test uses the application's actual Avalonia FrameClock at 30 Hz on a static,
non-activating 96 by 48 tile. It invalidates the unchanged tile on each tick.
During warmup this trial build starts one copy of itself in the same sandbox.
It verifies the event, uses an empty profile and shows a static 16 by 16 square
that ignores mouse events. The host yields activation, then the helper activates
itself and confirms over a pipe. The host closes the pipe and waits for exit.
The helper expires after 102 seconds. Neither process queries other apps.
Ticks still have to show inactivity. The on process requests one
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
effect. The original single-clock experiment excluded the separate
DispatcherTimer and direct animation-frame paths. This comparison includes both. The product never acquires the trial activity.

## Companion measurements

This revision keeps the product FrameClock running and samples three other sources alongside it. The raw series observes consecutive animation frame requests on the test window. The UI series uses a default-priority dispatcher timer at the requested 30 Hz, and the worker series uses a managed timer at the same requested interval. Each series reports counts, median, 95th percentile and maximum wall intervals measured with a monotonic clock. No image, title, input or per-event timestamp leaves the test process.

The additional requests can affect scheduling. Compare these numbers with a run of the original single-source experiment on the same OS. A slow raw series can limit the delivered effects even if worker timers meet their target. This alone cannot establish the cause of the delay or justify changing an application power policy.
