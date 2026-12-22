using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ConditioningControlPanel.Models;
using Newtonsoft.Json;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs;

/// <summary>One history for the working card and the local shelf. Pictures, names and
/// sharing preferences are never part of a snapshot. Only the dialog's Save writes.</summary>
internal sealed class ProfileStudioDraft
{
    internal const int Capacity = 6;
    private readonly string? _file;
    private readonly List<(ProfileCosmetics Card, ProfileCosmetics[] Shelf, ProfileCosmetics? Recovery)> _history = new();
    private ProfileCosmetics[] _initial = Array.Empty<ProfileCosmetics>();
    private Guid? _recoveryVersion;
    private int _index = -1;

    internal ProfileCosmetics[] Shelf { get; private set; } = Array.Empty<ProfileCosmetics>();
    internal ProfileCosmetics? Recovery { get; private set; }
    internal bool CanUndo => _index > 0;
    internal bool CanRedo => _index + 1 < _history.Count;

    internal static string FileFor(string root, string? account)
    {
        var key = string.IsNullOrEmpty(account) ? "offline"
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account)));
        return Path.Combine(root, "profile-looks", key + ".json");
    }

    internal ProfileStudioDraft(string? file) => _file = file;

    internal void Load(Func<ProfileCosmetics, ProfileCosmetics> validate)
    {
        if (_file == null) return;
        Recovery = null;
        _recoveryVersion = null;
        try
        {
            if (ProfileStudioRecovery.Read(_file) is { } saved)
            {
                Recovery = validate(saved.Look);
                _recoveryVersion = saved.Version;
            }
        }
        catch (Exception ex) { Log.Warning(ex, "Could not read the previous Profile Studio edit"); }
        if (!File.Exists(_file)) return;
        if (new FileInfo(_file).Length > 256 * 1024) throw new InvalidDataException();
        var cards = JsonConvert.DeserializeObject<ProfileCosmetics?[]>(File.ReadAllText(_file));
        _initial = Shelf = (cards ?? Array.Empty<ProfileCosmetics?>()).OfType<ProfileCosmetics>()
            .Take(Capacity).Select(validate).ToArray();
    }

    internal bool CanStore(ProfileCosmetics card) =>
        Shelf.Length < Capacity && !Shelf.Any(c => Equal(c, card));

    internal void Store(ProfileCosmetics card)
    {
        if (CanStore(card)) Shelf = Shelf.Append(card.Clone()).ToArray();
    }

    internal void Remove(int slot) => Shelf = Shelf.Where((_, i) => i != slot).ToArray();
    internal void RemoveRecovery() => Recovery = null;

    internal void Save()
    {
        if (_file == null) return;
        if (!ReferenceEquals(Shelf, _initial))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var temp = _file + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(Shelf));
            File.Move(temp, _file, overwrite: true);
            _initial = Shelf;
        }
        if (Recovery == null && _recoveryVersion is { } version)
        {
            ProfileStudioRecovery.Remove(_file, version);
            _recoveryVersion = null;
        }
    }

    private static bool Equal(ProfileCosmetics a, ProfileCosmetics b) =>
        JsonConvert.SerializeObject(a) == JsonConvert.SerializeObject(b);

    internal bool Record(ProfileCosmetics card)
    {
        if (_index >= 0 && ReferenceEquals(Shelf, _history[_index].Shelf)
            && ReferenceEquals(Recovery, _history[_index].Recovery)
            && Equal(card, _history[_index].Card)) return false;
        if (CanRedo) _history.RemoveRange(_index + 1, _history.Count - _index - 1);
        if (_history.Count >= 64) _history.RemoveAt(0);
        _history.Add((card.Clone(), Shelf, Recovery));
        _index = _history.Count - 1;
        return true;
    }

    internal ProfileCosmetics Move(bool forward)
    {
        if (forward ? CanRedo : CanUndo) _index += forward ? 1 : -1;
        Shelf = _history[_index].Shelf;
        Recovery = _history[_index].Recovery;
        return _history[_index].Card.Clone();
    }
}
