using System;
using System.IO;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Dares;
using ConditioningControlPanel.Services.Prizes;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>WPF DareHost on the Avalonia dispatcher; the meter hooks are DareMeterHead.</summary>
internal static class DareHead
{
    internal static DaresService? Service { get; set; }
    private static Host? _host;

    internal static void Start()
    {
        var url = FriendsHead.BaseUrl(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"),
            Environment.GetEnvironmentVariable(FriendsHead.EnvVar));
        if (url == null || Service != null) return;
        var host = new Host();
        var meter = DareMeterHead.Meter ?? new DareMeter(new DareMeter.FileStore(Path.Combine(CorePaths.UserData, "dares_meter.json")));
        var keeper = new DareLockdownKeeper(host, new DareLockdownKeeper.FileStore(Path.Combine(CorePaths.UserData, "dares_lockdown_serve.json")));
        var service = new DaresService(new DaresApi(identity: FriendsHead.Identity, baseUrl: url), host, meter, keeper);
        DareMeterHead.Start(meter);
        _host = host;

        Service = service;
        service.BetsRead += WakeMeter;
        service.CameraProbe = () => DareMeterHead.CameraState;
        AccountSeed.ProfileLoaded += Kick;
        service.Start(new FriendsHead.Timer());
    }

    private static void Kick() => Service?.Kick();
    private static void WakeMeter()
    {
        void Run() { if (!_held) DareMeterHead.Wake(); }
        if (Dispatcher.UIThread.CheckAccess()) Run();
        else Dispatcher.UIThread.Post(Run);
    }

    private static volatile bool _held;

    /// <summary>Panic and shutdown: cancel what is on the wire and hold the service until the user starts again.</summary>
    internal static void StopForSafety()
    {
        if (Service != null) _held = true;   // no service, nothing to hold (and no static left latched)
        Cancel();
    }

    /// <summary>An ordinary engine stop: cancel what is on the wire, then keep polling and reporting
    /// (WPF keeps Dares running past a stop, App.xaml.cs:3654-3663) unless a panic holds it.</summary>
    internal static void Interrupt()
    {
        Cancel();
        if (!_held) Continue();
    }

    /// <summary>A user start lifts a panic hold.</summary>
    internal static void Resume()
    {
        _held = false;
        Continue();
    }

    private static void Cancel()
    {
        try { Service?.CancelPending(); }
        finally { try { _host?.Invalidate(); } finally { DareMeterHead.StopForPanic(); } }
    }

    private static void Continue()
    {
        WakeMeter();
        Service?.Resume();
    }

    internal static void Shutdown()
    {
        StopForSafety();
        AccountSeed.ProfileLoaded -= Kick;
        try { DareMeterHead.Stop(); }
        finally
        {
            try { Service?.Dispose(); }
            finally
            {
                _host?.Dispose();
                Service = null;
                _host = null;
                _held = false;
            }
        }
    }

    internal sealed class Host : IDareHost, IDisposable
    {
        private readonly LockdownService? _lockdown = LockdownService.Current;
        private TimeSpan _armed;
        private readonly Func<string?> _account;
        private int _generation;
        private readonly object _walletGate = new();
        internal Host(Func<string?>? account = null)
        {
            _account = account ?? (() => FriendsHead.Identity()?.UnifiedId);
            if (_lockdown == null) return;
            _lockdown.LockdownActivated += Activated;
            _lockdown.LockdownDeactivated += Deactivated;
        }
        private void Activated() => _armed = _lockdown?.Duration ?? TimeSpan.Zero;
        private void Deactivated()
        {
            var armed = _armed;
            _armed = TimeSpan.Zero;
            try { LockdownEnded?.Invoke(armed, _lockdown?.LastActiveDuration ?? TimeSpan.Zero); }
            catch (Exception ex) { Serilog.Log.Debug("Dares lockdown end failed: {E}", ex.Message); }
        }
        public event Action<TimeSpan, TimeSpan>? LockdownEnded;
        public string? Account() { try { return _account(); } catch { return null; } }
        public int TzMinutes()
        {
            try { return (int)Math.Round(TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes); } catch { return 0; }
        }
        public bool ChasterReady() { try { return StakeHead.TimeOk(); } catch { return false; } }
        public int BookLockSeconds(int seconds)
        {
            if (seconds <= 0) return 0;
            try { StakeHead.EnableLossRow(); return Math.Max(0, StakeHead.BookLoss("pvp_loss", seconds)); }
            catch (Exception ex) { Serilog.Log.Debug("Dares lock booking failed: {E}", ex.Message); return 0; }
        }
        public void AdoptSp(string account, int sp)
        {
            var generation = Volatile.Read(ref _generation);
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    lock (_walletGate)
                    {
                        if (generation != _generation) return;
                        var settings = CoreSettings.Current;
                        var same = string.Equals(Account(), account, StringComparison.Ordinal);
                        if (!V2WalletAdoption.Decide(same, fromBuy: true, sp, settings.SkillPoints, out var next)) return;
                        SparklesLedger.Write(settings, next, SparkleSource.Stake);
                    }
                    CoreSettings.Save();
                }
                catch (Exception ex) { Serilog.Log.Debug("Dares wallet adoption failed: {E}", ex.Message); }
            });
        }
        public int? Sparkles() { try { return CoreSettings.Current.SkillPoints; } catch { return null; } }
        public bool LockdownActive => _lockdown?.IsActive == true;
        public bool StartLockdown(TimeSpan duration)
        {
            try
            {
                if (_lockdown == null || _lockdown.IsActive) return false;
                _lockdown.Activate(duration);
                return _lockdown.IsActive;
            }
            catch (Exception ex) { Serilog.Log.Warning("Dares lockdown start failed: {E}", ex.Message); return false; }
        }
        internal void Invalidate() { lock (_walletGate) Interlocked.Increment(ref _generation); }
        public void Dispose()
        {
            Invalidate();
            if (_lockdown == null) return;
            _lockdown.LockdownActivated -= Activated;
            _lockdown.LockdownDeactivated -= Deactivated;
        }
    }
}
