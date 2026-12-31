using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;

namespace ConditioningControlPanel.Services.Chaster;

/// <summary>One line on the tab. Repeats of the same event inside one run of the app fold into
/// one line (124 remote pictures is one row with a count, not 124 rows).</summary>
public sealed class TabEntry
{
    [JsonProperty("at")] public DateTime AtUtc { get; set; }
    [JsonProperty("id")] public string EventId { get; set; } = "";
    [JsonProperty("s")] public int Seconds { get; set; }
    [JsonProperty("n")] public int Count { get; set; } = 1;
}

/// <summary>Everything the tab remembers between runs. Plain data so it round-trips through
/// Newtonsoft; days are "yyyy-MM-dd" strings in the player's local calendar.</summary>
public sealed class TabState
{
    /// <summary>What is on the tab and not on the lock yet. Negative is credit.</summary>
    [JsonProperty("balance")] public int BalanceSeconds { get; set; }

    /// <summary>Lifetime seconds CCP has put on the lock, minus what it took back. The floor
    /// hangs off this number: CCP only ever removes time CCP added.</summary>
    [JsonProperty("pushed_net")] public int PushedNetSeconds { get; set; }

    [JsonProperty("last_push_day")] public string? LastPushDay { get; set; }
    [JsonProperty("day")] public string? Day { get; set; }

    /// <summary>Gross adds booked on <see cref="Day"/>.</summary>
    [JsonProperty("day_added")] public int DayAddedSeconds { get; set; }

    /// <summary>Credits booked on <see cref="Day"/>, as a positive number. They hand the day's
    /// room back: the day limit cuts off adds minus credits, so a credit never shrinks the limit
    /// itself (player report, 2026-10-02). See <see cref="CircesTab.DayUsed"/>.</summary>
    [JsonProperty("day_credit")] public int DayCreditSeconds { get; set; }

    [JsonProperty("entries")] public List<TabEntry> Entries { get; set; } = new();

    /// <summary>Seconds of a push that went out and was never answered (a timeout, or the app
    /// died mid-call). 0 when nothing is in doubt. See <see cref="CircesTab.ResolvePending"/>.</summary>
    [JsonProperty("pending")] public int PendingSeconds { get; set; }
    [JsonProperty("pending_day")] public string? PendingDay { get; set; }

    /// <summary>The part of <see cref="PendingSeconds"/> that was a relock catch-up, not a price.
    /// It never came off the tab, so it never goes back on or off it.</summary>
    [JsonProperty("pending_catch")] public int PendingCatchUpSeconds { get; set; }

    /// <summary>The last local day CCP ran with an account linked. "Circe misses you" counts
    /// from here. Null until the first linked run, so linking never charges for the past.</summary>
    [JsonProperty("last_seen_day")] public string? LastSeenDay { get; set; }

    /// <summary>Half of the last "misses you" charge, waiting for the first finished session.</summary>
    [JsonProperty("forgivable")] public int ForgivableSeconds { get; set; }

    /// <summary>What actually went to the lock on <see cref="PushDay"/> (landed or in doubt).
    /// The push side's own ceiling reads this, never the booking ledger.</summary>
    [JsonProperty("push_day")] public string? PushDay { get; set; }
    [JsonProperty("push_day_s")] public int PushDaySeconds { get; set; }

    /// <summary>Adds booked on <see cref="RemoteDay"/> while a Remote controller was connected.</summary>
    [JsonProperty("remote_day")] public string? RemoteDay { get; set; }
    [JsonProperty("remote_day_s")] public int RemoteDaySeconds { get; set; }

    /// <summary>How many times each capped row booked on <see cref="UsesDay"/>. See
    /// <see cref="TabPrices.DailyMaxUses"/>.</summary>
    [JsonProperty("uses_day")] public string? UsesDay { get; set; }
    [JsonProperty("uses")] public Dictionary<string, int>? Uses { get; set; }

    /// <summary>How many times each row booked a cost on <see cref="HeatDay"/>, every row, for
    /// the heat rule (<see cref="TabDayEnd.Heated"/>).</summary>
    [JsonProperty("heat_day")] public string? HeatDay { get; set; }
    [JsonProperty("heat")] public Dictionary<string, int>? Heat { get; set; }
    /// <summary>Steps a credit cooled today (<see cref="CircesMood.Cool"/>). Resets with <see cref="HeatDay"/>.</summary>
    [JsonProperty("heat_cool")] public int HeatCool { get; set; }

