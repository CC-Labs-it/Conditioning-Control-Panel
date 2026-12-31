using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs
{
    /// <summary>
    /// Unified login dialog that handles provider selection and new user registration.
    ///
    /// PORTED from ConditioningControlPanel/Dialogs/LoginDialog.xaml.cs. Deviations:
    ///  - WPF's <c>DialogResult</c> property becomes <c>Close(bool)</c>; Avalonia carries the
    ///    result through <c>ShowDialog&lt;bool&gt;</c>.
    ///  - <c>DragMove()</c> -> <c>BeginMoveDrag(e)</c>. The three clickable TextBlocks (the
    ///    login/register toggle, Back and the device-code Cancel) mark their PointerPressed
    ///    handled, or the window-level drag handler would fire on the same click.
    ///  - <c>PasswordBox.Password</c> -> <c>TextBox.Text</c> (Avalonia has no PasswordBox; the
    ///    markup uses <c>PasswordChar</c>).
    ///  - <c>CharacterCasing="Upper"</c> has no Avalonia equivalent, so the invite-code box
    ///    upper-cases in a TextChanged handler, preserving the caret.
    ///  - <c>FocusSafely</c> collapses to a plain <c>Focus()</c>. Its dispatcher retry existed for
    ///    a WPF template-trigger crash ("the 'Bd' name-scope bug") that has no Avalonia analogue.
    ///  - Label swaps REBIND rather than assign <c>.Text</c>: those controls carry a
    ///    <c>{loc:Str}</c> binding and a local value is undone on the next language change (see the
    ///    porting notes in CLAUDE.md). Same keys, chosen in code. The two TxtAccountToggle Runs are
    ///    rebound by index instead of the WPF <c>Inlines.Clear()</c>/<c>Add(new Run(...))</c>
    ///    rebuild, for the same reason.
    ///  - <c>ShowUsernamePanel</c>'s two title assignments are dropped: they set exactly the keys
    ///    the markup already binds.
    ///  - The OAuth flow is Core's (<c>ProviderSubscription/DiscordAccount.SignInAsync</c>); the browser
    ///    opens through <c>Launcher</c>. Success applies WPF's ApplyUserDataToSettings
    ///    (Core <c>ProfileAdopt.ApplyUserData</c>: identity, linked-tier grace, XP take-higher), then the read-only load.
    ///  - Sign in via Web polls Core <c>V2DeviceCodeService</c> as WPF did; the waits run on <see cref="Clock"/>.
    /// </summary>
    public partial class LoginDialog : Window
    {
        private const string VerificationUrl = V2DeviceCodeService.VerificationUrl;

        /// <summary>Test seams: the device-code client and the clock its poll loop waits on.</summary>
        internal static Func<V2DeviceCodeService> DeviceCodes = () => new V2DeviceCodeService();
        internal static TimeProvider Clock = TimeProvider.System;
        internal static Func<Window, string, string, Task> Tell =
            (owner, title, message) => MessageDialog.ShowAsync(owner, title, message, MessageIcon.Warning);   // WPF LoginDialog.xaml.cs:671,934,946: every login error is OK + Warning
        private CancellationTokenSource? _deviceCts;
        private string? _deviceCode;
        private DateTimeOffset _deviceCodeExpiresAt;
        /// <summary>The device-code poll loop in flight (tests await it).</summary>
        internal Task DevicePoll { get; private set; } = Task.CompletedTask;

        private const string ServerUrl = "https://codebambi-proxy.vercel.app";
        private static readonly HttpClient Http = new();
        private CancellationTokenSource? _checkCts;
        /// <summary>The provider browser flow. Closing the dialog cancels it: left running it kept the provider's
        /// callback port and its IsVerifying latch for 5 minutes, so every retry from any door silently bounced.</summary>
        private readonly CancellationTokenSource _oauthCts = new();

        /// <summary>Can the sign-in proxy be reached at all? The provider flow makes no request of its own until the
        /// browser comes back, so with no network (or in a sandbox, which refuses every remote host) it spun for the full
        /// 5-minute wait. Any HTTP answer counts as reachable. Test seam.</summary>
        internal static Func<CancellationToken, Task<bool>> ProxyReachable = async ct =>
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                using var r = await Http.GetAsync(ProviderSubscription.ProxyBaseUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                return true;
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                Log.Warning("Sign-in server unreachable: {Error}", ex.Message);
                return false;
            }
        };
        private bool _closed;
        private string? _firstProviderToken;

        // Track which provider was tried first
        private string? _firstProvider;
        private bool _isNameAvailable;
        private bool _isAccountRegisterMode;  // True = register mode, false = login mode
        private string? _pendingInviteCode;
        private string? _pendingPassword;

        private readonly StackPanel _providerPanel;
        private readonly StackPanel _accountPanel;
        private readonly StackPanel _usernamePanel;
        private readonly StackPanel _loadingPanel;
        private readonly StackPanel _deviceCodePanel;

        private readonly TextBlock _txtAccountTitle;
        private readonly TextBlock _lblInviteCodeHint;
        private readonly TextBlock _lblInviteCode;
        private readonly TextBox _txtInviteCode;
        private readonly TextBlock _lblDisplayName;
        private readonly TextBox _txtLoginDisplayName;
        private readonly TextBlock _lblPasswordConfirm;
        private readonly TextBox _txtPassword;
        private readonly TextBox _txtPasswordConfirm;
        private readonly TextBlock _txtAccountError;
        private readonly Button _btnAccountSubmit;
        private readonly TextBlock _txtAccountSubmitLabel;
        private readonly Run _runToggleLead;
        private readonly Run _runToggleLink;

        private readonly TextBox _txtUsername;
        private readonly TextBlock _txtAvailability;
        private readonly Button _btnConfirmUsername;

        private readonly TextBlock _txtLoadingMessage;

        private readonly TextBlock _txtDeviceCode;
        private readonly TextBox _txtVerificationUrl;
        private readonly TextBlock _txtDeviceStatus;

        private readonly Button _btnLoginDiscord;
        private readonly Button _btnLoginPatreon;

        /// <summary>
        /// Result of the login process
        /// </summary>
        public LoginResult? Result { get; private set; }

        public class LoginResult
        {
            public bool Success { get; set; }
            public bool IsLegacyUser { get; set; }
            public bool ShouldShowOgWelcome { get; set; }
            public string? UnifiedId { get; set; }
            public string? DisplayName { get; set; }
            public bool? ServerNeedsDisplayName { get; set; }
            public string? Provider { get; set; }
            public string? LinkedProvider { get; set; }
        }

        public LoginDialog()
        {
            AvaloniaXamlLoader.Load(this);

            _providerPanel = this.FindControl<StackPanel>("ProviderPanel")!;
            _accountPanel = this.FindControl<StackPanel>("AccountPanel")!;
            _usernamePanel = this.FindControl<StackPanel>("UsernamePanel")!;
            _loadingPanel = this.FindControl<StackPanel>("LoadingPanel")!;
            _deviceCodePanel = this.FindControl<StackPanel>("DeviceCodePanel")!;

            _txtAccountTitle = this.FindControl<TextBlock>("TxtAccountTitle")!;
            _lblInviteCodeHint = this.FindControl<TextBlock>("LblInviteCodeHint")!;
            _lblInviteCode = this.FindControl<TextBlock>("LblInviteCode")!;
            _txtInviteCode = this.FindControl<TextBox>("TxtInviteCode")!;
            _lblDisplayName = this.FindControl<TextBlock>("LblDisplayName")!;
            _txtLoginDisplayName = this.FindControl<TextBox>("TxtLoginDisplayName")!;
            _lblPasswordConfirm = this.FindControl<TextBlock>("LblPasswordConfirm")!;
            _txtPassword = this.FindControl<TextBox>("TxtPassword")!;
            _txtPasswordConfirm = this.FindControl<TextBox>("TxtPasswordConfirm")!;
            _txtAccountError = this.FindControl<TextBlock>("TxtAccountError")!;
            _btnAccountSubmit = this.FindControl<Button>("BtnAccountSubmit")!;
            _txtAccountSubmitLabel = this.FindControl<TextBlock>("TxtAccountSubmitLabel")!;

            // FindControl cannot reach a Run - it is an Inline, not a Control - so the two loc Runs
            // come off the collection by position. Index 1 is the literal single space between them.
            var toggle = this.FindControl<TextBlock>("TxtAccountToggle")!;
            _runToggleLead = (Run)toggle.Inlines![0];
            _runToggleLink = (Run)toggle.Inlines![2];

            _txtUsername = this.FindControl<TextBox>("TxtUsername")!;
            _txtAvailability = this.FindControl<TextBlock>("TxtAvailability")!;
            _btnConfirmUsername = this.FindControl<Button>("BtnConfirmUsername")!;

            _txtLoadingMessage = this.FindControl<TextBlock>("TxtLoadingMessage")!;

            _txtDeviceCode = this.FindControl<TextBlock>("TxtDeviceCode")!;
            _txtVerificationUrl = this.FindControl<TextBox>("TxtVerificationUrl")!;
            _txtDeviceStatus = this.FindControl<TextBlock>("TxtDeviceStatus")!;

            _btnLoginDiscord = this.FindControl<Button>("BtnLoginDiscord")!;
            _btnLoginPatreon = this.FindControl<Button>("BtnLoginPatreon")!;

            // Handlers live here rather than in markup, per the porting convention.
            _btnLoginDiscord.Click += (_, _) => TryLoginWithProvider("discord");
            _btnLoginPatreon.Click += (_, _) => TryLoginWithProvider("patreon");
            this.FindControl<Button>("BtnLoginSubscribeStar")!.Click += (_, _) => TryLoginWithProvider("substar");
            this.FindControl<Button>("BtnLoginAccount")!.Click += (_, _) => ShowAccountPanel(isRegister: false);
            this.FindControl<Button>("BtnLoginDeviceCode")!.Click += (_, _) => BtnLoginDeviceCode_Click();

            _btnAccountSubmit.Click += (_, _) => BtnAccountSubmit_Click();
            toggle.PointerPressed += (_, e) => { e.Handled = true; ShowAccountPanel(!_isAccountRegisterMode); };
            this.FindControl<TextBlock>("BtnAccountBack")!.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                ClearSensitiveData();
                ShowProviderSelection();
            };

            _txtUsername.TextChanged += TxtUsername_TextChanged;
            _btnConfirmUsername.Click += (_, _) => BtnConfirmUsername_Click();

            this.FindControl<Button>("BtnDeviceCodeCopy")!.Click += (_, _) => BtnDeviceCodeCopy_Click();
            this.FindControl<Button>("BtnDeviceCodeOpenBrowser")!.Click += (_, _) => OpenVerificationUrl();
            this.FindControl<TextBlock>("BtnDeviceCodeCancel")!.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                _deviceCts?.Cancel();
                _deviceCode = null;
                ShowProviderSelection();
            };

            this.FindControl<Button>("BtnCancel")!.Click += (_, _) => BtnCancel_Click();

            // WPF's CharacterCasing="Upper". Assigning the same string does not re-raise
            // TextChanged, so this cannot loop.
            _txtInviteCode.TextChanged += (_, _) =>
            {
                var text = _txtInviteCode.Text;
                if (string.IsNullOrEmpty(text)) return;
                var upper = text.ToUpperInvariant();
                if (upper == text) return;
                var caret = _txtInviteCode.CaretIndex;
                _txtInviteCode.Text = upper;
                _txtInviteCode.CaretIndex = caret;
            };

            PointerPressed += Window_PointerPressed;

            // Cancel any in-flight availability check on dialog close so alt+F4 / parent .Close() /
            // session-end don't leave an orphan task running against a hidden window. The WPF
            // original guarded its device-code poll loop here for the same reason.
            Closed += (_, _) =>
            {
                _closed = true;
                _oauthCts.Cancel();
                _deviceCts?.Cancel();
                _checkCts?.Cancel();
                _checkCts?.Dispose();
                _checkCts = null;
            };
        }

        private void Window_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        }

        /// <summary>Rebind a control's Text to a loc key, rather than assigning the string. A local
        /// value would win over the {loc:Str} binding until the next language change and then be
        /// silently replaced - see the porting notes in CLAUDE.md.</summary>
        private static void BindLoc(TextBlock target, string key) =>
            target.Bind(TextBlock.TextProperty, LocBinding(key));

        private static void BindLoc(Run target, string key) =>
            target.Bind(Run.TextProperty, LocBinding(key));

        private static Binding LocBinding(string key) => new($"[{key}]")
        {
            Source = LocalizationManager.Instance,
            Mode = BindingMode.OneWay,
        };

        /// <summary>Clear all sensitive data from memory and UI fields.</summary>
        private void ClearSensitiveData()
        {
            _pendingInviteCode = null;
            _pendingPassword = null;
            _txtPassword.Text = "";
            _txtPasswordConfirm.Text = "";
            _checkCts?.Cancel();
            _checkCts?.Dispose();
            _checkCts = null;
        }

        #region Provider Selection

        private async void TryLoginWithProvider(string provider)
        {
            ShowLoading(Loc.GetF("login_connecting_to_provider", provider));

            try
            {
                // Start OAuth flow (Core); the browser opens through Avalonia's Launcher (xdg-open on Linux).
                // WPF's failure copy, now instead of after a 5-minute spinner.
                if (!await ProxyReachable(_oauthCts.Token)) { await ShowError(Loc.Get("login_failed_please_try_again")); return; }

                var purpose = provider == "discord" ? "sign in with Discord" : provider == "substar" ? "sign in with SubscribeStar" : "sign in with Patreon";
                Action<string> open = url => _ = OpenBrowserAsync(url, purpose);
                string? accessToken;
                if (provider == "discord")
                {
                    if (AccountSeed.Discord is not { } discord) { await ShowError(Loc.Get("login_discord_service_not_available")); return; }
                    await discord.SignInAsync(open, _oauthCts.Token);
                    accessToken = discord.GetAccessToken();
                }
                else
                {
                    var sub = provider == "substar" ? AccountSeed.SubscribeStar : AccountSeed.Patreon;
                    if (sub is null)
                    {
                        await ShowError(provider == "substar" ? "SubscribeStar service not available." : Loc.Get("login_patreon_service_not_available"));
                        return;
                    }
                    await sub.SignInAsync(open, _oauthCts.Token);
                    accessToken = sub.GetAccessToken();
                }

                // Closed while the browser was open: a late consent must not sign in (or clear progression) behind the user's back.
                if (_closed) { AccountSeed.LogoutProvider(provider); return; }

                if (string.IsNullOrEmpty(accessToken))
                {
                    ShowProviderSelection();
                    return;
                }

                ShowLoading(Loc.Get("login_checking_account"));

                // Try V2 authentication
                var v2Auth = new V2AuthService();
                var authResponse = provider switch
                {
                    "discord" => await v2Auth.AuthenticateWithDiscordAsync(accessToken),
                    "substar" => await v2Auth.AuthenticateWithSubstarAsync(accessToken),
                    _ => await v2Auth.AuthenticateWithPatreonAsync(accessToken),
                };

                if (!authResponse.Success)
                {
                    await ShowError(SanitizeError(authResponse.Error));
                    return;
                }

                if (authResponse.User != null && !authResponse.NeedsRegistration)
                {
                    // Existing user found - success!
                    Succeed(authResponse.User, authResponse.AuthToken, provider, authResponse.User.IsSeason0Og);
                    return;
                }

                // An existing account carries this provider's email: ask rather than mint a twin
                // (WPF AccountService.ConfirmCreateNewDespiteExistingAccount; default No).
                if (authResponse.CanAutoLink && !await ConfirmCreateNewDespiteExistingAccount(this, provider, authResponse.AutoLinkDisplayName))
                {
                    AccountSeed.LogoutProvider(provider);
                    ShowProviderSelection();
                    return;
                }

                // User needs registration - go straight to username picker
                _firstProvider = provider;
                _firstProviderToken = accessToken;
                ShowUsernamePanel();
            }
            catch (OperationCanceledException)
            {
                ShowProviderSelection();
            }
            catch (TimeoutException) when (_closed)
            {
                // Core ends a cancelled wait as a timeout; here that is the dialog closing, not a failure.
                Log.Information("{Provider} sign-in stopped: the login dialog closed", provider);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Login failed for {Provider}", provider);
                await ShowError(Loc.Get("login_failed_please_try_again"));
            }
        }

        /// <summary>WPF BrowserLauncher.OpenUrlOrPrompt: on failure the link goes to the clipboard and the user is told
        /// where it went. The listener keeps waiting.</summary>
        internal async Task OpenBrowserAsync(string url, string purpose)
        {
            // A sandbox never opens a real provider page unless a loopback override points it home (ExternalOpener).
            if (!ExternalOpener.Allowed(url)) return;
            if (await ExternalOpener.OpenAsync(this, url)) return;
            if (_closed) return;
            await MessageDialog.ShowLinkCopiedAsync(this, url, purpose);
        }

        /// <summary>Also the shell's pending registration (MainShellWindow.PendingRegistration.cs), as WPF shares it.</summary>
        internal static async Task<bool> ConfirmCreateNewDespiteExistingAccount(Window owner, string provider, string? existingDisplayName)
        {
            var label = provider switch { "patreon" => "Patreon", "discord" => "Discord", "substar" => "SubscribeStar", _ => provider };
            var body = string.IsNullOrWhiteSpace(existingDisplayName)
                ? Loc.GetF("account_existing_email_prompt_unnamed", label)
                : Loc.GetF("account_existing_email_prompt", label, existingDisplayName);
            return await MessageDialog.AskYesNoAsync(owner, Loc.Get("account_existing_email_title"), body, MessageIcon.Question, defaultNo: true);
        }

        #endregion

        #region Username Entry

        private void ShowUsernamePanel()
        {
            _providerPanel.IsVisible = false;
            _loadingPanel.IsVisible = false;
            _usernamePanel.IsVisible = true;
            _accountPanel.IsVisible = false;
            _deviceCodePanel.IsVisible = false;

            _btnConfirmUsername.IsEnabled = true;
            _txtUsername.Focus();
        }

        private async void TxtUsername_TextChanged(object? sender, TextChangedEventArgs e)
        {
            var name = (_txtUsername.Text ?? "").Trim();

            _checkCts?.Cancel();
            _checkCts?.Dispose();
            _checkCts = new CancellationTokenSource();
            var token = _checkCts.Token;

            if (string.IsNullOrWhiteSpace(name))
            {
                SetAvailabilityStatus(Loc.Get("login_enter_unique_name"), Brushes.Gray, false);
                return;
            }

            if (name.Length < 3)
            {
                SetAvailabilityStatus(Loc.Get("login_name_min_3_chars"), Brushes.Orange, false);
                return;
            }

            if (name.Length > 30)
            {
                SetAvailabilityStatus(Loc.Get("login_name_max_30_chars"), Brushes.Orange, false);
                return;
            }

            SetAvailabilityStatus(Loc.Get("login_checking"), Brushes.Gray, false);

            try
            {
                await Task.Delay(400, token);
                if (token.IsCancellationRequested) return;

                var check = await CheckNameAvailabilityAsync(name);

                // A busy server (429) is not "taken": keep "Checking..." and ask again after its retry_after, while the
                // typed name stays the same (the token is cancelled by the next keystroke). Bounded: about a minute.
                for (var round = 0; check.Answer == NameCheckAnswer.Busy && round < NameCheckBusyRounds; round++)
                {
                    if (token.IsCancellationRequested) return;
                    await Task.Delay(TimeSpan.FromSeconds(check.RetryAfterSeconds), token);
                    if (token.IsCancellationRequested) return;
                    check = await CheckNameAvailabilityAsync(name);
                }

                if (token.IsCancellationRequested) return;

                if (check.Answer == NameCheckAnswer.Available)
                {
                    SetAvailabilityStatus(Loc.GetF("login_name_available", name), Brushes.LightGreen, true);
                }
                else if (check.Answer == NameCheckAnswer.Taken)
                {
                    SetAvailabilityStatus(Loc.GetF("login_name_already_taken", name), Brushes.Orange, false);
                }
                else
                {
                    SetAvailabilityStatus(Loc.Get("login_error_checking_name"), Brushes.Orange, false);
                }
            }
            catch (TaskCanceledException) { }
            catch (Exception)
            {
                SetAvailabilityStatus(Loc.Get("login_error_checking_name"), Brushes.Orange, false);
            }
        }

        private void SetAvailabilityStatus(string message, IBrush color, bool available)
        {
            _txtAvailability.Text = message;
            _txtAvailability.Foreground = color;
            _isNameAvailable = available;
            _btnConfirmUsername.IsEnabled = available;
        }

        /// <summary>What a name check said: free, taken, busy (ask again later) or could not check.</summary>
        internal enum NameCheckAnswer { Available, Taken, Busy, Failed }

        /// <summary>How many busy answers in a row are waited out before the step says it could not check.</summary>
        internal const int NameCheckBusyRounds = 12;

        /// <summary>
        /// Pure reading of a name check's answer (review F1). "Taken" only when the server said so: a 200 with
        /// <c>available:false</c>, or a 400 that carries <c>available:false</c> (the server's length rule). A 429 is
        /// busy, with its <c>retry_after</c> seconds clamped to 1..10 (5 when absent). Anything else could not check.
        /// </summary>
        internal static (NameCheckAnswer Answer, int RetryAfterSeconds) ReadNameCheck(int status, string? body)
        {
            JObject? json = null;
            try { if (!string.IsNullOrWhiteSpace(body)) json = JObject.Parse(body); }
            catch (Exception) { json = null; }

            if (status == 429)
            {
                var seconds = 5;
                var ra = json?["retry_after"];
                if (ra is { Type: JTokenType.Integer or JTokenType.Float })
                {
                    var v = (double)ra;
                    if (!double.IsNaN(v) && !double.IsInfinity(v)) seconds = (int)Math.Ceiling(Math.Clamp(v, 1, 10));
                }
                return (NameCheckAnswer.Busy, Math.Clamp(seconds, 1, 10));
            }

            var available = json?["available"];
            var said = available is { Type: JTokenType.Boolean } ? (bool?)(bool)available : null;
            if (status == 200 && said is bool free) return (free ? NameCheckAnswer.Available : NameCheckAnswer.Taken, 0);
            if (status == 400 && said == false) return (NameCheckAnswer.Taken, 0);
            return (NameCheckAnswer.Failed, 0);
        }

        private async Task<(NameCheckAnswer Answer, int RetryAfterSeconds)> CheckNameAvailabilityAsync(string name)
        {
            try
            {
                // Invite + SubscribeStar use the unauthenticated check; Discord and Patreon their authed ones (WPF LoginDialog).
                var endpoint = _firstProvider is "invite" or "substar"
                    ? $"{ServerUrl}/v2/auth/check-name?name={Uri.EscapeDataString(name)}"
                    : _firstProvider == "discord"
                        ? $"{ServerUrl}/user/check-display-name-discord?name={Uri.EscapeDataString(name)}"
                        : $"{ServerUrl}/user/check-display-name?name={Uri.EscapeDataString(name)}";

                var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                if (!string.IsNullOrEmpty(_firstProviderToken))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _firstProviderToken);

                var response = await Http.SendAsync(request);
                return ReadNameCheck((int)response.StatusCode, await response.Content.ReadAsStringAsync());
            }
            catch (Exception ex)
            {
                Log.Warning("Name availability check failed: {Error}", ex.Message);
                return (NameCheckAnswer.Failed, 0);
            }
        }

        private async void BtnConfirmUsername_Click()
        {
            if (!_isNameAvailable) return;

            // Invite code registration doesn't use _firstProviderToken
            if (_firstProvider != "invite" && string.IsNullOrEmpty(_firstProviderToken)) return;

            var displayName = (_txtUsername.Text ?? "").Trim();

            // Disable button during async (audit C2)
            _btnConfirmUsername.IsEnabled = false;
            ShowLoading(Loc.Get("login_creating_account"));

            try
            {
                var v2Auth = new V2AuthService();
                V2AuthService.V2AuthResponse authResponse;

                if (_firstProvider == "invite")
                {
                    if (string.IsNullOrEmpty(_pendingInviteCode) || string.IsNullOrEmpty(_pendingPassword))
                    {
                        ClearSensitiveData();
                        await ShowError(Loc.Get("login_session_expired"));
                        return;
                    }
                    authResponse = await v2Auth.RegisterAsync(_pendingInviteCode, displayName, _pendingPassword);
                    ClearSensitiveData(); // Clear immediately after use (audit C1)
                }
                else if (_firstProvider == "discord")
                    authResponse = await v2Auth.AuthenticateWithDiscordAsync(_firstProviderToken!, displayName);
                else if (_firstProvider == "substar")
                    authResponse = await v2Auth.AuthenticateWithSubstarAsync(_firstProviderToken!, displayName);
                else
                    authResponse = await v2Auth.AuthenticateWithPatreonAsync(_firstProviderToken!, displayName);

                if (authResponse.Success && authResponse.User != null)
                {
                    Succeed(authResponse.User, authResponse.AuthToken, _firstProvider, legacy: false, trustServerName: false);
                }
                else
                {
                    ClearSensitiveData();
                    await ShowError(SanitizeError(authResponse.Error));
                }
            }
            catch (Exception ex)
            {
                ClearSensitiveData();
                Log.Error(ex, "Failed to create account");
                await ShowError(Loc.Get("login_failed_to_create_account"));
            }
        }

        #endregion

        #region Account Login (Invite Code + Password)

        private void ShowAccountPanel(bool isRegister)
        {
            _isAccountRegisterMode = isRegister;

            _providerPanel.IsVisible = false;
            _loadingPanel.IsVisible = false;
            _usernamePanel.IsVisible = false;
            _accountPanel.IsVisible = true;
            _deviceCodePanel.IsVisible = false;

            // Clear all fields
            _txtInviteCode.Text = "";
            _txtLoginDisplayName.Text = "";
            _txtPassword.Text = "";
            _txtPasswordConfirm.Text = "";
            _txtAccountError.Text = "";
            _btnAccountSubmit.IsEnabled = true;

            if (isRegister)
            {
                BindLoc(_txtAccountTitle, "label_create_account");
                BindLoc(_txtAccountSubmitLabel, "btn_next");

                // Show invite code + password + confirm; hide display name
                _lblInviteCodeHint.IsVisible = true;
                _lblInviteCode.IsVisible = true;
                _txtInviteCode.IsVisible = true;
                _lblDisplayName.IsVisible = false;
                _txtLoginDisplayName.IsVisible = false;
                _lblPasswordConfirm.IsVisible = true;
                _txtPasswordConfirm.IsVisible = true;

                BindLoc(_runToggleLead, "login_already_have_account");
                BindLoc(_runToggleLink, "btn_login");

                _txtInviteCode.Focus();
            }
            else
            {
                BindLoc(_txtAccountTitle, "btn_login");
                BindLoc(_txtAccountSubmitLabel, "btn_login");

                // Show display name + password; hide invite code + confirm
                _lblInviteCodeHint.IsVisible = false;
                _lblInviteCode.IsVisible = false;
                _txtInviteCode.IsVisible = false;
                _lblDisplayName.IsVisible = true;
                _txtLoginDisplayName.IsVisible = true;
                _lblPasswordConfirm.IsVisible = false;
                _txtPasswordConfirm.IsVisible = false;

                BindLoc(_runToggleLead, "login_dont_have_account");
                BindLoc(_runToggleLink, "btn_create_account");

                _txtLoginDisplayName.Focus();
            }
        }

        private void BtnAccountSubmit_Click()
        {
            var password = _txtPassword.Text ?? "";

            // Validate password (shared for both modes)
            if (password.Length < 8)
            {
                _txtAccountError.Text = Loc.Get("label_password_must_be_at_least_8_characters");
                return;
            }

            // Disable button during async (audit C2)
            _btnAccountSubmit.IsEnabled = false;

            if (_isAccountRegisterMode)
            {
                var inviteCode = (_txtInviteCode.Text ?? "").Trim();

                // Validate invite code
                if (string.IsNullOrWhiteSpace(inviteCode))
                {
                    _txtAccountError.Text = Loc.Get("label_please_enter_your_invite_code");
                    _btnAccountSubmit.IsEnabled = true;
                    return;
                }

                // Validate confirm password
                if ((_txtPasswordConfirm.Text ?? "") != password)
                {
                    _txtAccountError.Text = Loc.Get("label_passwords_do_not_match");
                    _btnAccountSubmit.IsEnabled = true;
                    return;
                }

                // Save credentials and go to username panel
                _pendingInviteCode = inviteCode;
                _pendingPassword = password;
                _firstProvider = "invite";
                ShowUsernamePanel();
            }
            else
            {
                var displayName = (_txtLoginDisplayName.Text ?? "").Trim();

                // Validate display name
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    _txtAccountError.Text = Loc.Get("label_please_enter_your_display_name");
                    _btnAccountSubmit.IsEnabled = true;
                    return;
                }

                // Login mode
                TryAccountLogin(displayName, password);
            }
        }

        private async void TryAccountLogin(string displayName, string password)
        {
            ShowLoading(Loc.Get("login_logging_in"));

            try
            {
                var authResponse = await new V2AuthService().LoginAsync(displayName, password);

                // Clear password from memory immediately after use (audit C1)
                ClearSensitiveData();

                if (authResponse.Success && authResponse.User != null)
                {
                    Succeed(authResponse.User, authResponse.AuthToken, "account", legacy: false, trustServerName: false);
                    return;
                }
                ShowAccountPanel(_isAccountRegisterMode);
                _txtLoginDisplayName.Text = displayName;
                _txtAccountError.Text = authResponse.Success
                    ? Loc.Get("label_unexpected_response_from_server")
                    : SanitizeError(authResponse.Error);
            }
            catch (Exception ex)
            {
                ClearSensitiveData();
                Log.Error(ex, "Account login failed");
                ShowAccountPanel(_isAccountRegisterMode);
                _txtLoginDisplayName.Text = displayName;
                _txtAccountError.Text = Loc.Get("label_login_failed_please_try_again");
            }
        }

        #endregion

        #region UI Helpers

        private void ShowProviderSelection()
        {
            _providerPanel.IsVisible = true;
            _loadingPanel.IsVisible = false;
            _usernamePanel.IsVisible = false;
            _accountPanel.IsVisible = false;
            _deviceCodePanel.IsVisible = false;
            _btnLoginDiscord.IsEnabled = true;
            _btnLoginPatreon.IsEnabled = true;
        }

        /// <summary>The message is composed at runtime (Loc.GetF), so this assigns rather than
        /// rebinds; the label's {loc:Str} default returns on the next language change, which is the
        /// caveat in CLAUDE.md and is harmless for a transient status line.</summary>
        private void ShowLoading(string message)
        {
            _txtLoadingMessage.Text = message;
            _providerPanel.IsVisible = false;
            _loadingPanel.IsVisible = true;
            _usernamePanel.IsVisible = false;
            _accountPanel.IsVisible = false;
            _deviceCodePanel.IsVisible = false;
        }

        /// <summary>Sanitize server error messages before showing to user (audit C3).</summary>
        private static string SanitizeError(string? error)
        {
            if (string.IsNullOrEmpty(error)) return "An error occurred";
            // Strip anything that looks like internal info (stack traces, paths, Redis keys)
            if (error.Contains("ECONNREFUSED") || error.Contains("Redis") || error.Contains("redis")
                || error.Contains("stack") || error.Contains("\\") || error.Contains("/api/"))
                return "Server error. Please try again later.";
            return error;
        }

        private async Task ShowError(string message)
        {
            // A 5-minute OAuth timeout can land after the dialog closed; a dialog on a closed owner throws and kills the app.
            if (_closed) { Log.Warning("Login error after the dialog closed: {Message}", message); return; }
            await Tell(this, Loc.Get("title_error"), message);
            ShowProviderSelection();
        }

        /// <summary>The success tail every WPF path shares: the WPF ApplyUserDataToSettings adopt (Core), the read-only
        /// profile load, the session's unified id, the provider's copy of it, the result.</summary>
        /// <summary>The read-only profile load Succeed started (tests await it).</summary>
        internal Task ProfileLoad { get; private set; } = Task.CompletedTask;

        // trustServerName: WPF LoginDialog.xaml.cs:227/915 pass the server's needs_display_name; register/first-provider (:430) and
        // account (:614) sign-ins do not, so the ask falls back to the empty-name check there.
        internal void Succeed(V2AuthService.V2User user, string? authToken, string? provider, bool legacy, bool trustServerName = true)
        {
            if (_closed) { Log.Warning("Sign-in finished after the login dialog closed; ignored"); return; }
            // WPF MainWindow.Login.cs:110-141: a PROVEN different account never inherits the last one's progression.
            ClearIfOtherAccount(user.UnifiedId, provider);
            AccountSeed.ApplyLoginUserData(CoreSettings.Current, user, authToken, DateTime.UtcNow);
            // WPF V2AuthServiceHead: an invite week rides its own exact end date (main 6f5e76610).
            ConditioningControlPanel.Services.Invites.InviteRules.ApplyGrant(CoreSettings.Current, ConditioningControlPanel.Services.Invites.InviteRules.ParseUtc(user.InviteGrantUntilRaw), DateTime.UtcNow);
            Controls.Invites.InvitePanel.ArmExpiry();
            if (!string.IsNullOrEmpty(authToken)) CoreSettings.Current.MergedSignInPending = false;
            CoreSettings.Save();
            CoreAccount.UnifiedUserId = user.UnifiedId; // before the load: its push is gated on signed in
            ProfileLoad = AccountSeed.PostLoginAsync(); // WPF MainWindow.Login.cs:155-187

            // WPF UpdateServiceProperties
            if (provider == "patreon" && AccountSeed.Patreon is { } p) { p.UnifiedUserId = user.UnifiedId; p.DisplayName = user.DisplayName; }
            else if (provider == "substar" && AccountSeed.SubscribeStar is { } ss) { ss.UnifiedUserId = user.UnifiedId; ss.DisplayName = user.DisplayName; }
            else if (provider == "discord" && AccountSeed.Discord is { } d) { d.UnifiedUserId = user.UnifiedId; d.CustomDisplayName = user.DisplayName; }

            Result = new LoginResult
            {
                Success = true,
                IsLegacyUser = legacy,
                ShouldShowOgWelcome = legacy && CoreSettings.Current.HasShownOgWelcome != true,
                UnifiedId = user.UnifiedId,
                DisplayName = user.DisplayName,
                ServerNeedsDisplayName = trustServerName ? user.NeedsDisplayName : null,
                Provider = provider,
            };
            Close(true);
        }

        internal static void ClearIfOtherAccount(string? newId, string? provider = null)
        {
            // WPF MainWindow.Login.cs:91: an expired session nulls the stored id; the launch snapshot still names the old account.
            var previousId = CoreSettings.Current.UnifiedId ?? CoreAccount.UnifiedUserId ?? AccountSeed.LastKnownUnifiedId;
            if (!string.IsNullOrEmpty(previousId) && !string.IsNullOrEmpty(newId) && previousId != newId)
            {
                // LastKnownUnifiedId can refer to an earlier logout. Save any newer
                // guest edit on the offline shelf before clearing progression.
                if (string.IsNullOrEmpty(CoreSettings.Current.ProfileEquipAccount))
                    ProfileEquipSync.PrepareAccount(newId);
                ProfileEquipSync.LeaveAccount(previousId);
                ProfileAdopt.RecordProgress(CoreSettings.Current, previousId, "another account");
                ProgressionClear.Apply(CoreSettings.Current, clearMigration: true);
                // Row B247: the paid days left belong to the account that paid. What this sign-in's own provider just
                // confirmed was stamped before we knew the account, so it is given back.
                CoreSettings.Current.PatreonPremiumValidUntil = CoreSettings.Current.PatreonLabValidUntil = null;
                if ((provider == "patreon" ? AccountSeed.Patreon : provider == "substar" ? AccountSeed.SubscribeStar : null) is { IsAuthenticated: true } own)
                    EntitlementTierRule.ExtendGrace(CoreSettings.Current,
                        Math.Max((int)own.CurrentTier, own.IsWhitelisted ? provider == "substar" ? 2 : 1 : 0), DateTime.UtcNow);
                App.Achievements?.Reset();
                AccountSeed.Sync?.Reset();
                LoginStreakHead.ClearProfile(); // the old account's cached cloud streak never reaches the new one
                // WPF MainWindow.Login.cs:139-141 (restack b164, #3916): the quest file belongs to the previous
                // account, so the new account's profile load wipes it and generates fresh ones afterwards
                // (AccountSeed.ClaimLocalQuests), one path for every sign-in route.
                App.Quests?.StampOwner(previousId);
            }
            else ProfileEquipSync.PrepareAccount(newId);
            if (!string.IsNullOrEmpty(newId)) App.SwitchDayLog(newId);
        }

        private void BtnCancel_Click()
        {
            // Logout any providers that were authenticated during this flow
            AccountSeed.LogoutProvider(_firstProvider);

            // Stop device-code polling if it's running.
            _deviceCts?.Cancel();
            _deviceCode = null;

            // Clear sensitive data (audit C1)
            ClearSensitiveData();

            Result = null;
            Close(false);
        }

        #endregion

        #region SP3 Device-Code Flow

        private async void BtnLoginDeviceCode_Click()
        {
            ShowLoading(Loc.Get("login_device_generating"));
            try
            {
                var resp = await DeviceCodes().InitiateAsync();
                if (_closed) return;
                if (!resp.Success || string.IsNullOrEmpty(resp.Code))
                {
                    await ShowError(SanitizeError(resp.Error));
                    return;
                }

                _deviceCode = resp.Code;
                _deviceCodeExpiresAt = resp.ExpiresAt;

                ShowDeviceCodePanel(resp.Code);
                OpenVerificationUrl();

                _deviceCts?.Cancel();
                _deviceCts?.Dispose();
                _deviceCts = new CancellationTokenSource();
                DevicePoll = PollDeviceCodeLoopAsync(_deviceCts.Token);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[DeviceCode] Initiate exception");
                await ShowError(Loc.Get("login_failed_please_try_again"));
            }
        }

        private void ShowDeviceCodePanel(string code)
        {
            _providerPanel.IsVisible = false;
            _loadingPanel.IsVisible = false;
            _usernamePanel.IsVisible = false;
            _accountPanel.IsVisible = false;
            _deviceCodePanel.IsVisible = true;

            // Display 6-char code as "ABC-DEF" for legibility.
            _txtDeviceCode.Text = code.Length == 6
                ? $"{code[..3]}-{code[3..]}"
                : code;
            _txtVerificationUrl.Text = VerificationUrl;
            _txtDeviceStatus.Text = Loc.Get("login_device_waiting");
        }

        /// <summary>WPF used Process.Start with UseShellExecute; Avalonia's Launcher is the
        /// cross-platform equivalent and needs no shell assumptions.</summary>
        private async void OpenVerificationUrl()
        {
            await ExternalOpener.OpenAsync(this, VerificationUrl);   // best effort; a sandbox never opens a real page
        }

        /// <summary>WPF PollDeviceCodeLoopAsync: /v2/auth/device/poll every 3 s until confirmed, expired or
        /// failed; 429/503/unknown back off (doubling, 30 s cap); five unknowns in a row give up.</summary>
        private async Task PollDeviceCodeLoopAsync(CancellationToken ct)
        {
            if (string.IsNullOrEmpty(_deviceCode)) return;

            var svc = DeviceCodes();
            int intervalMs = 3000;
            int consecutiveUnknown = 0;

            try
            {
                // Initial wait so the user has time to switch to the browser.
                await Task.Delay(TimeSpan.FromMilliseconds(intervalMs), Clock, ct);

                while (!ct.IsCancellationRequested)
                {
                    // Hard expiry against the server-issued expires_at.
                    if (Clock.GetUtcNow() > _deviceCodeExpiresAt)
                    {
                        await HandleDeviceCodeError(Loc.Get("login_device_expired"));
                        return;
                    }

                    var result = await svc.PollAsync(_deviceCode!, ct);
                    if (ct.IsCancellationRequested) return;

                    switch (result.Status)
                    {
                        case V2DeviceCodeService.PollStatus.Confirmed:
                            await HandleDeviceCodeConfirmed(result);
                            return;

                        case V2DeviceCodeService.PollStatus.Pending:
                            intervalMs = 3000;
                            consecutiveUnknown = 0;
                            _txtDeviceStatus.Text = Loc.Get("login_device_waiting");
                            break;

                        case V2DeviceCodeService.PollStatus.Expired:
                            await HandleDeviceCodeError(Loc.Get("login_device_expired"));
                            return;

                        case V2DeviceCodeService.PollStatus.NotFound:
                            await HandleDeviceCodeError(Loc.Get("login_device_failed"));
                            return;

                        case V2DeviceCodeService.PollStatus.RateLimited:
                        case V2DeviceCodeService.PollStatus.ServiceUnavailable:
                            intervalMs = Math.Min(intervalMs * 2, 30000);
                            _txtDeviceStatus.Text = Loc.Get("login_device_retrying");
                            break;

                        case V2DeviceCodeService.PollStatus.BadRequest:
                        case V2DeviceCodeService.PollStatus.Unauthorized:
                            await HandleDeviceCodeError(Loc.Get("login_device_failed"));
                            return;

                        case V2DeviceCodeService.PollStatus.Unknown:
                        default:
                            consecutiveUnknown++;
                            if (consecutiveUnknown >= 5)
                            {
                                await HandleDeviceCodeError(Loc.Get("login_device_lost"));
                                return;
                            }
                            intervalMs = Math.Min(intervalMs * 2, 30000);
                            _txtDeviceStatus.Text = Loc.Get("login_device_retrying");
                            break;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(intervalMs), Clock, ct);
                }
            }
            catch (OperationCanceledException) { /* user cancelled */ }
            catch (Exception ex)
            {
                Log.Error(ex, "[DeviceCode] Poll loop crashed");
                await HandleDeviceCodeError(Loc.Get("login_device_failed"));
            }
        }

        private async Task HandleDeviceCodeConfirmed(V2DeviceCodeService.PollResponse result)
        {
            if (string.IsNullOrEmpty(result.AuthToken) || string.IsNullOrEmpty(result.UnifiedId))
            {
                await HandleDeviceCodeError(Loc.Get("login_device_failed"));
                return;
            }
            _deviceCts?.Cancel();
            _deviceCode = null;

            // The full user when the server sent it (SP3 fix): the same adopt + load as every other sign-in.
            if (result.User != null)
            {
                result.User.NeedsDisplayName = result.NeedsDisplayName; // V2DeviceCodeService already falls back to user's
                Succeed(result.User, result.AuthToken, "device_code", legacy: false);
                return;
            }
            if (_closed) return;
            // Older proxy without the user piggyback: bare token + id, as WPF.
            ClearIfOtherAccount(result.UnifiedId);
            var s = CoreSettings.Current;
            s.AuthToken = result.AuthToken;
            s.UnifiedId = result.UnifiedId;
            CoreSettings.Current.MergedSignInPending = false;
            CoreSettings.Save();
            CoreAccount.UnifiedUserId = result.UnifiedId;
            ProfileLoad = AccountSeed.PostLoginAsync(); // WPF MainWindow.Login.cs:155-187
            Result = new LoginResult
            {
                Success = true,
                IsLegacyUser = false,
                ShouldShowOgWelcome = false,
                UnifiedId = result.UnifiedId,
                DisplayName = s.UserDisplayName,
                ServerNeedsDisplayName = result.NeedsDisplayName,
                Provider = "device_code",
            };
            Close(true);
        }

        /// <summary>WPF HandleDeviceCodeExpired / HandleDeviceCodeError: stop, say why, back to the providers.</summary>
        private Task HandleDeviceCodeError(string message)
        {
            _deviceCts?.Cancel();
            _deviceCode = null;
            return ShowError(message);
        }

        private async void BtnDeviceCodeCopy_Click()
        {
            if (string.IsNullOrEmpty(_deviceCode)) return;
            try
            {
                if (Clipboard is null) return;
                await Clipboard.SetTextAsync(_deviceCode);
                _txtDeviceStatus.Text = Loc.Get("login_device_copied");
            }
            catch (Exception)
            {
                // Clipboard can be locked by another app - say nothing, the button just won't confirm.
            }
        }

        #endregion
    }
}
