using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using Newtonsoft.Json;

namespace ConditioningControlPanel.Services.Remote
{
    /// <summary>The wearer's own settings a controller can write during a Remote Control session.</summary>
    public enum RemoteHeld { StrictLock, Spiral, Pink, SpiralOpacity, PinkOpacity, BrainDrain }

    /// <summary>What the strict lock hand-back writes: the live switch and, while a Lockdown runs, the
    /// value Lockdown recorded as the wearer's own (it puts that one back when it ends). Null = leave.</summary>
    public readonly record struct StrictHandBack(bool? Live, bool? LockdownRecorded);

    /// <summary>
    /// The wearer's own values under a Remote Control session (owner, 2026-10-22). The controller's
    /// show_* / set_* / strict lock / Melt commands write into the auto-saved settings; the end of the
    /// session used to write Spiral and Pink OFF (and strict lock off) whatever the wearer had, and a
    /// crash kept the controller's values for good.
    /// <para>
    /// Taken when the session starts, kept on disk (<see cref="FileName"/>) while it runs. Each
    /// controller write records the value it replaced as the wearer's own when the controller had not
    /// written that field yet, or when the value moved since its last write (the wearer, a session or
    /// Lockdown changed it). At the end a field goes back to the wearer's own value only while it still
    /// holds what the controller wrote: anything the wearer changed afterwards stays theirs. Pure.
    /// </para>
    /// </summary>
    public sealed class RemoteHoldings
    {
        public const string FileName = "remote_restore.json";

        public sealed class Slot
        {
            public int Own { get; set; }
            public bool Written { get; set; }
            public int Last { get; set; }
        }

        public static readonly RemoteHeld[] All = (RemoteHeld[])Enum.GetValues(typeof(RemoteHeld));

        [JsonProperty("at")] public long At { get; set; }
        [JsonProperty("slots")] public Dictionary<RemoteHeld, Slot> Slots { get; set; } = new();

        /// <summary>Session start: the wearer's values as they are now.</summary>
        public static RemoteHoldings Take(Func<RemoteHeld, int> own, long atTicks)
        {
            var h = new RemoteHoldings { At = atTicks };
            foreach (var f in All) h.Slots[f] = new Slot { Own = own(f) };
            return h;
        }

        /// <summary>The controller wrote <paramref name="after"/> over <paramref name="before"/>.</summary>
        public void NoteWrite(RemoteHeld field, int before, int after)
        {
            if (!Slots.TryGetValue(field, out var s)) Slots[field] = s = new Slot { Own = before };
            if (!s.Written || before != s.Last) s.Own = before;
            s.Written = true;
            s.Last = after;
        }

        /// <summary>True when the controller wrote this field and has not handed it back yet.</summary>
        public bool Holds(RemoteHeld field) => Slots.TryGetValue(field, out var s) && s.Written;

        /// <summary>The wearer's own value for a field, read without handing it back: the recorded one while
        /// <paramref name="current"/> still holds what the controller wrote (the rule <see cref="HandBack"/>
        /// follows), otherwise <paramref name="current"/>.</summary>
        public int OwnFor(RemoteHeld field, int current) =>
            Slots.TryGetValue(field, out var s) && s.Written && current == s.Last ? s.Own : current;

        /// <summary>Hands one field back: the value to write, or null to leave it (never written by the
        /// controller, already the wearer's, or changed since the controller's last write).</summary>
        public int? HandBack(RemoteHeld field, int current)
        {
            if (!Slots.TryGetValue(field, out var s) || !s.Written) return null;
            s.Written = false;
            return current == s.Last && current != s.Own ? s.Own : null;
        }

        /// <summary>
        /// The strict lock hand-back. While a Lockdown runs it owns the live switch: a strict lock it
        /// forced stays on, and when the controller's value is what Lockdown recorded as the wearer's
        /// own (the controller switched it on before the Lockdown started), that record goes back to
        /// the wearer's real value so Lockdown's own end restores the right one.
        /// </summary>
        public StrictHandBack HandBackStrict(bool current, bool lockdownActive, bool lockdownForcedStrict, bool lockdownRecorded)
        {
            if (!Slots.TryGetValue(RemoteHeld.StrictLock, out var s) || !s.Written) return default;
            s.Written = false;
            bool own = s.Own != 0, last = s.Last != 0;
            if (!lockdownActive) return new StrictHandBack(current == last && current != own ? own : null, null);
            bool? recorded = lockdownRecorded == last && lockdownRecorded != own ? own : null;
            bool? live = !lockdownForcedStrict && current == last && current != own ? own : null;
            return new StrictHandBack(live, recorded);
        }

        /// <summary>The remote end puts the panic key back on, except while a running Lockdown holds it
        /// off: Lockdown's own end restores it (owner, 2026-10-22).</summary>
        public static bool TurnsPanicBackOn(bool panicOn, bool remoteDisabledPanic, bool lockdownActive, bool lockdownDisabledPanic)
            => (!panicOn || remoteDisabledPanic) && !(lockdownActive && lockdownDisabledPanic);

