using System;
using System.Collections.Generic;

namespace ConditioningControlPanel.Avalonia.Platform;

// The backend is injected so tests exercise the OSStatus rules without a real login keychain.
internal interface IMacKeychainItems
{
    (int Status, string? Value) Read(string service, string slot);
    int Update(string service, string slot, string value);
    int Add(string service, string slot, string value);
    int Delete(string service, string slot);
}

internal sealed class MacKeychain
{
    private const int Success = 0, ItemNotFound = -25300, DuplicateItem = -25299;
    private static readonly Lazy<MacKeychain> SystemStore = new(() =>
        new MacKeychain(new MacKeychainItems(), PreviewProfile.IsActive, () => Allowed));

    internal static MacKeychain Shared => SystemStore.Value;

    // Check independently of the mutable test flag in SecretStore. A sandbox or automated
    // run never reaches a native API, even when a test simulates a different platform.
    internal static bool Allowed => OperatingSystem.IsMacOS() &&
        Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is null &&
        Environment.GetEnvironmentVariable("CI") is null &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null;

    private readonly IMacKeychainItems _items;
    private readonly string _service;
    private readonly Func<bool> _allowed;
    private readonly object _gate = new();
    private readonly HashSet<string> _unknown = new(StringComparer.Ordinal);

    internal MacKeychain(IMacKeychainItems items, bool preview, Func<bool> allowed)
    {
        _items = items;
        _service = Program.AppId + "." + (preview ? PreviewProfile.FolderName : PreviewProfile.WpfFolderName);
        _allowed = allowed;
    }

    internal (bool Ok, string? Value) Read(string slot)
    {
        if (!_allowed()) return (true, null);
        lock (_gate)
        {
            try
            {
                var (status, value) = _items.Read(_service, slot);
                if (status == ItemNotFound || (status == Success && value is not null))
                {
                    _unknown.Remove(slot);
                    return (true, status == ItemNotFound ? null : value);
                }
            }
            catch { } // Framework unavailable or bad data. Never log the exception or its contents.

            // Existing settings migration treats null as a reason to store a legacy value.
            // A locked or canceled lookup must never let that overwrite a newer entry.
            _unknown.Add(slot);
            return (false, null);
        }
    }

    internal bool Write(string slot, string? value)
    {
        if (!_allowed()) return false;
        lock (_gate)
        {
            try
            {
                if (value is null)
                {
                    var deleted = _items.Delete(_service, slot);
                    if (deleted != Success && deleted != ItemNotFound) return false;
                    _unknown.Remove(slot);
                    return true;
                }

                if (_unknown.Contains(slot)) return false;
                var status = _items.Update(_service, slot, value);
                if (status != ItemNotFound) return status == Success;
                status = _items.Add(_service, slot, value);
                // Another process may have added the same slot since the update missed.
                if (status == DuplicateItem) status = _items.Update(_service, slot, value);
                return status == Success;
            }
            catch { return false; } // SecretStore keeps the session value in memory.
        }
    }
}
