using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    private void Save()
    {
        if (string.IsNullOrWhiteSpace(_path)) return;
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
        }
        catch (Exception ex) { Log.Warning(ex, "Unable to save discovery progress"); }
    }
}