        /// <summary>A remote disable_strict_lock never turns off a strict lock a running Lockdown forced.</summary>
        public static bool RefusesStrictOff(bool lockdownActive, bool lockdownForcedStrict)
            => lockdownActive && lockdownForcedStrict;

        /// <summary>The strict value a controller write replaces: while a Lockdown runs, the one it
        /// recorded as the wearer's own (the live switch is Lockdown's).</summary>
        public static int StrictBefore(bool current, bool lockdownActive, bool lockdownRecorded)
            => (lockdownActive ? lockdownRecorded : current) ? 1 : 0;

        /// <summary>Row B145: the Lockdown's recorded value counts only while the Lockdown forced Strict Lock; a Lockdown
        /// that left Strict Lock alone does not own the live switch.</summary>
        public static int StrictBefore(bool current, bool lockdownActive, bool lockdownForcedStrict, bool lockdownRecorded)
            => (lockdownActive && lockdownForcedStrict ? lockdownRecorded : current) ? 1 : 0;

        // ---- settings mapping ----------------------------------------------------------------------

        public static int Read(AppSettings s, RemoteHeld f) => f switch
        {
            RemoteHeld.StrictLock => s.StrictLockEnabled ? 1 : 0,
            RemoteHeld.Spiral => s.SpiralEnabled ? 1 : 0,
            RemoteHeld.Pink => s.PinkFilterEnabled ? 1 : 0,
            RemoteHeld.SpiralOpacity => s.SpiralOpacity,
            RemoteHeld.PinkOpacity => s.PinkFilterOpacity,
            RemoteHeld.BrainDrain => s.BrainDrainEnabled ? 1 : 0,
            _ => 0,
        };

        public static void Write(AppSettings s, RemoteHeld f, int v)
        {
            switch (f)
            {
                case RemoteHeld.StrictLock: s.StrictLockEnabled = v != 0; break;
                case RemoteHeld.Spiral: s.SpiralEnabled = v != 0; break;
                case RemoteHeld.Pink: s.PinkFilterEnabled = v != 0; break;
                case RemoteHeld.SpiralOpacity: s.SpiralOpacity = v; break;
                case RemoteHeld.PinkOpacity: s.PinkFilterOpacity = v; break;
                case RemoteHeld.BrainDrain: s.BrainDrainEnabled = v != 0; break;
            }
        }

        /// <summary>Hands back every field except the strict lock (that one asks Lockdown first).
        /// Returns how many it wrote.</summary>
        public int HandBackAllButStrict(AppSettings s)
        {
            var n = 0;
            Exception? first = null;
            foreach (var f in All)
            {
                if (f == RemoteHeld.StrictLock) continue;
                // Row C62: a subscriber that throws on one field (a setter writes before it raises, so the value has
                // landed) never keeps the later fields from going back; the first error is rethrown after the loop.
                try { if (HandBack(f, Read(s, f)) is int v) { n++; Write(s, f, v); } }
                catch (Exception ex) { first ??= ex; }
            }
            if (first != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
            return n;
        }

        // ---- the recovery file ---------------------------------------------------------------------

        public string ToJson() => JsonConvert.SerializeObject(this, Formatting.None);

        public static RemoteHoldings? FromJson(string json) => JsonConvert.DeserializeObject<RemoteHoldings>(json);

        /// <summary>Tests make every write of the record fail (row B146); restore what you found.</summary>
        internal static bool FailWritesForTests { get; set; }

        /// <summary>Writes the record. Row B146: true when it reached disk (the caller refuses a controller's Strict Lock
        /// ON when it did not).</summary>
        public static bool Save(string dir, RemoteHoldings h)
        {
            var path = Path.Combine(dir, FileName);
            // The snapshot is taken here, by the caller's thread (under RemoteWearer's gate where it holds one); the write
            // runs under the record lock and moves the record's generation (row B144).
            var json = h.ToJson();
            return KeptRecord.Write(path, () => WriteNow(path, json));
        }

        /// <summary>The atomic write of one JSON snapshot; true when it reached disk. Never takes a lock.</summary>
        internal static bool WriteNow(string path, string json)
        {
            try
            {
                if (FailWritesForTests) throw new IOException("refused by a test");
                var tmp = path + ".tmp";
                // Flushed to the device before the move (review HB3), as the Lockdown file is: a power cut must
                // not leave an empty hand-back file.
                using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }
                File.Move(tmp, path, overwrite: true);
                return true;
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "[RemoteControl] Could not write {File}", FileName); return false; }
        }

        public static void Clear(string dir)
        {
            // Row B146: through the record lock, so an older armed rewrite never brings the record back.
            var path = Path.Combine(dir, FileName);
            KeptRecord.Write(path, () =>
            {
                try { File.Delete(path); return true; }
                catch (Exception ex) { Serilog.Log.Debug("[RemoteControl] Could not delete {File}: {E}", FileName, ex.Message); return false; }
            });
        }

        /// <summary>Launch, after Lockdown's own recovery: a file left behind means the app died with a
        /// controller's values in the settings. Hands every field back by the same rule. Returns how many
        /// fields it wrote. With no settings service to save through (the old head, which saves after this), the
        /// file goes at once, as before.</summary>
        public static int HealOnLaunch(string dir, AppSettings? current) => Heal(dir, current, null).Count;

