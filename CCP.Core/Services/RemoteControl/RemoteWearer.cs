using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ConditioningControlPanel.Services.Remote
{
    /// <summary>
    /// The Avalonia head's side of <see cref="RemoteHoldings"/> (owner, 2026-10-22; main 4adc4c476 +
    /// 2a712d9da): WPF RemoteControlService.V2 TakeWearerSnapshot / NoteRemoteWrite / HandBackStrictLock /
    /// HandBackWearerVisuals / DropWearerSnapshot and RemoteControlService.ReleaseRemoteSafetyState, for Core
    /// <see cref="RemoteRelay"/> and <see cref="RemoteCommands"/>. One relay per app, so one session here.
    ///
    /// <para>Every end path (the controller leaves, the session ends, a leash cut, a controller's panic)
    /// hands the wearer's own strict lock back: one the controller switched on goes off, one the wearer set
    /// stays, one a running Lockdown forced stays on and Lockdown's record is corrected instead. The panic
    /// key comes back on, except while a running Lockdown holds it off (its own end restores it). Never
    /// a blanket "strict off" any more. On disk while a session runs, so a crash heals at the next launch
    /// (<see cref="HealOnLaunch"/>, after Lockdown's own recovery).</para>
    /// </summary>
    public static class RemoteWearer
    {
        private static readonly object Gate = new();
        private static RemoteHoldings? _holdings;

        /// <summary>Row B146 (H7, point 11): slots handed back (freed in memory at once) whose settings save has not
        /// reached disk yet, each with the save number issued right after the member's value went back in memory. Every
        /// record write writes them as STILL HELD until a save issued later reached disk, so a crash in between heals.</summary>
        private static readonly Dictionary<RemoteHeld, Unconfirmed> _unconfirmed = new();

        private sealed record Unconfirmed(RemoteHoldings.Slot Slot, SettingsService Service, long After);

        /// <summary>Row B146 (point 13): the record could not be read at launch. For the rest of the run nothing writes
        /// or deletes it and a controller's Strict Lock ON is refused; the first launch that can read it heals.</summary>
        private static bool _unread;

        /// <summary>For tests: the unread state; restore what you found.</summary>
        internal static bool UnreadRecord { get { lock (Gate) return _unread; } set { lock (Gate) _unread = value; } }

        /// <summary>For tests, a crash: the memory of a fresh process (nothing held, nothing unconfirmed, the record
        /// readable), every file left as it is.</summary>
        internal static void ForgetForTests() { lock (Gate) { _holdings = null; _unconfirmed.Clear(); _unread = false; } }

        private static RemoteHoldings.Slot Copy(RemoteHoldings.Slot s) => new() { Own = s.Own, Written = s.Written, Last = s.Last };

        /// <summary>Under <see cref="Gate"/>: the slots the controller holds now, copied before a hand-back frees them.</summary>
        private static List<(RemoteHeld Field, RemoteHoldings.Slot Slot)> HeldNow(Func<RemoteHeld, bool> which) =>
            _holdings == null ? new() : _holdings.Slots.Where(kv => kv.Value.Written && which(kv.Key)).Select(kv => (kv.Key, Copy(kv.Value))).ToList();

        /// <summary>Under <see cref="Gate"/>, right after the member's values went back in memory: the handed-back slots
        /// stay in the record until a save issued from now on reaches disk.</summary>
        private static void KeepUnconfirmed(List<(RemoteHeld Field, RemoteHoldings.Slot Slot)> handedBack)
        {
            if (handedBack.Count == 0 || CoreSettings.Service is not { } settings) return;
            var after = settings.IssuedSaveSequence;
            foreach (var (field, slot) in handedBack) _unconfirmed[field] = new Unconfirmed(slot, settings, after);
        }

        /// <summary>
        /// Under <see cref="Gate"/>: writes the record, the slots held in memory plus every unconfirmed hand-back as still
        /// held, and hands the keeper of B144 a JSON snapshot of the record without them (point 12: taken here, under the
        /// gate; the keeper never takes the gate), written in its place, or the record removed when nothing is held, by
        /// the first save issued after the hand-back that reaches disk. True when the record reached disk.
        /// </summary>
        private static bool WriteRecordLocked()
        {
            if (_unread) return false;
            var dir = Dir();
            var current = CoreSettings.Service;
            foreach (var field in _unconfirmed.Where(kv => !ReferenceEquals(kv.Value.Service, current)
                         || kv.Value.Service.LastWrittenSaveSequence > kv.Value.After).Select(kv => kv.Key).ToList())
                _unconfirmed.Remove(field);
            if (_unconfirmed.Count == 0)
            {
                if (_holdings != null) return RemoteHoldings.Save(dir, _holdings);
                RemoteHoldings.Clear(dir);
                return true;
            }
            var onDisk = new RemoteHoldings { At = _holdings?.At ?? DateTime.UtcNow.Ticks };
            if (_holdings != null) foreach (var kv in _holdings.Slots) onDisk.Slots[kv.Key] = Copy(kv.Value);
            foreach (var kv in _unconfirmed)
                if (!onDisk.Slots.TryGetValue(kv.Key, out var mine) || !mine.Written) onDisk.Slots[kv.Key] = Copy(kv.Value.Slot);
            if (!RemoteHoldings.Save(dir, onDisk)) return false;
            var path = Path.Combine(dir, RemoteHoldings.FileName);
            var final = _holdings?.ToJson();
            KeptRecord.RemoveAfterSave(path, current!, _unconfirmed.Values.Max(u => u.After),
                final == null ? null : () => RemoteHoldings.WriteNow(path, final));
            return true;
        }

        /// <summary>Where remote_restore.json lives. Tests swap it.</summary>
        internal static Func<string> Dir = () => CorePaths.UserData;

        private static LockdownService? Lockdown => LockdownService.Current;
        private static bool LockdownActive => Lockdown?.IsActive == true;

        /// <summary>True while a session's snapshot is held.</summary>
        public static bool Holding { get { lock (Gate) return _holdings != null; } }

        /// <summary>The wearer's own value for a field a controller may hold (<see cref="RemoteHoldings.OwnFor"/>);
        /// <paramref name="current"/> when no session is held. Hands nothing back.</summary>
        public static int OwnValue(RemoteHeld field, int current)
        {
            lock (Gate) return _holdings?.OwnFor(field, current) ?? current;
        }

        /// <summary>Row B145 (point 10): the Strict Lock value a controller last wrote while it still holds that slot,
        /// otherwise null. A Lockdown that forced Strict Lock puts this back at its end, as it did when it recorded the
        /// live value; the session's own hand-back then gives the member's value back. Never throws.</summary>
        internal static bool? ControllerStrictLock()
        {
            try
            {
                lock (Gate)
                    return _holdings != null && _holdings.Slots.TryGetValue(RemoteHeld.StrictLock, out var slot) && slot.Written
                        ? slot.Last != 0 : null;
            }
            catch (Exception ex) { Serilog.Log.Debug(ex, "[RemoteControl] controller strict value"); return null; }
        }

        // Row B145: the Lockdown's recorded value only when the Lockdown forced Strict Lock.
        private static int StrictBefore(Models.AppSettings s) =>
            RemoteHoldings.StrictBefore(s.StrictLockEnabled, LockdownActive, Lockdown?.ForcedStrictLock == true,
                Lockdown?.RecordedStrictLock == true);

        /// <summary>Session start. While a Lockdown runs, its recorded strict lock is the wearer's own.</summary>
        public static void Take()
        {
            var s = CoreSettings.Current;
            lock (Gate)
            {
                _holdings = RemoteHoldings.Take(f => f == RemoteHeld.StrictLock ? StrictBefore(s) : RemoteHoldings.Read(s, f),
                    DateTime.UtcNow.Ticks);
                WriteRecordLocked();
            }
        }

        /// <summary>Every controller write to a held setting comes here first, before the value lands. Row B146: true
        /// when the record reached disk. A Strict Lock ON whose record did not reach disk is rolled back here (H8) and the
        /// caller refuses it; every other write lands as before (a switch-off always lands, H6).</summary>
        public static bool NoteWrite(RemoteHeld field, int after)
        {
            var s = CoreSettings.Current;
            lock (Gate)
            {
                if (_holdings == null) return true;
                var before = field == RemoteHeld.StrictLock ? StrictBefore(s) : RemoteHoldings.Read(s, field);
                var had = _holdings.Slots.TryGetValue(field, out var old) ? Copy(old) : null;
                _holdings.NoteWrite(field, before, after);
                if (WriteRecordLocked()) return true;
                if (field == RemoteHeld.StrictLock && after != 0)
                {
                    if (had == null) _holdings.Slots.Remove(field); else _holdings.Slots[field] = had;
                    Serilog.Log.Warning("[RemoteControl] The hand-back record did not reach disk; the controller's Strict Lock is refused");
                }
                return false;
            }
        }

        /// <summary>WPF ReleaseRemoteSafetyState: the strict lock goes back to the wearer's own (a running
        /// Lockdown keeps the one it forced), the panic key comes back on unless a running Lockdown holds it
        /// off. Saves and resyncs the panic UI when anything moved. Returns true when it did.</summary>
        public static bool ReleaseSafetyState()
        {
            var s = CoreSettings.Current;
            var changed = false;
            Exception? first = null;
            try
            {
                lock (Gate)
                {
                    if (_holdings != null && _holdings.Holds(RemoteHeld.StrictLock))
                    {
                        var ld = Lockdown;
                        var held = HeldNow(f => f == RemoteHeld.StrictLock);
                        var back = _holdings.HandBackStrict(s.StrictLockEnabled, LockdownActive,
                            ld?.ForcedStrictLock == true, ld?.RecordedStrictLock == true);
                        // Row B146: the member's value live first, then the record (point 11: still held until a save of
                        // that value reached disk); the save itself is the ordinary debounced one below.
                        // Row C62: a Strict Lock subscriber that throws (the value has landed) still leaves the mark and
                        // the record, so the drop never deletes the record with the controller's value on disk.
                        try
                        {
                            if (back.Live is bool live) { changed = true; s.StrictLockEnabled = live; }
                            if (back.LockdownRecorded is bool recorded) ld?.CorrectRecordedStrictLock(recorded);
                        }
                        finally
                        {
                            KeepUnconfirmed(held);
                            WriteRecordLocked();
                        }
                    }
                }
            }
            catch (Exception ex) { first = ex; changed = true; }   // row C67 b: the save and the repaint below still run
            finally
            {
                // A controller can never switch the panic key off on this head (RemoteCommandGate), so the only
                // question is whether a running Lockdown holds it off. Row C62: also after a throw above.
                try
                {
                    if (RemoteHoldings.TurnsPanicBackOn(s.PanicKeyEnabled, remoteDisabledPanic: false,
                            LockdownActive, Lockdown?.DisabledPanicKey == true))
                    {
                        changed = true;
                        s.PanicKeyEnabled = true;
                    }
                }
                catch (Exception ex) { first ??= ex; changed = true; }
            }
            if (!changed) return false;
            try { CoreSettings.Save(); } catch (Exception ex) { first ??= ex; }
            try { LockdownService.PanicKeyUiSync?.Invoke(); } catch (Exception ex) { Serilog.Log.Debug(ex, "[RemoteControl] panic UI sync"); }
            Serilog.Log.Information("[RemoteControl] Remote end: the wearer's own strict lock back, panic key per the Lockdown rule");
            if (first != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
            return true;
        }

        /// <summary>WPF HandBackWearerVisuals: spiral, pink, their opacities and Melt go back to the wearer's
        /// own where they still hold what the controller wrote. Saves when anything moved.</summary>
        public static int HandBackAllButStrict(bool playerStopped = false)
        {
            var s = CoreSettings.Current;
            int n = 0;
            Exception? first = null;
            var brainDrainBefore = s.BrainDrainEnabled;
            lock (Gate)
            {
                if (_holdings is not { } holdings) return 0;
                var held = HeldNow(f => f != RemoteHeld.StrictLock);
                try { n = holdings.HandBackAllButStrict(s); }
                catch (Exception ex) { first = ex; }   // row C67 b: the player's match and the save below still run
                finally
                {
                    // Row C62: also when a subscriber threw, every field freed here stays in the record until a save
                    // of the member's value reached disk.
                    KeepUnconfirmed(held.Where(h => !holdings.Holds(h.Field)).ToList());
                    WriteRecordLocked();
                }
            }
            try
            {
                if (!playerStopped && brainDrainBefore != s.BrainDrainEnabled)
                {
                    if (s.BrainDrainEnabled) CoreEngine.StartBrainDrain?.Invoke();
                    else CoreEngine.StopBrainDrain?.Invoke();
                }
            }
            catch (Exception ex) { first ??= ex; }
            if (n > 0 || first != null)
            {
                try { CoreSettings.Save(); } catch (Exception ex) { first ??= ex; }
                Serilog.Log.Information("[RemoteControl] Handed back {Count} of the wearer's own settings", n);
            }
            if (first != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
            return n;
        }

        /// <summary>The session is over: nothing is held any more and the recovery file goes. Row B146: a hand-back not
        /// confirmed yet keeps the record (its slots only) until a later save reaches disk; an unread record is left.</summary>
        public static void Drop()
        {
            lock (Gate)
            {
                // Row B213: a hand-back that threw left slots still written; the record stays as it is on disk, so the
                // next launch heals them too.
                if (_holdings?.Slots.Values.Any(v => v.Written) == true)
                {
                    _holdings = null;
                    Serilog.Log.Warning("[RemoteControl] Session dropped with values still held; the hand-back record stays for the next launch");
                    return;
                }
                _holdings = null;
                WriteRecordLocked();
            }
        }

        /// <summary>Launch, after <see cref="LockdownService.RecoverIfNeeded"/>: the app died with a
        /// controller's values in the settings. Saves when anything moved, except after a record it could not read
        /// (three tries): then Strict Lock goes off in memory only and the record stays for the next launch. Returns the
        /// count.</summary>
        public static int HealOnLaunch()
        {
            // Row B144: the file goes with the first save after the heal that reaches disk, never before (KeptRecord).
            if (CoreSettings.Service is not { } settings) return RemoteHoldings.HealOnLaunch(Dir(), CoreSettings.Current);
            var healed = RemoteHoldings.HealForWearer(Dir(), settings);
            lock (Gate)
            {
                // Row B146 (point 13): an unread record is left alone for the whole run.
                _unread = healed.Unread;
                // The healed slots are hand-backs like any other: a session started before the heal's values reached disk
                // writes them as still held (point 11).
                if (healed.HandedBack != null)
                    foreach (var kv in healed.HandedBack.Slots.Where(kv => kv.Value.Written))
                        _unconfirmed[kv.Key] = new Unconfirmed(Copy(kv.Value), settings, healed.After);
            }
            return healed.Count;
        }
    }
}