    /// <summary>The last daily-quest board seen: its day and how many dailies were still open.
    /// Judged once its day is over (the dailies-left row).</summary>
    [JsonProperty("board_day")] public string? BoardDay { get; set; }
    [JsonProperty("board_open")] public int BoardOpen { get; set; }

    /// <summary>Days in a row with a finished session, and the last such day.</summary>
    [JsonProperty("streak_day")] public string? StreakDay { get; set; }
    [JsonProperty("streak")] public int Streak { get; set; }

    /// <summary>Lifetime seconds CCP ADDED to the lock: every add that landed or is counted as
    /// landed. Gross, never net: nothing taken off ever lowers it. See <see cref="ChasterLadder"/>.</summary>
    [JsonProperty("added_total")] public long AddedTotalSeconds { get; set; }

    /// <summary>The same adds, for one UTC month ("yyyy-MM"). The ladder reads this.</summary>
    [JsonProperty("added_month")] public string? AddedMonth { get; set; }
    [JsonProperty("added_month_s")] public int AddedMonthSeconds { get; set; }

    /// <summary>The raffle's day ledger: per UTC day, what CCP booked and what it put on the lock,
    /// sent with the raffle verify. See <see cref="ChasterLadder.Claims"/>.</summary>
    [JsonProperty("ladder")] public LadderLedger? Ladder { get; set; }

    /// <summary>The raffle month ("yyyy-MM", UTC) the server last said was running. While it is
    /// this month, a raffle day's first slip-up lands even in credit (<see cref="CircesTab.Book"/>).</summary>
    [JsonProperty("raffle_month")] public string? RaffleMonth { get; set; }

    /// <summary>Credit set aside while a raffle day's first slip-up goes to the lock. It comes back
    /// onto the balance once the balance is down to zero again (the push landed, or a credit or
    /// the jackpot cleared it). 0 when nothing is set aside.</summary>
    [JsonProperty("parked_credit")] public int ParkedCreditSeconds { get; set; }

    /// <summary>Leash time on the tab and not on the lock yet: the holder's "leash" adds net of
    /// their "leash_credit" pardons, never below 0. A push takes leash time last, so this is held
    /// to what is still owed after each push. A leash cut drops it
    /// (<see cref="CircesTab.DropUnpushedLeash"/>).</summary>
    [JsonProperty("leash_owed")] public int LeashOwedSeconds { get; set; }

    /// <summary>A leash cut came while a push was on the wire. That push stands if it lands; if it
    /// fails, its leash part is dropped then (<see cref="CircesTab.PushFailed"/>).</summary>
    [JsonProperty("leash_cut_held")] public bool LeashCutHeld { get; set; }
}

public enum TabRefusal
{
    None,
    /// <summary>Panic or Emergency Exit is in play. Those never cost time, and neither does
    /// anything that happens while one is up.</summary>
    SafetyExit,
    /// <summary>The day's 60:00 is spent.</summary>
    DailyCap,
    /// <summary>The tab already holds all the unpaid time it is allowed to hold.</summary>
    Backlog,
    /// <summary>The credit would take back more than CCP ever put on the lock.</summary>
    Floor,
    /// <summary>A Remote session is open and either its day's share is spent or the controller
    /// switched the panic key off. See <see cref="ChasterService.RemoteDailySeconds"/>.</summary>
    Remote,
    /// <summary>This row already booked as many times today as it may (the escape row: three).</summary>
    RowCap,
    /// <summary>The player paused the tab. Nothing books and nothing is pushed until they resume.</summary>
    Paused,
    Nothing,
}

/// <summary>What a booking did. <see cref="AppliedSeconds"/> can be smaller than what was asked:
/// the cap and the floor clamp, they do not refuse the part that still fits.</summary>
public readonly record struct TabBooking(int AppliedSeconds, TabRefusal Refusal)
{
    public bool Booked => AppliedSeconds != 0;

    /// <summary>Nobody did anything to cause it: a red flash's ring ran out. Circe's lines stay
    /// quiet for it (her "popped" lines would blame a pop the player never made).</summary>
    public bool Unprompted { get; init; }
}

public enum TabPushKind { None, Add, Remove }