        /// <summary>
        /// <see cref="HealOnLaunch(string, AppSettings?)"/> against a settings service (the new app). Row B144: the
        /// healed values are put back in memory, the file is handed to <see cref="KeptRecord"/> and the save is tried;
        /// the file goes with the first save issued after the heal that reaches disk, never on a timer (a kept record
        /// is never laid over later choices, because any later choice that reached disk is such a save).
        /// </summary>
        internal static int HealOnLaunch(string dir, SettingsService settings) => Heal(dir, settings.Current, settings).Count;

        /// <summary>What a launch heal did. <see cref="Unread"/>: the record could not be read after three tries (row
        /// B146, point 13). <see cref="HandedBack"/>: the record as read, its held slots still unconfirmed until a save
        /// issued after <see cref="After"/> reaches disk.</summary>
        internal readonly record struct HealResult(int Count, bool Unread, RemoteHoldings? HandedBack, long After);

        /// <summary>The time between the three reads of the record at launch (row B146).</summary>
        internal static readonly TimeSpan ReadRetryGap = TimeSpan.FromMilliseconds(100);

        internal static HealResult HealForWearer(string dir, SettingsService settings) => Heal(dir, settings.Current, settings);

        private static HealResult Heal(string dir, AppSettings? current, SettingsService? settings)
        {
            var path = Path.Combine(dir, FileName);
            if (current == null || !File.Exists(path)) return default;
            var notHere = false;   // the file is handed to KeptRecord, or left for the next launch (C13)
            try
            {
                // Row C13: a file that cannot be READ (a sharing lock, an antivirus scan, access denied) is left for the next
                // launch; only a file that was read and cannot be parsed takes the fail-open path below. Row B146 (point
                // 13): the new app tries three times 100 ms apart, then runs with Strict Lock OFF in memory and leaves the
                // file alone for the whole run; the old head reads once and changes nothing, as before.
                string? text = null;
                for (var attempt = 1; text == null; attempt++)
                {
                    try { text = File.ReadAllText(path); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        if (settings != null && attempt < 3) { System.Threading.Thread.Sleep(ReadRetryGap); continue; }
                        notHere = true;
                        Serilog.Log.Warning("[RemoteControl] {File} could not be read ({Error}); left for the next launch", FileName, ex.Message);
                        if (settings == null) return default;
                        var off = current.StrictLockEnabled ? 1 : 0;
                        current.StrictLockEnabled = false;
                        return new HealResult(off, true, null, 0);
                    }
                }
                RemoteHoldings? h = null;
                try { h = FromJson(text); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "[RemoteControl] {File} could not be read", FileName); }
                var asRead = h == null ? null : FromJson(text);
                int n;
                if (h == null)
                {
                    // An empty or broken file (a power cut mid-write) still means a controller may have left Strict
                    // Lock on. Fail OPEN, as Lockdown's recovery does (LockdownExitRule.UnreadableRecovery): strict off.
                    n = current.StrictLockEnabled ? 1 : 0;
                    current.StrictLockEnabled = false;
                    Serilog.Log.Warning("[RemoteControl] {File} unreadable; Strict Lock switched off", FileName);
                }
                else
                {
                    // Row C71: a subscriber that throws on another field (its value has landed) no longer skips the Strict
                    // Lock hand-back, nor sends the record to the bin below: it counts as written, so the settings are saved
                    // and the new app keeps the record until a save of the handed-back values reaches disk.
                    var threw = false;
                    n = 0;
                    try { n = h.HandBackAllButStrict(current); }
                    catch (Exception ex) { threw = true; Serilog.Log.Warning(ex, "[RemoteControl] A handed-back setting threw; Strict Lock is still handed back"); }
                    try
                    {
                        if (h.HandBack(RemoteHeld.StrictLock, Read(current, RemoteHeld.StrictLock)) is int v)
                        {
                            n++;
                            Write(current, RemoteHeld.StrictLock, v);
                        }
                    }
                    catch (Exception ex) { threw = true; Serilog.Log.Warning(ex, "[RemoteControl] The handed-back Strict Lock threw"); }
                    if (threw) n = Math.Max(n, 1);
                }
                Serilog.Log.Information("[RemoteControl] The last remote session did not end cleanly; handed back {Count} of the wearer's settings", n);
                if (n > 0 && settings != null)
                {
                    notHere = true;
                    var after = settings.IssuedSaveSequence;
                    KeptRecord.RemoveAfterSave(path, settings, after);   // armed before the save
                    if (!settings.TrySaveImmediate())
                        Serilog.Log.Warning("[RemoteControl] The healed settings did not reach disk; {File} is kept until a save does", FileName);
                    return new HealResult(n, false, asRead, after);
                }
                return new HealResult(n, false, null, 0);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[RemoteControl] {File} could not be applied; left as is", FileName);
                return default;
            }
            finally { if (!notHere) Clear(dir); }
        }
    }
}
