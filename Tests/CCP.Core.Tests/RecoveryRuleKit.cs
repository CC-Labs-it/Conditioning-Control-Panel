using System;
using System.IO;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;

namespace CCP.Core.Tests;

/// <summary>The recovery rule's test kit (rows B144 to B146): a settings service over a file of the test's own,
/// a switch that makes its saves fail (the publish seam throws, as a scanner's lock would), and a reload of the
/// settings from disk through a FRESH service, which is the only thing these tests trust.</summary>
internal sealed class RecoveryRuleKit : IDisposable
{
    public string Dir { get; }
    public string SettingsPath => Path.Combine(Dir, "settings.json");
    public SettingsService Service { get; private set; }
    private bool _failing;

    public RecoveryRuleKit(string prefix)
    {
        Dir = Directory.CreateTempSubdirectory(prefix).FullName;
        Service = New();
    }

    private SettingsService New()
    {
        var s = new SettingsService(SettingsPath);
        s.BeforeAtomicPublishForTests = _ => { if (_failing) throw new IOException("held by a scanner (test)"); };
        return s;
    }

    /// <summary>Every later save of <see cref="Service"/> fails (true) or works again (false).</summary>
    public bool FailSaves { get => _failing; set => _failing = value; }

    /// <summary>The settings as the next launch finds them: a fresh service over the same file.</summary>
    public AppSettings Reload() => new SettingsService(SettingsPath).Current;

    /// <summary>The next launch: a fresh service over the same file becomes <see cref="Service"/>.</summary>
    public SettingsService Relaunch() => Service = New();

    /// <summary>The app dies: the running service never writes again (its pending debounced save included), and a
    /// fresh service over the same file is the next launch.</summary>
    public SettingsService Crash()
    {
        Service.SealForReset();
        return Relaunch();
    }

    public string PathOf(string name) => Path.Combine(Dir, name);

    public void Dispose()
    {
        _failing = false;
        try { Directory.Delete(Dir, true); } catch { }
    }
}