/// <summary>What one settle sends. <paramref name="Seconds"/> is the priced part, off the tab.
/// <paramref name="CatchUp"/> is always 0 now (the relock catch-up is gone, see LockRelock); it
/// stays so a pending mark written by an older build still resolves the way it was sent.</summary>
public readonly record struct TabPush(TabPushKind Kind, int Seconds, int CatchUp = 0)
{
    /// <summary>What goes on the wire: the price plus the catch-up.</summary>
    public int Total => Seconds + Math.Max(0, CatchUp);
}

/// <summary>
/// Circe's tab: the rules between "something happened in CCP" and "time moved on a Chaster lock".
///
/// <para>Events net INSIDE CCP. A typo adds fifteen seconds, a finished session takes ten minutes
/// off, and the lock hears about neither. Once a day the balance is settled: a positive balance is
/// added to the lock, a credit waits on the tab (or comes off the lock, when the link is one that
/// can remove time, and never more than CCP put there).</para>
///
/// <para>Pure on purpose. No clock, no settings, no network: the service hands in the time, the
/// price and whether a safety exit is up, and saves the state that comes back. Every rule the
/// owner set (floor, 60:00 a day, panic never adds, the jackpot wipes the tab only, one push a
/// day) is a row in a test, not a desk run with a real lock.</para>
/// </summary>
public static class CircesTab
{
    /// <summary>The default most a single local day can add (owner, 2026-09-23: three hours).
    /// The player can move it inside <see cref="TabLimits"/>'s range.</summary>
    public const int DailyCapSeconds = 3 * 60 * 60;

    /// <summary>The default most unpaid time the tab ever holds (owner, 2026-09-23: twelve
    /// hours). A month with no lock, or with Chaster unreachable, is not a month of debt waiting
    /// for the next lock: past this, prices stop adding until some is pushed or earned back.</summary>
    public const int BacklogCapSeconds = 12 * 60 * 60;

    /// <summary>The ledger keeps this many lines. The bill only ever reads the current run.</summary>
    public const int MaxEntries = 500;

    public const string JackpotEventId = "jackpot";

    // Clock corrections of a day or two must not grant a fresh daily allowance.
    // Treat wildly future dates as invalid so a broken clock cannot freeze a streak.
    internal static bool SameBudgetDay(string? stored, string today) =>
        stored == today || (CircesMisses.TryDay(stored, out var saved) &&
            CircesMisses.TryDay(today, out var now) && (saved - now).Days is 1 or 2);

    internal static bool LaterThan(string? stored, DateTime local) =>
        CircesMisses.TryDay(stored, out var saved) && saved > local.Date;

