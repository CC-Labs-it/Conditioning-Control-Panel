using System;
using System.Threading;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// Sends community-channel posts (achievement unlocks and level-ups) one at a time, a gap apart.
    /// The server lets one account post once every 10 seconds (`webhook_cooldown` in CCP-Server
    /// proxy/discord-community-routes.js) and unlocks often land together: reaching level 10 fires
    /// the level-up post and "Plastic Initiation" in the same moment. The old fire-and-forget calls
    /// lost every post after the first to a 429 that only reached the player's log (Discord report,
    /// 2026-12-09). Here each post waits its turn, and a 429 is waited out and tried again.
    /// </summary>
    public sealed class CommunityPostPacer
    {
        /// <summary>Space between two posts: the server window is 10 s, one more second covers clock and network slack.</summary>
        public static readonly TimeSpan Gap = TimeSpan.FromSeconds(11);

        /// <summary>Posts allowed to wait at once; past this a burst is dropped rather than queued for minutes.</summary>
        public const int MaxWaiting = 8;

        /// <summary>Tries after a 429 before the post is given up.</summary>
        public const int MaxRetries = 2;

        /// <summary>Longest server retry_after the pacer will honour.</summary>
        public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(120);

        /// <summary>What one send attempt returned.</summary>
        public readonly record struct Outcome(bool Ok, int Status, int? RetryAfterSeconds);

        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Func<DateTime> _utcNow;
        private readonly Func<TimeSpan, Task> _delay;
        private DateTime _notBeforeUtc = DateTime.MinValue;
        private int _waiting;

        public CommunityPostPacer(Func<DateTime>? utcNow = null, Func<TimeSpan, Task>? delay = null)
        {
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _delay = delay ?? (t => Task.Delay(t));
        }

        /// <summary>
        /// Runs <paramref name="send"/> when this account may post again. Returns true when a send
        /// succeeded, false when it failed for a reason other than 429, ran out of retries, or the
        /// queue was full. An exception from <paramref name="send"/> reaches the caller.
        /// </summary>
        public async Task<bool> RunAsync(Func<Task<Outcome>> send)
        {
            if (Interlocked.Increment(ref _waiting) > MaxWaiting)
            {
                Interlocked.Decrement(ref _waiting);
                return false;
            }

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                for (var attempt = 0; ; attempt++)
                {
                    var wait = _notBeforeUtc - _utcNow();
                    if (wait > TimeSpan.Zero)
                        await _delay(wait).ConfigureAwait(false);

                    Outcome outcome;
                    try
                    {
                        outcome = await send().ConfigureAwait(false);
                    }
                    finally
                    {
                        // A thrown send may still have reached the server, so it spends the window too.
                        _notBeforeUtc = _utcNow() + Gap;
                    }

                    if (outcome.Ok) return true;
                    if (outcome.Status != 429 || attempt >= MaxRetries) return false;

                    var retryAfter = TimeSpan.FromSeconds(Math.Max(1, outcome.RetryAfterSeconds ?? 10));
                    if (retryAfter > MaxRetryAfter) retryAfter = MaxRetryAfter;
                    var notBefore = _utcNow() + retryAfter + TimeSpan.FromSeconds(1);
                    if (notBefore > _notBeforeUtc) _notBeforeUtc = notBefore;
                }
            }
            finally
            {
                _gate.Release();
                Interlocked.Decrement(ref _waiting);
            }
        }
    }
}
