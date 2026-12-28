using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serilog;

namespace ConditioningControlPanel.Services;

/// <summary>Local progress by stable slot, so an activity can change without losing credit.</summary>
public sealed class DiscoveryBook
{
    private const int ChapterSize = 6, Slots = 30;
    private readonly object _gate = new();
    private readonly string _path;
    private readonly HashSet<string> _unreadable = [];
    private readonly State _state;

    private sealed class State
    {
        public required bool[] Done { get; init; }
        public required int[] Preferences { get; init; }
        public int Pick { get; set; } = -1;
        public bool Hidden { get; set; }
        public bool Recognized { get; set; }
        public int Gates { get; set; }
        public DateOnly Day { get; set; }
        public int Owed { get; set; }
        public int Claimed { get; set; }
        public bool Paying { get; set; }
        public bool KeepOnHome { get; set; }
        /// <summary>Signed-out steps on their way to an account, by its file name.</summary>
        public Dictionary<string, int>? Heirs { get; set; }
    }

    private DiscoveryBook(string path)
    {
        _path = path;
        _state = (string.IsNullOrWhiteSpace(path) ? null : Read(path) ?? Read(path + ".bak"))
            ?? new State { Done = new bool[Slots], Preferences = new int[Slots] };
    }

    public static DiscoveryBook Load(string path) => new(path);
    public bool Hidden
    {
        get { lock (_gate) return _state.Hidden; }
        set { lock (_gate) { _state.Hidden = value; Save(); } }
    }

    /// <summary>Whether Home shows the panel. It gives its place back once all thirty are done, until the player
    /// asks for it again (ccp-bugs #2020).</summary>
    public bool OnHome
    {
        get { lock (_gate) return !_state.Hidden && (_state.KeepOnHome || _state.Done.Any(done => !done)); }
        set { lock (_gate) { (_state.Hidden, _state.KeepOnHome) = (!value, value); Save(); } }
    }

    public void OnFirstVisit(Action recognize)
    {
        lock (_gate)
        {
            if (_state.Recognized) return;
            recognize();
            _state.Recognized = true;
            Save();
        }
    }
    public int Count { get { lock (_gate) return _state.Done.Count(done => done); } }
    private static bool Valid(int slot) => slot is >= 0 and < Slots;

    public bool IsComplete(int slot)
    {
        lock (_gate) return Valid(slot) && _state.Done[slot];
    }

    public bool IsChapterComplete(int chapterIndex)
    {
        lock (_gate) return chapterIndex >= 0 && chapterIndex < Slots / ChapterSize
            && !_state.Done.AsSpan(chapterIndex * ChapterSize, ChapterSize).Contains(false);
    }

    /// <summary>The furthest finished chapter whose gate has not opened on screen yet, or -1.</summary>
    public int NextGate()
    {
        lock (_gate)
        {
            for (int i = Slots / ChapterSize - 1; i >= 0; i--)
                if ((_state.Gates & (1 << i)) == 0 && IsChapterComplete(i)) return i;
            return -1;
        }
    }

    /// <summary>Opens a gate and every finished one before it, so older progress plays one ceremony and not five.</summary>
    public void OpenGate(int chapterIndex)
    {
        lock (_gate)
        {
            if (!IsChapterComplete(chapterIndex) || (_state.Gates & (1 << chapterIndex)) != 0) return;
            for (int i = 0; i <= chapterIndex; i++)
                if (IsChapterComplete(i)) _state.Gates |= 1 << i;
            Save();
        }
    }

    public bool Complete(int slot)
    {
        lock (_gate)
        {
            if (!Valid(slot) || _state.Done[slot]) return false;
            _state.Done[slot] = true;
            Save();
            return true;
        }
    }

    // ---- Sparkles on a real account. The server pays; this only remembers what it said and what is still to be sent.

    /// <summary>The server pays for steps (it answered so last time).</summary>
    public bool Paying { get { lock (_gate) return _state.Paying; } }
    public bool IsClaimed(int slot) { lock (_gate) return Valid(slot) && (_state.Claimed & (1 << slot)) != 0; }
    public bool IsOwed(int slot) { lock (_gate) return Valid(slot) && (_state.Owed & (1 << slot)) != 0; }
    public int[] Owed { get { lock (_gate) return [.. Enumerable.Range(0, Slots).Where(IsOwed)]; } }

    /// <summary>A step was done and is to be paid. Kept until the server says it was, across restarts.</summary>
    public void Owe(int slot)
    {
        lock (_gate)
        {
            if (!Valid(slot) || IsClaimed(slot) || IsOwed(slot)) return;
            _state.Owed |= 1 << slot;
            Save();
        }
    }

    /// <summary>What the server says it has paid replaces what this PC thought.</summary>
    public void Settle(IEnumerable<int> claimed)
    {
        lock (_gate)
        {
            int mask = claimed.Where(Valid).Aggregate(0, (all, slot) => all | 1 << slot);
            if (_state.Paying && _state.Claimed == mask && (_state.Owed & mask) == 0) return;
            // Paid once and gone from the list: an older copy of the account was written back over it. Ask again.
            _state.Owed = (_state.Owed | _state.Claimed) & ~mask;
            (_state.Paying, _state.Claimed) = (true, mask);
            Save();
        }
    }