    public static string DayKey(DateTime localNow) =>
        localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Book one event. <paramref name="seconds"/> is signed: positive costs, negative
    /// earns back. <paramref name="runStartUtc"/> is when this run of the app began; only lines
    /// from the same run fold together, so the bill at close stays this run's bill.</summary>
    ///
    /// <para>RAFFLE DAYS (owner, 2026-10-17, wobberjockey's ticket): a raffle day counts only when
    /// CCP time reached the lock that UTC day, and a credit used to cancel every slip-up before
    /// the push, so a player in credit was silently out of the raffle. With
    /// <paramref name="raffleDay"/> on, the first slip-up of a UTC day on which nothing has gone
    /// to the lock yet is pushed whole: the credit is set aside (<see cref="TabState.ParkedCreditSeconds"/>)
    /// and pays for the slip-ups after it, as before.</para>
    public static TabBooking Book(TabState state, string eventId, int seconds,
        DateTime nowUtc, DateTime localNow, DateTime runStartUtc, bool safetyExit, TabLimits? limits = null,
        bool raffleDay = false)
    {
        var caps = limits ?? TabLimits.Default;
        if (seconds == 0 || string.IsNullOrEmpty(eventId)) return new(0, TabRefusal.Nothing);
        RollDay(state, localNow);

        int applied;
        if (seconds > 0)
        {
            if (safetyExit) return new(0, TabRefusal.SafetyExit);
            // The day's limit cuts off adds MINUS credits (player report, 2026-10-02). Before, it
            // cut off gross adds and the credits came off after, so one -1:00 made a 60:00 day a
            // 59:00 day for good, and enough credits made every slip-up that day add nothing.
            var room = Math.Max(0, caps.DailySeconds - DayUsed(state));
            var backlogRoom = Math.Max(0, caps.BacklogSeconds - state.BalanceSeconds);
            applied = Math.Min(seconds, Math.Min(room, backlogRoom));
            if (applied == 0) return new(0, room == 0 ? TabRefusal.DailyCap : TabRefusal.Backlog);
            state.DayAddedSeconds += applied;
            if (state.ParkedCreditSeconds > 0)
            {
                // A raffle day already has its slip-up on the way: the set-aside credit pays this one.
                var paid = Math.Min(applied, state.ParkedCreditSeconds);
                state.ParkedCreditSeconds -= paid;
                state.BalanceSeconds += applied - paid;
            }
            else
            {
                if (raffleDay && state.BalanceSeconds < 0 && state.PendingSeconds <= 0 && !LandedOn(state, nowUtc))
                {
                    state.ParkedCreditSeconds = -state.BalanceSeconds;
                    state.BalanceSeconds = 0;
                }
                state.BalanceSeconds += applied;
            }
        }
        else
        {
            // The floor: lock time CCP did not add is never CCP's to take. A credit can clear the
            // tab and then reach back only as far as what earlier pushes put on the lock.
            var floor = -Math.Max(0, state.PushedNetSeconds);
            applied = Math.Max(seconds, Math.Min(0, floor - (state.BalanceSeconds - state.ParkedCreditSeconds)));
            if (applied == 0) return new(0, TabRefusal.Floor);
            SpendLeashOnCredit(state, eventId, seconds, floor, applied);
            state.DayCreditSeconds += -applied;
            // While a raffle day's slip-up waits for its push, a credit joins the set-aside one
            // rather than shrinking what lands.
            if (state.ParkedCreditSeconds > 0) state.ParkedCreditSeconds += -applied;
            else state.BalanceSeconds += applied;
        }

        NoteLeash(state, eventId, applied);
        Record(state, eventId, applied, nowUtc, runStartUtc);
        var clamped = applied != seconds;
        if (!clamped) return new(applied, TabRefusal.None);
        if (seconds < 0) return new(applied, TabRefusal.Floor);
        return new(applied, DayUsed(state) >= caps.DailySeconds ? TabRefusal.DailyCap : TabRefusal.Backlog);
    }

    /// <summary>What counts against today's limit: the day's adds minus its credits. Negative when
    /// the credits came first; then the slip-ups that follow book until they have cancelled the
    /// credits AND filled the limit. What is SENT stays held to the limit by
    /// <see cref="PlanPush"/>, whatever this reads.</summary>
    public static int DayUsed(TabState state) =>
        state.DayAddedSeconds - Math.Max(0, state.DayCreditSeconds);

    /// <summary>The jackpot wipes the TAB. It never touches the lock: what was already pushed
    /// stays pushed, and a credit is left alone.</summary>
    public static TabBooking Wipe(TabState state, DateTime nowUtc, DateTime runStartUtc)
    {
        if (state.BalanceSeconds <= 0) return new(0, TabRefusal.Nothing);
        var applied = -state.BalanceSeconds;
        state.BalanceSeconds = 0;
        Unpark(state);
        // The wipe took the leash's part too: nothing of it is left for a cut to drop.
        HoldLeashToOwed(state);
        Record(state, JackpotEventId, applied, nowUtc, runStartUtc);
        return new(applied, TabRefusal.None);
    }

    /// <summary>Whether anything CCP sent landed on the lock on this UTC day (the raffle's day).</summary>
    public static bool LandedOn(TabState state, DateTime nowUtc) =>
        state.Ladder?.Days is { } days && days.TryGetValue(ChasterLadder.DayKey(nowUtc), out var d) && d != null && d.Pushed > 0;

    /// <summary>The set-aside credit comes back once nothing is owed any more.</summary>
    private static void Unpark(TabState state)
    {
        if (state.ParkedCreditSeconds <= 0 || state.BalanceSeconds > 0) return;
        state.BalanceSeconds -= state.ParkedCreditSeconds;
        state.ParkedCreditSeconds = 0;
    }

    /// <summary>The raffle day's slip-up cannot reach the lock (no lock picked, the picked one
    /// ended or ran out, or the keyholder turned adding off): the set-aside credit goes back on the
    /// tab and cancels it as it did before the raffle rule. Left parked, it paid every later
    /// slip-up out of sight and the tab read as if nothing booked (ccp-bugs #1511). Returns the
    /// seconds released.</summary>
    public static int ReleaseParked(TabState state)
    {
        var parked = Math.Max(0, state.ParkedCreditSeconds);
        if (parked == 0) return 0;
        state.BalanceSeconds -= parked;
        state.ParkedCreditSeconds = 0;
        return parked;
    }

