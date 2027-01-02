# Mac port test changes

## Synthetic quest clock

[Windows shard 0](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53251228211/job/164908770521) failed in `BrainDrainOverlayLifecycleTests.ControllerConnectionOwnsCreditUntilStopped` at line 146. The test drives its own seconds but also arms a one-second timer that calls the same sampler with a system timestamp while the dispatcher runs. No timer trace is available for that job, so the specific trigger there is unconfirmed.

[A replay with the unmodified counter](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53253647252/job/164916418748) credited 120 seconds and two minutes for the original samples. Inserting a single unrelated reading of 600 or 7,200 seconds between 121 and 122 credited only 119 seconds and one minute in both cases. The oversized forward gap and subsequent backward gap both count as zero. Check that the real timer was armed with its one-second interval and stop it before stepping through the simulated timeline. All timestamps, expected progress, fake relay events, stop checks and cleanup remain unchanged. Production is untouched.
