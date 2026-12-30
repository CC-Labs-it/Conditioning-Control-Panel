using System;
using System.Collections.Generic;
using System.Net;
using System.Linq;
using ConditioningControlPanel.Models;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// The subject side of Remote Control: the relay protocol of WPF RemoteControlService
    /// (ConditioningControlPanel/Services/RemoteControlService.cs) - start/stop/poll/status against
    /// /v2/remote/*, the PIN, the 429 backoff, the 401/404 endings, the controller connect/idle state
    /// and the 120 s idle auto-disconnect. Commands go through <see cref="RemoteCommandGate"/> first and
    /// then to the executor on the UI thread (<see cref="CoreDispatch.Invoke"/>).
    /// </summary>
    public sealed class RemoteRelay : IDisposable
    {
        public sealed class IssuedCommandEventArgs : EventArgs
        {
            public string TargetUnifiedId { get; }
            public string Action { get; }

            public IssuedCommandEventArgs(string targetUnifiedId, string action) =>
                (TargetUnifiedId, Action) = (targetUnifiedId, action);
        }

        private const string RealBaseUrl = "https://codebambi-proxy.vercel.app";
        public const double PollIntervalSeconds = 5.0;          // WPF :53, under the 40/min poll cap
        public const double MaxBackoffSeconds = 60.0;           // WPF :400
        public const double StatusPushIntervalSeconds = 15.0;   // WPF :56
        public const double StatusBackoffSeconds = 60.0;        // WPF :58
        public const double IdleAutoDisconnectSeconds = 120.0;  // WPF :404

        /// <summary>CCP_REMOTE_BASE_URL is honoured only for a loopback host; a CCP_USERDATA_DIR sandbox without
        /// one gets null (no network), so tests and Keincheck never reach the real relay.</summary>
        internal static string? ResolveBaseUrl(string? overrideUrl, bool sandboxed) =>
            LoopbackUrl.IsHonoured(overrideUrl, out var u) ? u.GetLeftPart(UriPartial.Path).TrimEnd('/')
            : sandboxed ? null : RealBaseUrl;

        /// <summary>WPF MainWindow.RemoteControl.cs BuildRemotePairingUrl: the PIN rides in the fragment so it
        /// never reaches a server log or a Referer.</summary>
        public static string PairingUrl(string code, string? pin) =>
            string.IsNullOrEmpty(pin) ? $"https://cclabs.app/remote/#code={code}" : $"https://cclabs.app/remote/#code={code}&pin={pin}";

        public static string NewPin(Random r) => r.Next(0, 10000).ToString("D4");

        private static readonly Random PinRng = new();
        private readonly HttpClient _http;
        private readonly string? _baseUrl;
        private readonly Func<string?> _token, _unifiedId;
        private readonly Func<string, JObject?, string?> _execute;
        private readonly Action<bool, bool, bool> _stopEffects;
        private CancellationTokenSource? _loop;
        // A stuck request must never hold the next controller's poll gate. Cancel outside
        // the safety cleanup path so a slow HTTP handler cannot delay the hand-back.
        private sealed class SessionRequests
        {
            public int PollBusy;
            private readonly CancellationTokenSource _source = new();
            public CancellationToken Token { get; }
            public string Account { get; }
            public SessionRequests(string account) => (Token, Account) = (_source.Token, account);

            public async Task CancelAsync()
            {
                try { await _source.CancelAsync().ConfigureAwait(false); }
                catch (Exception ex) { Log.Warning(ex, "[RemoteControl] Request cancellation failed"); }
                finally { _source.Dispose(); }
            }
        }

        private SessionRequests? _sessionRequests;
        // The account that opened the relay owns every command and reply. A switch
        // without a normal logout ends locally and must never stop the new account.
        private bool OwnsSession(SessionRequests requests)
        {
            var generation = SessionGeneration;
            if (!ReferenceEquals(requests, _sessionRequests) || !IsActive || requests.Token.IsCancellationRequested) return false;
            if (requests.Account == _unifiedId()) return true;
            _ = EndLocal(false, generation);
            return false;
        }
        private int _consecutiveFailures;
        private DateTime? _idleSince;
        private bool _autoDisconnected;
        private DateTime _lastStatusPush = DateTime.MinValue, _statusBackoffUntil = DateTime.MinValue;
        private string _lastStatus = "ok";
        private string? _lastReason;
        private bool _pollBackedOff;
        private DateTime _lastControllerCommand = DateTime.MinValue;
        private string? _lastPushedScreenKey;
        public const double HotPollSeconds = 1.0, HotWindowSeconds = 60.0, ConnectedHeartbeatSeconds = 5.0;   // WPF Screen.cs (d39969827)

        /// <summary>WPF PollBaseSeconds: 1 s while a connected controller sent a command in the last minute or
        /// a remote haptic loops, else 5 s.</summary>
        private double PollBase => ControllerConnected
            && ((Now() - _lastControllerCommand).TotalSeconds < HotWindowSeconds || RemoteCommands.RemoteHaptics.IsLooping)
            ? HotPollSeconds : PollIntervalSeconds;

        /// <summary>Clock seam for the idle and throttle rules.</summary>
        internal Func<DateTime> Now = () => DateTime.UtcNow;
        /// <summary>False in tests: they drive <see cref="PollOnceAsync"/> themselves.</summary>
        internal bool AutoPoll = true;

        public Func<IEnumerable<Session>>? SessionsProvider { get; set; }
        public Func<SessionRunner?>? SessionRunnerProvider { get; set; }
        /// <summary>The head resumes a session and returns a refusal, if any.</summary>
        public Func<Func<bool>, string?>? ResumeSession { get; set; }
        public Func<JObject?, Func<bool>, bool, string?>? StartSession { get; set; }

        public bool IsActive { get; private set; }
        /// <summary>WPF RemoteControlService.cs:377: session end starts Chaster RemoteGrace.</summary>
        public DateTime? LastEndedUtc { get; private set; }
        public string? SessionCode { get; private set; }
        public string? ConnectPin { get; private set; }
        public string? Tier { get; private set; }
        public bool ControllerConnected { get; private set; }
        public bool ControllerIdle { get; private set; }
        /// <summary>WPF RemoteControlService.V2: the controller's typed name and connect time, for the HUD.</summary>
        public string? ControllerName { get; private set; }
        public DateTime? ControllerConnectedSinceUtc { get; private set; }
        public bool LastStartFailedAuth { get; private set; }
        /// <summary>False when no relay is reachable by rule (a sandbox without a loopback override).</summary>
        public bool HasRelay => _baseUrl != null;
        public double PollInterval { get; private set; } = PollIntervalSeconds;

        /// <summary>Row B142: another controller took over while one stayed connected. Only the notice and the HUD
        /// follow it; <see cref="ControllerConnectedChanged"/> would restart overlays.</summary>
        public event EventHandler? ControllerSwapped;
        public event EventHandler? ControllerConnectedChanged, ControllerIdleChanged, SessionStarted, SessionEnded;
        /// <summary>Raised for every command that ran (WPF CommandReceived); refused ones are not.</summary>
        public event EventHandler<string>? CommandReceived;
        public event EventHandler<IssuedCommandEventArgs>? CommandIssued;

        public void ReportCommandIssued(string? targetUnifiedId, string? action)
        {
            if (string.IsNullOrWhiteSpace(targetUnifiedId)) return;
            var self = _unifiedId();
            if (!string.IsNullOrWhiteSpace(self) &&
                string.Equals(targetUnifiedId.Trim(), self.Trim(), StringComparison.OrdinalIgnoreCase)) return;
            try { CommandIssued?.Invoke(this, new IssuedCommandEventArgs(targetUnifiedId.Trim(), action ?? "")); }
            catch (Exception ex) { Log.Warning(ex, "[RemoteControl] CommandIssued subscriber threw"); }
        }

        /// <param name="execute">Runs one command on the UI thread; returns a refusal reason or null.</param>
        /// <param name="stopEffects">WPF StopAllRemoteEffects(force) / StopRemoteTriggeredEffects.</param>
        public RemoteRelay(Func<string?> token, Func<string?> unifiedId, string appVersion,
            Func<string, JObject?, string?> execute, Action<bool> stopEffects, HttpMessageHandler? handler = null)
            : this(token, unifiedId, appVersion, execute, (force, _) => stopEffects(force), handler) { }

        /// <param name="stopEffects">(force, leashCut): WPF StopAllRemoteEffects(cause); a leash cut keeps the
        /// full teardown over a local run (RemoteEndRule.LeavesLocalRun).</param>
        public RemoteRelay(Func<string?> token, Func<string?> unifiedId, string appVersion,
            Func<string, JObject?, string?> execute, Action<bool, bool> stopEffects, HttpMessageHandler? handler = null)
            : this(token, unifiedId, appVersion, execute, (force, leashCut, _) => stopEffects(force, leashCut), handler) { }

        /// <param name="stopEffects">(force, leashCut, controllerLeft): a leave keeps a controller-started
        /// session running (WPF StopRemoteTriggeredEffects, RemoteControlService.cs:1188-1192).</param>
        public RemoteRelay(Func<string?> token, Func<string?> unifiedId, string appVersion,
            Func<string, JObject?, string?> execute, Action<bool, bool, bool> stopEffects, HttpMessageHandler? handler = null)
        {
            (_token, _unifiedId, _execute, _stopEffects) = (token, unifiedId, execute, stopEffects);
            _baseUrl = handler != null ? RealBaseUrl : ResolveBaseUrl(
                Environment.GetEnvironmentVariable("CCP_REMOTE_BASE_URL"),
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR")));
            _http = handler != null ? new HttpClient(handler) : new HttpClient(new global::ConditioningControlPanel.Services.AccountTransport());
            _http.Timeout = TimeSpan.FromSeconds(15);
            _http.DefaultRequestHeaders.Add("X-Client-Version", appVersion);
            _http.DefaultRequestHeaders.UserAgent.ParseAdd($"ConditioningControlPanel/{appVersion}");
        }

        /// <summary>Head-provided merged-account recovery, as in WPF AuthPostAsync (RemoteControlService.cs:129); the Avalonia head seeds it in Platform/MergedAccountRecoveryHead.Seed.</summary>
        public static volatile Func<HttpResponseMessage, Task<bool>>? MergedRecovery;

        private async Task<HttpResponseMessage> PostAsync(string path, string account, object body, CancellationToken cancellation = default)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, _baseUrl + path)
            { Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json") };
            cancellation.ThrowIfCancellationRequested();
            if (account != _unifiedId()) throw new OperationCanceledException("Remote account changed");
            var token = _token();
            if (account != _unifiedId()) throw new OperationCanceledException("Remote account changed");
            if (!string.IsNullOrEmpty(token)) req.Headers.Add("X-Auth-Token", token);
            var response = await _http.SendAsync(req, cancellation).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Conflict && MergedRecovery is { } recover
                && !cancellation.IsCancellationRequested && account == _unifiedId() && token == _token())
                await recover(response).ConfigureAwait(false);
            return response;
        }

        /// <summary>WPF StartSessionAsync: the new session code, or null (logged; see <see cref="LastStartFailedAuth"/>).</summary>
        public Task<string?> StartAsync(string tier)
        {
            lock (_lifecycle)
            {
                if (_starting is { IsCompleted: false })
                    return _startingTier == tier && _startingAccount == _unifiedId() ? _starting : Task.FromResult<string?>(null);
                if (IsActive && _stopping.IsCompleted)
                    return Task.FromResult(_sessionRequests is { } current && current.Account == _unifiedId() ? SessionCode : null);
                var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                _startingTier = tier;
                _startingAccount = _unifiedId();
                _starting = result.Task;
                _ = StartOnceAsync(tier, _startingAccount, Task.WhenAll(_stopping, _uiCleanup), result);
                return result.Task;
            }
        }

        private readonly object _lifecycle = new();
        private Task<string?>? _starting;
        private string? _startingTier, _startingAccount;
        private Task _stopping = Task.CompletedTask;
        // StopAsync can finish while a stalled dispatcher still owns the old wearer's snapshot.
        private Task _uiCleanup = Task.CompletedTask;
        private int _exitStopSent;

        private async Task StartOnceAsync(string tier, string? account, Task previousStop, TaskCompletionSource<string?> result)
        {
            try
            {
                // A stop is account-wide. Do not send a new start ahead of a pending stop.
                await previousStop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                lock (_lifecycle)
                {
                    if (_starting != result.Task || account != _unifiedId())
                    {
                        result.TrySetResult(null);
                        return;
                    }
                }
                result.TrySetResult(await StartCoreAsync(tier, account, result.Task).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[RemoteControl] Previous stop or start failed");
                result.TrySetResult(null);
            }
        }

        private async Task<string?> StartCoreAsync(string tier, string? uid, Task<string?> attempt)
        {
            LastStartFailedAuth = false;
            if (string.IsNullOrEmpty(uid)) { Log.Warning("[RemoteControl] Cannot start: no unified ID"); return null; }
            if (_baseUrl == null) { Log.Warning("[RemoteControl] Sandboxed without a loopback CCP_REMOTE_BASE_URL: no relay"); return null; }
            try
            {
                var pin = NewPin(PinRng);
                using var resp = await PostAsync("/v2/remote/start", uid, new { unified_id = uid, tier, connect_pin = pin }).ConfigureAwait(false);
                var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    LastStartFailedAuth = resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
                    Log.Warning("[RemoteControl] Start failed: {Status}", resp.StatusCode);
                    return null;
                }
                var code = JObject.Parse(json)["code"]?.ToString();
                if (string.IsNullOrEmpty(code)) return null;
                // A cancelled or superseded start may have succeeded on the server. Never
                // expose its code, snapshot settings or open feeds, even for one poll.
                bool stale;
                lock (_lifecycle)
                {
                    stale = _starting != attempt || uid != _unifiedId();
                    if (!stale)
                    {
                        _sessionRequests = new SessionRequests(uid);
                        (SessionCode, ConnectPin, Tier, IsActive) = (code, pin, tier, true);
                        // The wearer's own values, handed back at every end (owner 2026-10-22, RemoteWearer).
                        _missingToyReported = false;
                        Remote.RemoteWearer.Take();
                        Remote.RemoteScreenFeed.Open();   // WPF AttachScreenFeeds
                        (_consecutiveFailures, PollInterval, _lastStatusPush, _statusBackoffUntil) = (0, PollIntervalSeconds, DateTime.MinValue, DateTime.MinValue);
                        if (AutoPoll) StartLoop();
                    }
                }
                if (stale)
                {
                    if (uid == _unifiedId()) await NotifyStopAsync(uid).ConfigureAwait(false);
                    return null;
                }
                Log.Information("[RemoteControl] Session started: {Code}, tier: {Tier}", code.Length > 3 ? code[..3] + "***" : "***", tier);
                SessionStarted?.Invoke(this, EventArgs.Empty);
                return code;
            }
            catch (Exception ex) { Log.Error(ex, "[RemoteControl] Start error"); return null; }
        }

        private void StartLoop()
        {
            var cts = _loop = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(PollInterval), cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    await PollOnceAsync().ConfigureAwait(false);
                }
            });
        }

        public Task StopAsync() => EndLocal(false);

        public void EndSessionNow() => _ = EndLocal(true);

        private Task EndLocal(bool leashCut, int? expiredSession = null)
        {
            TaskCompletionSource finished, released;
            lock (_lifecycle)
            {
                if (expiredSession.HasValue && (!IsActive || !_stopping.IsCompleted || expiredSession.Value != Volatile.Read(ref _sessionGeneration)))
                    return Task.CompletedTask;
                if ((!IsActive || !_stopping.IsCompleted) && _starting is { IsCompleted: false } pending)
                {
                    _starting = null;
                    // A subsequent start must wait for the late reply and its server stop.
                    return _stopping = Task.WhenAll(_stopping, pending);
                }
                if (!IsActive || !_stopping.IsCompleted) return _stopping;
                _starting = null;
                finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _stopping = finished.Task;
                released = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _uiCleanup = released.Task;
            }
            var uid = expiredSession.HasValue ? null : _sessionRequests?.Account;
            try { Cleanup(leashCut, released); }
            finally
            {
                if (expiredSession.HasValue) finished.TrySetResult();
                else _ = Task.Run(async () =>
                {
                    try { await NotifyStopAsync(uid).ConfigureAwait(false); }
                    finally { finished.TrySetResult(); }
                });
            }
            return finished.Task;
        }

        private async Task NotifyStopAsync(string? uid)
        {
            if (string.IsNullOrEmpty(uid)) return;
            if (uid != _unifiedId()) return;
            try { using var response = await PostAsync("/v2/remote/stop", uid, new { unified_id = uid }).ConfigureAwait(false); }
            catch (Exception ex) { Log.Warning(ex, "[RemoteControl] Stop request failed"); }
        }

        internal Task ExitStop { get; private set; } = Task.CompletedTask;
        public Task NotifyExitOnce()
        {
            if (IsActive && Interlocked.Exchange(ref _exitStopSent, 1) == 0)
            {
                var uid = _sessionRequests?.Account;
                ExitStop = Task.Run(() => NotifyStopAsync(uid));
            }
            return ExitStop;
        }

        /// <summary>WPF CleanupSession: everything the controller started stops; the subject's own run stays.</summary>
        private void Cleanup(bool leashCut, TaskCompletionSource released)
        {
            Interlocked.Increment(ref _leaveGeneration); // cancel commands delayed past session end
            // Row C14: first, so a stop still waiting on the UI is refused before the hand-back below runs.
            Interlocked.Increment(ref _sessionGeneration);
            _loop?.Cancel();
            _loop = null;
            if (Interlocked.Exchange(ref _sessionRequests, null) is { } requests) _ = requests.CancelAsync();
            (IsActive, SessionCode, ConnectPin, Tier, ControllerIdle, _idleSince, _autoDisconnected) = (false, null, null, null, false, null, false);
            LastEndedUtc = Now();
            (_pollBackedOff, _lastControllerCommand) = (false, DateTime.MinValue);
            (_lastOptInTags, _lastOptInStatus, _lastPushedScreenKey) = (null, null, null);
            Remote.RemoteScreenFeed.Close();   // WPF DetachScreenFeeds
            // The session generation moved at the top: an opt-in still in flight must not list the next session.
            // StopAsync and the poll loop land here off the UI thread, and the stops close windows: run
            // them on the UI like ControllerLeft, posted if a stalled UI cancels the Invoke.
            // The stop hands the wearer's own values back (RemoteCommands.StopEffects -> RemoteWearer); then the
            // session's snapshot and its recovery file go.
            void StopEffects()
            {
                try { _stopEffects(false, leashCut, false); } catch (Exception ex) { Log.Warning(ex, "[RemoteControl] stop effects failed"); }
                // Row B213: the safety release again in its own try before the drop (idempotent: a freed slot holds nothing).
                try { Remote.RemoteWearer.ReleaseSafetyState(); } catch (Exception ex) { Log.Warning(ex, "[RemoteControl] session end: safety release failed"); }
                if (!RemoteCommands.LeavesLocalRun(false, leashCut)) RemoteCommands.ResetAutonomy();   // WPF StopAllRemoteEffects: the session end and a leash cut reset autonomy, a leave does not
                Remote.RemoteWearer.Drop();
                RemoteCommands.ResetEasy();   // WPF ResetV2SessionState
            }
            // An Invoke that timed out after starting can still finish as the posted retry drains.
            // Only one callback may drop the snapshot, even after the next session has begun.
            int claimed = 0;
            void ReleaseOnce()
            {
                if (Interlocked.Exchange(ref claimed, 1) != 0) return;
                StopEffects();
                released.TrySetResult();
            }
            var (done, _) = CoreDispatch.Invoke(() => { ReleaseOnce(); return 0; }, TimeSpan.FromSeconds(10));
            if (!done) CoreDispatch.Post(ReleaseOnce);
            (ControllerName, ControllerConnectedSinceUtc) = (null, null);
            if (ControllerConnected) { ControllerConnected = false; ControllerConnectedChanged?.Invoke(this, EventArgs.Empty); }
            SessionEnded?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>One WPF PollForCommandsAsync pass. Re-entry is skipped, as the WPF timer did.</summary>
        public async Task PollOnceAsync()
        {
            var session = Volatile.Read(ref _sessionGeneration);
            if (_sessionRequests is not { } requests) return;
            bool CurrentSession() => session == SessionGeneration && OwnsSession(requests);
            if (!CurrentSession() || Interlocked.Exchange(ref requests.PollBusy, 1) == 1) return;
            try
            {
                var uid = requests.Account;
                // Fetched before a panic, a leave, the session's end or the exit: never runs after it, however late
                // the request or its dispatch lands. Noted BEFORE the request goes out (row C39: read after it
                // returned, a panic or an exit during the request let what it fetched run behind them) and so
                // before the controller state is applied, so a leave in this same poll makes these commands stale
                // too (review M1, row B22).
                var gen = (Volatile.Read(ref _leaveGeneration), RemoteCommands.PanicGeneration, session);
                using var resp = await PostAsync("/v2/remote/poll", uid, new { unified_id = uid }, requests.Token).ConfigureAwait(false);
                if (!CurrentSession()) return;
                if (!resp.IsSuccessStatusCode)
                {
                    _consecutiveFailures++;
                    StopToysAfterFailedPolls();
                    if (resp.StatusCode == HttpStatusCode.NotFound) { Log.Warning("[RemoteControl] Session expired during poll"); _ = EndLocal(false, session); }
                    else if ((int)resp.StatusCode == 429)
                    {   // from at least 5 s, so hot mode backs off as hard as cold (WPF d39969827)
                        _pollBackedOff = true;
                        PollInterval = Math.Min(Math.Max(PollInterval, PollIntervalSeconds) * 2, MaxBackoffSeconds);
                        Log.Information("[RemoteControl] Poll rate limited, next attempt in {Seconds}s", PollInterval);
                    }
                    else if (resp.StatusCode == HttpStatusCode.Unauthorized && _consecutiveFailures >= 3)
                    { Log.Error("[RemoteControl] 3 consecutive auth failures - terminating session"); _ = EndLocal(false, session); }
                    else Log.Warning("[RemoteControl] Poll failed: {Status}", resp.StatusCode);
                    return;
                }
                var result = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (!CurrentSession()) return;
                if (_consecutiveFailures > 0) Log.Information("[RemoteControl] Poll recovered after {Count} failures", _consecutiveFailures);
                _consecutiveFailures = 0;
                _pollBackedOff = false;
                var changed = ApplyControllerState(result["controller_connected"]?.Value<bool>() ?? false,
                                                   result["controller_idle"]?.Value<bool>() ?? false,
                                                   Remote.RemoteControllerName.Sanitize(result["controller_name"]?.Type == JTokenType.String ? result["controller_name"]!.ToString() : null));

                string? lastId = null, lastAction = null;
                foreach (var cmd in result["commands"] as JArray ?? new JArray())
                {
                    var action = cmd["action"]?.ToString();
                    // No controller connected after this poll: nothing it queued runs (a leave, or the idle drop),
                    // except a stop (row C1): a "Stop everything" pressed just before leaving still stops.
                    if (!CurrentSession()) return;
                    if (string.IsNullOrEmpty(action)) continue;
                    if (!ControllerConnected && !RemoteCommandGate.OnlyStops(action)) continue;
                    RunCommand(action, cmd["params"] as JObject, gen, requests);
                    (lastId, lastAction) = (cmd["id"]?.ToString(), action);
                }

                var heartbeat = ControllerConnected ? ConnectedHeartbeatSeconds : StatusPushIntervalSeconds;
                // WPF RemoteControlService.cs:671: also push when the live preview moved, at most once a second.
                var screen = ControllerConnected ? Remote.RemoteScreenFeed.BuildSafe() : null;
                if (lastId != null || changed || (Now() - _lastStatusPush).TotalSeconds >= heartbeat || ScreenWantsPush(screen))
                {
                    // Row C7: the poll itself succeeded; a throw while the status is built or sent (its UI call) is
                    // not a failed poll and must not count toward the toy stop below. A failed poll request still does.
                    try { await SendStatusAsync(session, lastId, lastAction, screen).ConfigureAwait(false); }
                    catch (Exception ex) { Log.Warning(ex, "[RemoteControl] Status update error"); }
                }
                if (CurrentSession() && !_pollBackedOff) PollInterval = PollBase;
            }
            catch (Exception ex)
            {
                if (!CurrentSession()) return;
                _consecutiveFailures++;
                Log.Warning(ex, "[RemoteControl] Poll error (consecutive: {Count})", _consecutiveFailures);
                StopToysAfterFailedPolls();
            }
            finally { Interlocked.Exchange(ref requests.PollBusy, 0); }
        }

        /// <summary>Failed polls in a row after which the remote toys stop (review Y8, row B27).</summary>
        internal const int FailedPollsBeforeToyStop = 3;

        /// <summary>Review Y8 (row B27): while the wearer's own polls fail, the controller can no longer reach a
        /// looping pattern to stop it. On the third failure in a row the remote toys stop, with the same stop a
        /// controller's leave uses, once per run of failures; a later good poll carries on as before.</summary>
        private void StopToysAfterFailedPolls()
        {
            if (_consecutiveFailures != FailedPollsBeforeToyStop) return;
            Log.Warning("[RemoteControl] {Count} failed polls in a row: remote toys stopped", _consecutiveFailures);
            try { RemoteCommands.RemoteHaptics.Stop(); } catch (Exception ex) { Log.Warning(ex, "[RemoteControl] remote haptic stop failed"); }
        }

        /// <summary>WPF's connect/idle block (RemoteControlService.cs:537-625). True when connected changed.</summary>
        private bool ApplyControllerState(bool serverConnected, bool idle, string? name)
        {
            var connected = serverConnected;
            if (connected && _autoDisconnected)
            {
                if (!idle) (_autoDisconnected, _idleSince) = (false, null);
                else connected = false;   // still idle after the auto-disconnect: no reconnect
            }
            if (!serverConnected) _autoDisconnected = false;

            var swapped = connected && ControllerConnected && !string.IsNullOrWhiteSpace(name)
                && !string.IsNullOrWhiteSpace(ControllerName) && !string.Equals(name, ControllerName, StringComparison.Ordinal);
            ControllerName = connected ? name : null;   // WPF RemoteControlService.cs:565
            var changed = connected != ControllerConnected;
            if (swapped)
            {
                Log.Information("[RemoteControl] Another controller took over");
                ControllerConnectedSinceUtc = Now();
                ControllerSwapped?.Invoke(this, EventArgs.Empty);
            }
            if (changed)
            {
                _missingToyReported = false;
                if (connected) _lastEmoteSent = DateTime.MinValue;
                ControllerConnected = connected;
                Log.Information("[RemoteControl] Controller connected={Connected}, idle={Idle}", connected, idle);
                ControllerConnectedSinceUtc = connected ? Now() : null;
                if (!connected) { ControllerLeft(); LastRepublish = RepublishDirectoryIfOptedInAsync(); }
                ControllerConnectedChanged?.Invoke(this, EventArgs.Empty);
            }
            if (idle != ControllerIdle)
            {
                ControllerIdle = idle;
                _idleSince = idle ? Now() : null;
                ControllerIdleChanged?.Invoke(this, EventArgs.Empty);
            }
            if (ControllerConnected && idle && _idleSince is { } since && (Now() - since).TotalSeconds >= IdleAutoDisconnectSeconds)
            {
                Log.Information("[RemoteControl] Controller idle for {Seconds:F0}s - auto-disconnecting", (Now() - since).TotalSeconds);
                (_autoDisconnected, ControllerConnected, ControllerIdle, ControllerName, ControllerConnectedSinceUtc) = (true, false, false, null, null);
                ControllerLeft();
                LastRepublish = RepublishDirectoryIfOptedInAsync();
                ControllerConnectedChanged?.Invoke(this, EventArgs.Empty);
                ControllerIdleChanged?.Invoke(this, EventArgs.Empty);
                changed = true;
            }
            return changed;
        }

        // WPF HandleControllerDisconnectCleanup: default leaves effects running; the opt-in stops them.
        // A remote haptic never outlives its controller, and what could trap the subject is handed back
        // (WPF ReleaseRemoteSafetyState, ccp-bugs #1340, owner 2026-10-22): the strict lock goes back to the
        // wearer's own (a running Lockdown keeps the one it forced) and the panic key comes back on, except
        // while a running Lockdown holds it off (RemoteWearer.ReleaseSafetyState).
        // Runs through the same UI dispatch as commands (and so PanicKeyUiSync, which Avalonia leaves unset,
        // is on the UI thread), after bumping the leave generation that refuses anything still in flight.
        private void ControllerLeft()
        {
            Interlocked.Increment(ref _leaveGeneration);
            // Avalonia cancels a timed-out Invoke (AvaloniaCoreDispatch): after a UI stall the release is posted
            // instead, so it still runs. Running it twice is harmless (every step is idempotent).
            var (done, _) = CoreDispatch.Invoke(() => { ReleaseOnLeave(); return 0; }, TimeSpan.FromSeconds(10));
            if (!done) CoreDispatch.Post(ReleaseOnLeave);
        }

        /// <summary>WPF ReleaseHoldingsForExit (RemoteControlService.V2.cs:261, main bafe52cfc): the app exits with a
        /// controller connected, so hand back what it holds BEFORE the final save, or the save keeps its strict
        /// lock as the wearer's own. Also refuses a command already queued (the leave generation). Idempotent.</summary>
        public void ReleaseHoldingsForExit()
        {
            if (!IsActive) return;
            _loop?.Cancel();
            Interlocked.Increment(ref _leaveGeneration);
            Interlocked.Increment(ref _sessionGeneration);   // row C14: nothing queued runs after this hand-back
            // A looping remote pattern must not keep queueing levels through teardown (review Y2, row B26).
            try { RemoteCommands.RemoteHaptics.Stop(); } catch (Exception ex) { Log.Warning(ex, "[RemoteControl] exit: remote haptic stop failed"); }
            // Row B213: the safety release runs even when the hand-back throws (then the drop is skipped and the record stays).
            // Row C81: through the shared helper, so when both throw the hand-back's error goes on, as at every other
            // site; no overlay repaint at exit, as before.
            RemoteCommands.HandBackAndRelease(repaint: false);
            Remote.RemoteWearer.Drop();
            Log.Information("[RemoteControl] Exit with a controller connected: its holdings handed back");
        }

        private void ReleaseOnLeave()
        {
            // Row C96: the toy stops first, and a throw from that stop never skips the release in this pass.
            // Row C115: that error is logged and no longer thrown on, so the leave never faults the dispatcher; instead, when the
            // first toy stop threw, this pass repeats the toy stop and the opted-in effects stop itself after the release (what
            // the dispatcher's second run gave), each in its own try, and on every dispatch route alike.
            var stopFailed = false;
            try { RemoteCommands.RemoteHaptics.Stop(); }
            catch (Exception ex) { stopFailed = true; Log.Warning(ex, "[RemoteControl] leave: remote haptic stop failed"); }
            // A settings subscriber must not fault the UI dispatcher or skip either stop.
            try { Remote.RemoteWearer.ReleaseSafetyState(); }
            catch (Exception ex) { Log.Warning(ex, "[RemoteControl] leave: safety release failed"); }
            try
            {
                if (CoreSettings.Current.StopEffectsOnRemoteDisconnect)
                    try { _stopEffects(false, false, true); } catch (Exception ex) { Log.Warning(ex, "[RemoteControl] stop effects failed"); }
            }
            finally
            {
                if (stopFailed)
                {
                    try { RemoteCommands.RemoteHaptics.Stop(); }
                    catch (Exception ex) { Log.Warning(ex, "[RemoteControl] leave: remote haptic stop failed again"); }
                    if (CoreSettings.Current.StopEffectsOnRemoteDisconnect)
                        try { _stopEffects(false, false, true); } catch (Exception ex) { Log.Warning(ex, "[RemoteControl] stop effects failed again"); }
                }
            }
        }

        private int _leaveGeneration;
        private bool _missingToyReported;

        private void RunCommand(string action, JObject? parameters, (int Leave, int Panic, int Session) gen, SessionRequests requests)
        {
            (_lastStatus, _lastReason) = ("ok", null);
            _lastControllerCommand = Now();          // WPF NoteControllerActivity: every command, refused or not
            RemoteCommands.RemoteHaptics.NoteCommand();
            var leashed = Leash.LeashGuard.Check();
            var reason = RemoteCommandGate.Screen(action, LockdownService.Current?.IsActive == true,
                leashed, LockdownService.Current?.ForcedStrictLock == true);
            if (reason == null)
            {
                Log.Information("[RemoteControl] Executing: {Action}", action);
                var onlyStops = RemoteCommandGate.OnlyStops(action);   // row C1: a stop outlives a leave or a panic
                var (done, refused) = CoreDispatch.Invoke(() =>
                {
                    // Row C14: once the session ended (or the app began its exit) nothing from it runs, stops
                    // included: the end already stopped everything and handed the member's values back, and a
                    // late stop_brain_drain would save their own switch off with no record left to hand it back.
                    if (gen.Session != SessionGeneration || !OwnsSession(requests)) return "the controller left";
                    if (!onlyStops && gen.Leave != Volatile.Read(ref _leaveGeneration)) return "the controller left";
                    if (!onlyStops && gen.Panic != RemoteCommands.PanicGeneration) return "stopped by panic";
                    bool StillCurrent() => gen.Leave == Volatile.Read(ref _leaveGeneration)
                        && gen.Panic == RemoteCommands.PanicGeneration && gen.Session == SessionGeneration && OwnsSession(requests);
                    try { return action == "resume_session" && ResumeSession is { } resume
                        ? resume(StillCurrent) : action == "start_session" && StartSession is { } start
                        ? start(parameters, StillCurrent, leashed) : _execute(action, parameters); }
                    catch (Exception ex) { Log.Error(ex, "[RemoteControl] Error executing command: {Action}", action); return "error"; }
                }, TimeSpan.FromSeconds(10));
                reason = done ? refused : "timed out";
            }
            if (gen.Session != SessionGeneration || !OwnsSession(requests)) return;
            bool missingToy = reason == "no_device" && action is "trigger_haptic" or "haptic_pattern" or "haptic_level";
            if (!missingToy && action is "trigger_haptic" or "haptic_pattern" or "haptic_level") _missingToyReported = false;
            if (reason != null)
            {
                // WPF ReportCommandRefused: say so on the status push, never a silent "ok".
                (_lastStatus, _lastReason) = ("fail", reason);
                if (missingToy && _missingToyReported) return;
                if (missingToy) _missingToyReported = !IsWithinDebounceWindow;
                Log.Warning("[RemoteControl] {Action} not delivered: {Reason}", action, reason);
                // WPF RemoteControlService.cs:1235-1244: send the refusal over the emote channel too.
                // Do not start a notification for a command overtaken by a panic or controller leave.
                if (gen.Leave == Volatile.Read(ref _leaveGeneration) && gen.Panic == RemoteCommands.PanicGeneration)
                {
                    var allowed = reason == "not while on a leash" || action == "play_hypnotube"
                            && Helpers.HtUrlHelper.IsEligibleHtUrl(parameters?["url"]?.ToString())
                        || action == "trigger_haptic" && reason == "no_device"
                        || action is "haptic_pattern" or "haptic_level"
                        || action is "start_session" or "resume_session" && reason == "panic"
                        || action == "disable_strict_lock" && reason == "the Lockdown holds the strict lock"
                        || action == "disable_panic";
                    if (allowed)
                    {
                        var prefix = action is "haptic_pattern" or "haptic_level" ? "Not played"
                            : reason == "panic" || reason == "the Lockdown holds the strict lock"
                            || action == "disable_panic" ? "Not allowed" : "Can't open that";
                        _ = SendEmoteAsync($"{prefix}: {reason}", "🚫", "custom");
                    }
                }
                return;
            }
            CommandReceived?.Invoke(this, action);
        }

        /// <summary>Send the wearer's More, Easy or Stop signal (WPF RemoteControlService.V2.cs:45).
        /// Easy and Stop act locally before the network request; no emote debounce.
        /// Stop is never more permissive than the panic key (RemoteHudRules.LocalPanicAllowed): the forced stop
        /// (session, engine, Chaster hold) runs only when the key would; under Lockdown or with the key off it
        /// stops remote haptics only; other shared effects lack ownership tracking. WPF RemoteControlService.V2.cs:53 forces unconditionally; this head gates it.</summary>
        public async Task<bool> SendSignalAsync(string kind)
        {
            kind = (kind ?? "").Trim().ToLowerInvariant();
            if (_sessionRequests is not { } requests || !OwnsSession(requests) || kind is not ("more" or "easy" or "stop")) return false;
            Action? local = kind == "easy" ? RemoteCommands.ApplyEasy
                : kind == "stop" ? () => { if (Safety.VoicePanicReach.PanicKeyRuns(LockdownService.Current?.IsActive == true, CoreSettings.Current.PanicKeyEnabled)) _stopEffects(true, false, false);
                    else { RemoteCommands.StopHaptics(); RemoteCommands.HandBackAndRelease(); } }
                : null;
            if (local != null)
            {
                // Row C87: a throw inside the step (a hand-back subscriber, the forced stop) is logged here, so the
                // dispatch reads the step as done and never posts it a second time; the signal still goes out.
                void Step()
                {
                    if (!OwnsSession(requests)) return;
                    try { local(); }
                    catch (Exception ex) { Log.Warning(ex, "[RemoteControl] wearer {Kind} step failed", kind); }
                }
                var (done, _) = CoreDispatch.Invoke(() => { Step(); return 0; }, TimeSpan.FromSeconds(10));
                if (!done) CoreDispatch.Post(Step);
            }
            if (!OwnsSession(requests)) return false;
            var uid = requests.Account;
            try
            {
                using var response = await PostAsync("/v2/remote/emote", uid, new { unified_id = uid, text = kind, icon = "", kind = "signal" }, requests.Token).ConfigureAwait(false);
                return OwnsSession(requests) && response.IsSuccessStatusCode;
            }
            catch (Exception ex) { Log.Warning(ex, "[RemoteControl] Signal failed"); return false; }
        }

        public const int EmoteDebounceMs = 300;   // WPF RemoteControlService.cs:434
        private DateTime _lastEmoteSent = DateTime.MinValue;

        /// <summary>WPF IsWithinDebounceWindow: a send now would be swallowed as a double click.</summary>
        public bool IsWithinDebounceWindow => (Now() - _lastEmoteSent).TotalMilliseconds < EmoteDebounceMs;

        /// <summary>WPF SendEmoteAsync (RemoteControlService.cs:848): POST /v2/remote/emote. Errors as WPF:
        /// "session not active", "no unified id", "debounced" (silent), "rate_limited" + retry seconds, "http N".</summary>
        public async Task<(bool ok, string? error, int? retryAfterSeconds)> SendEmoteAsync(string text, string icon, string kind)
        {
            if (_sessionRequests is not { } requests || !OwnsSession(requests)) return (false, "session not active", null);
            var uid = requests.Account;
            if (IsWithinDebounceWindow) return (false, "debounced", null);
            _lastEmoteSent = Now();
            var trimmed = (text ?? "").Trim();
            if (trimmed.Length == 0) return (false, "text required", null);
            if (trimmed.Length > 60) trimmed = trimmed.Substring(0, 60);
            var safeIcon = icon ?? "";
            if (safeIcon.Length > 8) safeIcon = safeIcon.Substring(0, 8);
            if (kind is not ("preset" or "custom")) return (false, "invalid kind", null);
            try
            {
                using var resp = await PostAsync("/v2/remote/emote", uid, new { unified_id = uid, text = trimmed, icon = safeIcon, kind }, requests.Token).ConfigureAwait(false);
                if (!OwnsSession(requests)) return (false, "session not active", null);
                if (resp.IsSuccessStatusCode) { Log.Information("[RemoteControl] Emote sent (kind={Kind}, len={Len})", kind, trimmed.Length); return (true, null, null); }
                if ((int)resp.StatusCode == 429)
                {
                    int? retry = null;
                    try { if (int.TryParse(JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false))["retry_after_seconds"]?.ToString(), out var n)) retry = n; }
                    catch { }
                    return (false, "rate_limited", retry);
                }
                Log.Warning("[RemoteControl] Emote send failed: {Status}", resp.StatusCode);
                return (false, $"http {(int)resp.StatusCode}", null);
            }
            catch (Exception ex) { Log.Warning(ex, "[RemoteControl] Emote send error"); return (false, ex.Message, null); }
        }

        /// <summary>WPF PushStatusNowAsync: a settings change (share avatar) reaches the controller now,
        /// not at the next ~15 s push. No-op without a session.</summary>
        public Task PushStatusNowAsync() => SendStatusAsync(Volatile.Read(ref _sessionGeneration), null, null);

        /// <summary>WPF OptInToDirectoryAsync (RemoteControlService.cs:247): list the live session in the
        /// directory. Best-effort: false on any failure, the session itself is untouched. The body carries
        /// the PIN the tab already shows; the response body is never logged.</summary>
        public async Task<bool> OptInToDirectoryAsync(List<string>? tags, string? statusText)
        {
            if (!IsActive || string.IsNullOrEmpty(SessionCode) || string.IsNullOrEmpty(ConnectPin))
            {
                Log.Warning("[RemoteControl] OptIn called without active session");
                return false;
            }
            if (_sessionRequests is not { } requests || !OwnsSession(requests) || _baseUrl == null) return false;
            var uid = requests.Account;
            tags ??= new List<string>();
            statusText ??= "";
            var generation = Volatile.Read(ref _sessionGeneration);
            try
            {
                using var resp = await PostAsync("/v2/directory/opt-in", uid,
                    new { unified_id = uid, code = SessionCode, pin = ConnectPin, tags, status_text = statusText }, requests.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    Log.Warning("[RemoteControl] Directory opt-in failed: {Status}", resp.StatusCode);
                    return false;
                }
                // Kept so the entry can be re-published when the controller leaves (the server keeps
                // the claim flag across a disconnect, so the subject would stay "taken").
                // A stop while the POST was in flight forgets it, so the next session is not shown as listed
                // (nor re-published) without its own consent. (WPF records it regardless.)
                if (generation != SessionGeneration || !OwnsSession(requests)) return false;
                (_lastOptInTags, _lastOptInStatus) = (tags, statusText);
                Log.Information("[RemoteControl] Directory opt-in OK ({TagCount} tags, status={StatusLen}c)", tags.Count, statusText.Length);
                return true;
            }
            catch (Exception ex) { Log.Warning(ex, "[RemoteControl] Directory opt-in error"); return false; }
        }

        /// <summary>True once this session's directory opt-in succeeded; cleared when the session ends.</summary>
        public bool DirectoryOptedIn => _lastOptInTags != null;

        private List<string>? _lastOptInTags;
        private string? _lastOptInStatus;
        private int _sessionGeneration;
        internal int SessionGeneration => Volatile.Read(ref _sessionGeneration);

        /// <summary>The re-publish the last controller leave started (tests await it instead of sleeping).</summary>
        internal Task LastRepublish { get; private set; } = Task.CompletedTask;

        /// <summary>WPF RepublishDirectoryIfOptedInAsync: after a controller leaves, the entry goes back to available.</summary>
        internal async Task RepublishDirectoryIfOptedInAsync()
        {
            if (_lastOptInTags is not { } tags || !IsActive) return;
            try { await OptInToDirectoryAsync(tags, _lastOptInStatus ?? "").ConfigureAwait(false); }
            catch (Exception ex) { Log.Warning(ex, "[RemoteControl] Directory re-publish after disconnect failed"); }
        }

        /// <summary>WPF ScreenWantsPush: the preview moved since the last push and the 1 s gap has passed.</summary>
        private bool ScreenWantsPush(JObject? screen) => screen != null
            && Remote.RemoteScreenState.ChangeKey(screen) != _lastPushedScreenKey && (Now() - _lastStatusPush).TotalSeconds >= 1.0;

        private async Task SendStatusAsync(int generation, string? lastId, string? lastAction, JObject? screen = null)
        {
            if (_sessionRequests is not { } requests) return;
            bool CurrentSession() => generation == SessionGeneration && OwnsSession(requests);
            if (!CurrentSession() || Now() < _statusBackoffUntil) return;
            screen ??= Remote.RemoteScreenFeed.BuildSafe();
            var s = CoreSettings.Current;
            var (_, sessionStatus) = CoreDispatch.Invoke(() =>
            {
                var sessions = SessionsProvider?.Invoke().Where(x => x.IsAvailable)
                    .Select(x => new { id = x.Id, name = x.GetModeAwareName(), icon = x.Icon, duration_minutes = x.DurationMinutes, difficulty = x.Difficulty.ToString() }).ToArray();
                var runner = SessionRunnerProvider?.Invoke();
                var session = runner?.CurrentSession;
                object? progress = null;
                if (runner?.IsRunning == true && session != null)
                {
                    var i = runner.CurrentPhaseIndex;
                    progress = new { name = session.GetModeAwareName(), icon = session.Icon, elapsed_seconds = (int)runner.Elapsed.TotalSeconds, total_seconds = session.DurationMinutes * 60, is_paused = runner.IsPaused, current_phase = session.Phases != null && i >= 0 && i < session.Phases.Count ? session.GetModeAwarePhaseName(session.Phases[i]) : "" };
                }
                return (Sessions: sessions, Progress: progress);
            }, TimeSpan.FromSeconds(10));
            if (!CurrentSession()) return;
            var body = new
            {
                unified_id = requests.Account,
                active_services = ActiveServices(s),
                level = s.PlayerLevel,
                last_executed = lastId == null ? null : new { id = lastId, action = lastAction, status = _lastStatus, reason = _lastReason, at = Now().ToString("o") },
                available_sessions = sessionStatus.Sessions,
                session_info = sessionStatus.Progress,
                share_avatar = s.RemoteShareAvatar,
                // Only advertise features this head actually implements.
                caps = CoreEngine.StartBrainDrain != null
                    ? new[] { "haptic_pattern", "haptic_level", "signal", "screen", "brain_drain" }
                    : new[] { "haptic_pattern", "haptic_level", "signal", "screen" },
                screen,   // WPF v2 live preview (RemoteControlService.cs:728-742)
            };
            try
            {
                using var resp = await PostAsync("/v2/remote/status", requests.Account, body, requests.Token).ConfigureAwait(false);
                if (!CurrentSession()) return;
                if ((int)resp.StatusCode == 429) _statusBackoffUntil = Now().AddSeconds(StatusBackoffSeconds);
                else if (resp.IsSuccessStatusCode)
                {
                    _lastStatusPush = Now();
                    if (screen != null) _lastPushedScreenKey = Remote.RemoteScreenState.ChangeKey(screen);
                }
            }
            catch (OperationCanceledException) when (requests.Token.IsCancellationRequested) { }
            catch (Exception ex) { Log.Warning(ex, "[RemoteControl] Status update error"); }
        }

        /// <summary>WPF GetActiveServices, for what this Core drives.</summary>
        private static List<string> ActiveServices(Models.AppSettings s)
        {
            var list = new List<string>();
            if (s.PinkFilterEnabled) list.Add("pink_filter");
            if (s.SpiralEnabled) list.Add("spiral");
            if (s.StrictLockEnabled) list.Add("strict_lock");
            if (CoreHaptics.Service?.IsConnected == true) list.Add("haptics");   // WPF 7b22ece8c: trigger_haptic will land
            if (!s.PanicKeyEnabled) list.Add("no_panic");
            if (RemoteCommands.AutonomyRunning?.Invoke() == true) list.Add("autonomy");
            if (CoreSession.IsSessionRunning) list.Add("session");   // WPF RemoteControlService.cs:922 App.IsSessionRunning: a session, not the bare engine
            if (CoreFlash.IsRunning) list.Add("flash_loop");
            if (CoreEngine.Video?.IsRunning == true) list.Add("video_loop");
            if (CoreSubliminal.IsRunning) list.Add("subliminal_loop");
            if (LockCardScheduler.Instance.IsRunning) list.Add("lock_card");
            if (CoreMindWipe.IsRunning) list.Add("mind_wipe");
            if (CoreBouncingText.IsRunning) list.Add("bounce_text");   // WPF RemoteControlService.cs:928-929
            if (RemoteCommands.Wallpaper?.IsActive == true) list.Add("wallpaper");
            return list;
        }

        public void Dispose()
        {
            _loop?.Cancel();
            if (Interlocked.Exchange(ref _sessionRequests, null) is { } requests) _ = requests.CancelAsync();
            _http.Dispose();
        }
    }

    /// <summary>
    /// Escape integrity (docs/avalonia-decisions.html, 2026-09-30): a controller may never remove the
    /// subject's last means of escape. disable_panic is always refused (WPF saved it); under Lockdown
    /// enable_strict_lock is refused. Verbs that only reduce restraint run as on WPF and never touch the
    /// Lockdown timer; Lockdown restores the pre-lockdown settings when it ends. Strict lock stays the
    /// same setting, so every strict surface keeps its own fall-open.
    /// <para>A leashed account refuses every command that could take its way out away, from any remote
    /// session (WPF ExecuteCommand's LeashRemoteRule door, owner 2026-09-26). A disable_strict_lock over a
    /// strict lock a running Lockdown forced is refused (WPF RemoteHoldings.RefusesStrictOff, owner 2026-10-22).</para>
    /// </summary>
    public static class RemoteCommandGate
    {
        public static string? Screen(string action, bool lockdownActive, bool leashed = false, bool lockdownForcedStrict = false) =>
            action == "disable_panic" ? "the panic key stays on"   // WPF 719ed9ca5 wording
            : Leash.LeashRemoteRule.Screen(action, asksStrictLock: false, leashed) == Leash.LeashRemoteVerdict.Refuse ? "not while on a leash"
            : lockdownActive && action == "enable_strict_lock" ? "not during Lockdown"
            : action == "disable_strict_lock" && Remote.RemoteHoldings.RefusesStrictOff(lockdownActive, lockdownForcedStrict) ? "the Lockdown holds the strict lock"
            : null;

        /// <summary>Row C1, the one list of remote actions that can only stop, lower, release or restore: a stop
        /// that arrives in the same poll as its controller's leave still runs, and neither a leave nor a panic
        /// since the poll refuses it (running one twice is harmless). An action that can start, show, raise or
        /// write anything else is NOT here and stays refused after a leave or a panic. Left out on purpose:
        /// stop_pink_filter and stop_spiral (the overlay verb lifts a panic's overlay stop and repaints, so the
        /// other overlay could come back), disable_strict_lock and enable_panic (they write the saved safety
        /// values; the leave already hands both back through RemoteWearer.ReleaseSafetyState).</summary>
        public static bool OnlyStops(string? action) => action != null && StopActions.Contains(action);

        private static readonly HashSet<string> StopActions = new(StringComparer.Ordinal)
        {
            "trigger_panic", "haptic_stop", "stop_wallpaper", "unduck_audio",
            "stop_flash", "stop_subliminal", "stop_bubbles", "stop_bounce_text", "stop_video",
            "stop_mind_wipe", "stop_lock_card", "stop_autonomy", "stop_brain_drain",
            "stop_session", "pause_session",   // the head's two session verbs (RemoteControlTabView.ExecuteRemoteCommand)
        };
    }
}