    /// <summary>What to send the lock right now, if anything. Live since 2026-09-23 (owner): a
    /// positive balance goes out on the next push, and a credit stays on the tab, where it cancels
    /// the next slip-ups before they reach the lock. <paramref name="canRemove"/> is false for a
    /// wearer link, which Chaster only lets add.</summary>
    ///
    /// <para>THE PUSH SIDE HAS ITS OWN CEILING (2026-09-23 security pass). The day limit and the
    /// backlog limit are checked when time is BOOKED; this checks what is SENT, against what went
    /// to the lock today. Whatever made the balance (a bug, a hand-edited tab file, a backlog from
    /// a week with no lock), no local day ever puts more than the player's daily limit on the lock.
    /// The rest waits for tomorrow.</para>
    public static TabPush PlanPush(TabState state, bool canRemove, TabLimits limits, DateTime localNow)
    {
        if (state.BalanceSeconds > 0)
        {
            var room = Math.Max(0, limits.DailySeconds - PushedToday(state, localNow));
            var add = Math.Min(state.BalanceSeconds, room);
            return add > 0 ? new(TabPushKind.Add, add) : new(TabPushKind.None, 0);
        }
        if (state.BalanceSeconds < 0 && canRemove)
        {
            var take = Math.Min(-state.BalanceSeconds, Math.Max(0, state.PushedNetSeconds));
            if (take > 0) return new(TabPushKind.Remove, take);
        }
        return new(TabPushKind.None, 0);
    }

    /// <summary>Call only after Chaster said yes. A failed push changes nothing, so the balance
    /// simply waits for the next chance.</summary>
    public static void ApplyPush(TabState state, TabPush push, DateTime localNow, DateTime? nowUtc = null)
    {
        if (push.Kind == TabPushKind.None || push.Seconds <= 0) return;
        if (push.Kind == TabPushKind.Add)
        {
            state.BalanceSeconds -= push.Seconds;
            state.PushedNetSeconds += push.Seconds;
            // The catch-up is on the lock too: the push ceiling and the ladder count all of it.
            NotePushed(state, DayKey(localNow), push.Total);
            ChasterLadder.NoteAdded(state, push.Total, nowUtc ?? localNow.ToUniversalTime());
            Unpark(state);
            AfterPushSettled(state);
        }
        else
        {
            state.BalanceSeconds += push.Seconds;
            state.PushedNetSeconds = Math.Max(0, state.PushedNetSeconds - push.Seconds);
        }
        state.LastPushDay = DayKey(localNow);
    }

    /// <summary>Write this down BEFORE an add goes out, and save. If the answer never comes the
    /// mark is still there on the next settle, and <see cref="ResolvePending"/> deals with it.</summary>
    public static void MarkPending(TabState state, TabPush push, DateTime localNow)
    {
        if (push.Kind != TabPushKind.Add || push.Seconds <= 0) return;
        state.PendingSeconds = push.Total;
        state.PendingCatchUpSeconds = Math.Max(0, push.CatchUp);
        state.PendingDay = DayKey(localNow);
    }

    /// <summary>Chaster answered, yes or no. Nothing is in doubt any more.</summary>
    public static void ClearPending(TabState state)
    {
        state.PendingSeconds = 0;
        state.PendingCatchUpSeconds = 0;
        state.PendingDay = null;
    }

    /// <summary>An add that was never answered counts as LANDED. The other reading sends it
    /// again, and a lock that gains an hour nobody owed is the one mistake the tab must never
    /// make. The doubt goes the player's way twice: the seconds leave the tab, and they do not
    /// widen the floor, since CCP cannot prove it put them on the lock. Returns what it settled.</summary>
    public static int ResolvePending(TabState state, DateTime? nowUtc = null)
    {
        var seconds = state.PendingSeconds;
        if (seconds <= 0) { ClearPending(state); return 0; }
        // Only the priced part came off the tab; a catch-up riding the same write never was on it.
        var priced = Math.Max(0, seconds - Math.Clamp(state.PendingCatchUpSeconds, 0, seconds));
        state.BalanceSeconds -= Math.Min(priced, Math.Max(0, state.BalanceSeconds));
        state.LastPushDay = state.PendingDay ?? state.LastPushDay;
        // In doubt counts against the day's push ceiling too: it may well be on the lock.
        if (state.PendingDay != null) NotePushed(state, state.PendingDay, seconds);
        // Counted as landed, so counted as added: the total never goes the player's way by hiding it.
        ChasterLadder.NoteAdded(state, seconds, nowUtc ?? DateTime.UtcNow);
        Unpark(state);
        ClearPending(state);
        AfterPushSettled(state);
        return seconds;
    }