    /// <summary>Whether the server pays now. What is owed stays owed.</summary>
    public void SetPaying(bool paying)
    {
        lock (_gate)
        {
            if (_state.Paying == paying) return;
            _state.Paying = paying;
            Save();
        }
    }

    /// <summary>Steps done while signed out go to the first account that signs in, once.</summary>
    public void TakeOver(DiscoveryBook signedOut)
    {
        lock (signedOut._gate)
        {
            var from = signedOut._state;
            string heir = Path.GetFileName(_path);
            var heirs = from.Heirs ??= [];
            int mine = from.Owed & ~heirs.Where(x => x.Key != heir).Aggregate(0, (all, x) => all | x.Value);
            if (mine == 0) return;
            // The name is on disk before anything is copied, so a crash in between cannot hand them to a second account.
            heirs[heir] = mine;
            if (!signedOut.Save()) return;
            lock (_gate)
            {
                for (int i = 0; i < Slots; i++) _state.Done[i] |= (mine & (1 << i)) != 0;
                _state.Owed |= mine & ~_state.Claimed;
                if (!Save()) return; // still under this name, so the next start tries again
            }
            from.Claimed |= mine;
            from.Owed &= ~mine;
            heirs.Remove(heir);
            signedOut.Save();
        }
    }

    /// <summary>One file per account under <see cref="CorePaths.UserData"/>; signed out has its own.</summary>
    public static string PathFor(string? account) => Path.Combine(CorePaths.UserData, "discoveries",
        (string.IsNullOrEmpty(account) ? "local" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account)))) + ".json");

    /// <summary>The account was merged into another: what was done and is still to be paid goes along.</summary>
    public static void Merge(string? from, string into)
    {
        if (string.IsNullOrEmpty(from) || from == into || !File.Exists(PathFor(from))) return;
        DiscoveryBook old = Load(PathFor(from)), book = Load(PathFor(into));
        lock (old._gate)
        lock (book._gate)
        {
            for (int i = 0; i < Slots; i++)
            {
                book._state.Done[i] |= old._state.Done[i];
                if (book._state.Preferences[i] == 0) book._state.Preferences[i] = old._state.Preferences[i];
            }
            book._state.Gates |= old._state.Gates;
            book._state.Recognized |= old._state.Recognized;
            book._state.Hidden |= old._state.Hidden;
            book._state.KeepOnHome |= old._state.KeepOnHome;
            book._state.Paying |= old._state.Paying;
            book._state.Claimed |= old._state.Claimed;
            book._state.Owed = (book._state.Owed | old._state.Owed) & ~book._state.Claimed;
            book.Save();
        }
    }

    public int Preference(int slot)
    {
        lock (_gate) return Valid(slot) ? _state.Preferences[slot] : 0;
    }

    public void RememberPreference(int slot, bool liked)
    {
        lock (_gate)
        {
            int value = liked ? 1 : -1;
            if (!Valid(slot) || _state.Preferences[slot] == value) return;
            _state.Preferences[slot] = value;
            Save();
        }
    }

    public int Recommend(DateTime today, Func<int, bool> eligible) => Choose(today, eligible, false);
    public void Swap(DateTime today, Func<int, bool> eligible) => Choose(today, eligible, true);

    private int Choose(DateTime today, Func<int, bool> eligible, bool swap)
    {
        lock (_gate)
        {
            bool Available(int i) => !_state.Done[i] && eligible(i);
            int First(int from, int end)
            {
                for (int i = from; i < end; i++)
                    if (Available(i)) return i;
                return -1;
            }

            var day = DateOnly.FromDateTime(today);
            int current = _state.Pick;
            bool keep = Valid(current) && Available(current);
            if (keep && !swap && day == _state.Day) return current;

            // A new day nudges within the first available chapter. Explicit swaps can go farther.
            int next = First(0, Slots);
            if (keep && (swap || current / ChapterSize == next / ChapterSize))
            {
                int end = swap ? Slots : (current / ChapterSize + 1) * ChapterSize;
                int later = First(current + 1, end);
                if (later >= 0) next = later;
            }

            if (next != current || (next >= 0 && day != _state.Day))
            {
                _state.Pick = next;
                _state.Day = day;
                Save();
            }
            return next;
        }
    }

    private State? Read(string path)
    {
        try
        {
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(path));
            if (state?.Done is { Length: Slots } && state.Preferences is { Length: Slots }
                && state.Preferences.All(v => v is >= -1 and <= 1)) return state;
            throw new JsonException("Invalid discovery progress");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex)
        {
            _unreadable.Add(path);
            Log.Warning(ex, "Unable to load discovery progress");
        }
        return null;
    }

    private bool Save()
    {
        if (string.IsNullOrWhiteSpace(_path)) return true;
        try
        {
            var json = JsonSerializer.Serialize(_state);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            foreach (var path in new[] { _path, _path + ".bak" })
            {
                if (_unreadable.Contains(path) && File.Exists(path))
                    File.Copy(path, path + $".damaged-{Guid.NewGuid():N}");
                LocalFileSafety.Replace(path, temp => File.WriteAllText(temp, json));
                _unreadable.Remove(path);
            }
            return true;
        }
        catch (Exception ex) { Log.Warning(ex, "Unable to save discovery progress"); return false; }
    }
}