    public const string LeashEventId = "leash";
    public const string LeashCreditEventId = "leash_credit";

    /// <summary>
    /// A leash cut: the leash time still on the tab leaves it, as if the holder had never booked it
    /// (owner, 2026-09-26 and 2026-10-22). The player's own slip-ups and credits stay. Returns the
    /// seconds dropped.
    ///
    /// <para>A push already on the wire (<see cref="TabState.PendingSeconds"/>) STANDS: its seconds
    /// count as landed here, so only leash time past it is dropped now. If that push then fails,
    /// <see cref="PushFailed"/> drops its leash part too. A push not sent yet is planned again from
    /// the lowered balance before it goes (<see cref="StillDue"/>).</para>
    ///
    /// <para>The floor holds: a credit the leash booking cancelled comes back, but never past what
    /// CCP put on the lock. A credit set aside for a raffle day comes back once nothing is owed.
    /// The raffle day ledger notes the drop (<see cref="ChasterLadder.NoteDropped"/>) so the seconds
    /// never count as time a credit cancelled; the month's added total never saw them.</para>
    /// </summary>
    public static int DropUnpushedLeash(TabState state, DateTime nowUtc)
    {
        var inFlight = PendingPriced(state);
        state.LeashCutHeld = inFlight > 0;
        var owedAll = Math.Max(0, state.LeashOwedSeconds);
        // What the push on the wire carries is treated as landed: leash time goes last.
        var owed = inFlight > 0 ? Math.Min(owedAll, Math.Max(0, state.BalanceSeconds - inFlight)) : owedAll;
        var effective = (long)state.BalanceSeconds - Math.Max(0, state.ParkedCreditSeconds);
        var drop = (int)Math.Clamp(Math.Min(owed, effective + Math.Max(0, state.PushedNetSeconds)), 0, int.MaxValue);
        // Only the leash part riding the push on the wire is kept, for PushFailed.
        state.LeashOwedSeconds = inFlight > 0 ? owedAll - owed : 0;
        if (drop == 0) return 0;
        state.BalanceSeconds -= drop;
        // With a push on the wire the balance still holds its seconds; ApplyPush / ResolvePending unpark.
        if (inFlight == 0) Unpark(state);
        ChasterLadder.NoteDropped(state, drop, nowUtc);
        return drop;
    }

    /// <summary>A push went out and Chaster said no (or nothing went out after the mark). The
    /// pending mark clears and, if a leash cut came meanwhile, its leash part is dropped now.</summary>
    public static int PushFailed(TabState state, DateTime nowUtc)
    {
        ClearPending(state);
        if (!state.LeashCutHeld) return 0;
        return DropUnpushedLeash(state, nowUtc);
    }

    /// <summary>The planned push, held to what is due NOW. The plan is made before the token and
    /// lock reads; a leash cut (or a credit) in between lowers the balance, and the lowered part
    /// must not go out. None when nothing is due any more.</summary>
    public static TabPush StillDue(TabPush planned, TabPush fresh)
    {
        if (planned.Kind != TabPushKind.Add || fresh.Kind != TabPushKind.Add) return new(TabPushKind.None, 0);
        var seconds = Math.Min(planned.Seconds, fresh.Seconds);
        return seconds > 0 ? planned with { Seconds = seconds } : new(TabPushKind.None, 0);
    }

    // The priced part of a push on the wire: what is still inside the balance.
    private static int PendingPriced(TabState state) =>
        Math.Max(0, state.PendingSeconds - Math.Clamp(state.PendingCatchUpSeconds, 0, Math.Max(0, state.PendingSeconds)));

    private static void NoteLeash(TabState state, string eventId, int applied)
    {
        if (applied > 0 && eventId == LeashEventId)
            state.LeashOwedSeconds = (int)Math.Min(int.MaxValue, (long)Math.Max(0, state.LeashOwedSeconds) + applied);
        else if (applied < 0 && eventId == LeashCreditEventId)
            state.LeashOwedSeconds = Math.Max(0, state.LeashOwedSeconds + applied);
    }

    // A player's own credit that only cleared because leash time was on the tab (without it the
    // floor would have refused that part) spent the leash time: a cut can no longer drop it. Else
    // leash 15:00, credit -15:00 at the floor, slip-up 10:00, cut: the cut took the slip-up too.
    // Asked before the credit moves the balance.
    private static void SpendLeashOnCredit(TabState state, string eventId, int seconds, int floor, int applied)
    {
        var owed = Math.Max(0, state.LeashOwedSeconds);
        if (owed == 0 || eventId == LeashCreditEventId) return;
        var withoutLeash = (int)Math.Max(seconds, Math.Min(0L, (long)floor - ((long)state.BalanceSeconds - owed - state.ParkedCreditSeconds)));
        var spent = withoutLeash - applied;
        if (spent > 0) state.LeashOwedSeconds = Math.Max(0, owed - spent);
    }

    // Leash time leaves the tab last: never more of it than is still owed.
    private static void HoldLeashToOwed(TabState state) =>
        state.LeashOwedSeconds = Math.Clamp(state.LeashOwedSeconds, 0, Math.Max(0, state.BalanceSeconds));

    private static void AfterPushSettled(TabState state)
    {
        HoldLeashToOwed(state);
        if (!state.LeashCutHeld) return;
        // The push that was on the wire at the cut landed (or counts as landed): its leash part stands.
        state.LeashCutHeld = false;
        state.LeashOwedSeconds = 0;
    }

    /// <summary>How many times <paramref name="eventId"/> booked on this local day.</summary>
    public static int UsesToday(TabState state, string eventId, DateTime localNow) =>
        SameBudgetDay(state.UsesDay, DayKey(localNow)) && state.Uses != null && state.Uses.TryGetValue(eventId, out var n) ? Math.Max(0, n) : 0;

    /// <summary>Whether a row with a daily use cap may book once more today. Rows with no cap always may.</summary>
    public static bool UseLeft(TabState state, string eventId, DateTime localNow) =>
        TabPrices.DailyMaxUses(eventId) is not { } max || UsesToday(state, eventId, localNow) < max;

    /// <summary>Count one booking of a capped row. Call only after it actually booked.</summary>
    public static void NoteUse(TabState state, string eventId, DateTime localNow)
    {
        if (TabPrices.DailyMaxUses(eventId) == null) return;
        var today = DayKey(localNow);
        if (!SameBudgetDay(state.UsesDay, today) || state.Uses == null) { state.UsesDay = today; state.Uses = new Dictionary<string, int>(StringComparer.Ordinal); }
        state.Uses[eventId] = UsesToday(state, eventId, localNow) + 1;
    }

    /// <summary>What went to the lock on this local day, landed or in doubt.</summary>
    public static int PushedToday(TabState state, DateTime localNow) =>
        SameBudgetDay(state.PushDay, DayKey(localNow)) ? Math.Max(0, state.PushDaySeconds) : 0;

    private static void NotePushed(TabState state, string day, int seconds)
    {
        if (!SameBudgetDay(state.PushDay, day)) { state.PushDay = day; state.PushDaySeconds = 0; }
        state.PushDaySeconds += Math.Max(0, seconds);
    }

    /// <summary>
    /// A tab read off disk is not trusted: it is a plain file anyone (or a bug) can write. Before
    /// anything is planned from it, the balance is held to the backlog limit, a doubt to one day,
    /// and every counter to a sign that means something. Every clamp goes the player's way.
    /// Returns true when something had to change.
    /// </summary>
    public static bool Sanitise(TabState state, TabLimits limits)
    {
        var parkedBefore = state.ParkedCreditSeconds;
        var leashBefore = state.LeashOwedSeconds;
        var before = (state.BalanceSeconds, state.PendingSeconds, state.PushedNetSeconds, state.DayAddedSeconds, state.DayCreditSeconds, state.PushDaySeconds, state.RemoteDaySeconds, state.ForgivableSeconds);
        state.BalanceSeconds = Math.Min(state.BalanceSeconds, limits.BacklogSeconds);
        state.BalanceSeconds = Math.Max(state.BalanceSeconds, -Math.Max(0, state.PushedNetSeconds));
        state.PendingSeconds = Math.Clamp(state.PendingSeconds, 0, TabLimits.MaxDailySeconds);
        state.PendingCatchUpSeconds = Math.Clamp(state.PendingCatchUpSeconds, 0, state.PendingSeconds);
        state.PushedNetSeconds = Math.Max(0, state.PushedNetSeconds);
        // Counters that only ever hold time back may read high, never low.
        state.DayAddedSeconds = Math.Max(0, state.DayAddedSeconds);
        // A credit counter reading high hands out room. A credit can never be bigger than what was
        // on the tab plus what CCP put on the lock, so that is as high as it may read.
        state.DayCreditSeconds = (int)Math.Clamp((long)state.DayCreditSeconds, 0,
            (long)state.DayAddedSeconds + Math.Max(0, state.PushedNetSeconds));
        state.PushDaySeconds = Math.Max(0, state.PushDaySeconds);
        state.RemoteDaySeconds = Math.Max(0, state.RemoteDaySeconds);
        state.ForgivableSeconds = Math.Max(0, state.ForgivableSeconds);
        // Set-aside credit counts against the floor like any other credit.
        state.ParkedCreditSeconds = Math.Clamp(state.ParkedCreditSeconds, 0,
            Math.Max(0, state.PushedNetSeconds + Math.Min(0, state.BalanceSeconds)));
        Unpark(state);
        state.LeashOwedSeconds = Math.Clamp(state.LeashOwedSeconds, 0, TabLimits.MaxBacklogSeconds);
        state.Entries ??= new List<TabEntry>();
        return parkedBefore != state.ParkedCreditSeconds || leashBefore != state.LeashOwedSeconds
            || before != (state.BalanceSeconds, state.PendingSeconds, state.PushedNetSeconds, state.DayAddedSeconds, state.DayCreditSeconds, state.PushDaySeconds, state.RemoteDaySeconds, state.ForgivableSeconds);
    }

    /// <summary>"+0:30", "-10:00", "+1:05:00". The number that flashes when a price lands, and the
    /// figures on the bill. Plain hyphen, never a typographic minus.</summary>
    public static string Format(int seconds, bool signed = true)
    {
        var abs = Math.Abs((long)seconds);
        var body = abs >= 6000
            ? $"{abs / 3600}:{abs / 60 % 60:00}:{abs % 60:00}"
            : $"{abs / 60}:{abs % 60:00}";
        if (!signed) return body;
        return (seconds < 0 ? "-" : "+") + body;
    }

    private static void RollDay(TabState state, DateTime localNow)
    {
        var today = DayKey(localNow);
        if (SameBudgetDay(state.Day, today)) return;
        state.Day = today;
        state.DayAddedSeconds = 0;
        state.DayCreditSeconds = 0;
    }

    private static void Record(TabState state, string eventId, int applied, DateTime nowUtc, DateTime runStartUtc)
    {
        var last = state.Entries.Count > 0 ? state.Entries[^1] : null;
        if (last != null && last.EventId == eventId && last.AtUtc >= runStartUtc
            && Math.Sign(last.Seconds) == Math.Sign(applied))
        {
            last.Seconds += applied;
            last.Count++;
            return;
        }
        state.Entries.Add(new TabEntry { AtUtc = nowUtc, EventId = eventId, Seconds = applied, Count = 1 });
        if (state.Entries.Count > MaxEntries)
            state.Entries.RemoveRange(0, state.Entries.Count - MaxEntries);
    }
}

/// <summary>The player's two limits, clamped to a range nobody can argue with: a day of
/// 15:00 to 24 hours, a backlog of 1 to 48 hours and never under the day's own limit. The day
/// went from 12 to 24 hours with the one-day price row (owner, 2026-11-05); defaults stay.</summary>
public readonly record struct TabLimits(int DailySeconds, int BacklogSeconds)
{
    public const int MinDailySeconds = 15 * 60;
    public const int MaxDailySeconds = 24 * 60 * 60;
    public const int MinBacklogSeconds = 60 * 60;
    public const int MaxBacklogSeconds = 48 * 60 * 60;

    public static TabLimits Default => new(CircesTab.DailyCapSeconds, CircesTab.BacklogCapSeconds);

    public static TabLimits FromMinutes(int dailyMinutes, int backlogMinutes)
    {
        var daily = Math.Clamp((long)dailyMinutes * 60, MinDailySeconds, MaxDailySeconds);
        var backlog = Math.Clamp((long)backlogMinutes * 60, Math.Max(MinBacklogSeconds, daily), MaxBacklogSeconds);
        return new((int)daily, (int)backlog);
    }
}
