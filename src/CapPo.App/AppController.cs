using CapPo.App.RunModes;
using CapPo.App.Tray;
using CapPo.Core.Detection;
using CapPo.Core.Network;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace CapPo.App;

/// <summary>
/// Runs CapPo in one of two ways, on the UI thread:
/// <list type="bullet">
/// <item>Tray app (Always running, or opened from Start): an icon in the notification area; checks on network
/// changes and every few minutes; opens the sign-in window when a portal shows up. In On demand mode it ends once
/// its windows are closed.</item>
/// <item>One-shot (<c>--check</c>, from On demand mode's trigger, once a portal was found): the sign-in window only,
/// exiting once online or when the window is closed. Opening CapPo from Start meanwhile turns it into the tray app.</item>
/// </list>
/// </summary>
internal sealed class AppController
{
    private readonly Engine _engine;
    private readonly PortalMonitor _monitor;
    private TrayController? _tray;
    private PortalWindow? _portal;
    private MainWindow? _main;
    private bool _oneShot;
    private bool _watchingConnectivity;
    private bool _reportNextCheck;
    private bool _exiting;
    // The network's name and identity, looked up once per network.
    private (string? Fingerprint, string Name, NetworkIdentity? Identity) _networkName = (null, "the network", null);
    // The network whose portal was last seen: a sign-in is only one when it's that network that comes online.
    private NetworkIdentity? _portalIdentity;
    // When the UI thread was last asked to run something it hasn't yet (Environment.TickCount64), or 0.
    private long _uiAskedAt;
    private bool _uiStallLogged;
    // Windows' own DNS check while a sign-in window is open: when last made (Environment.TickCount64), what it found.
    private long _lastDnsCheck;
    private bool? _dnsThrough;
    private int _dnsMisses;
    private int _unreachableChecks;

    public AppController(Engine engine)
    {
        _engine = engine;
        _monitor = new PortalMonitor(engine.Detector, Log.Factory.CreateLogger<PortalMonitor>())
        {
            RecheckInterval = Settings.RecheckInterval,
        };
        _monitor.Checked += r =>
        {
            WatchUiThread();
            App.Dispatcher.TryEnqueue(() => OnChecked(r));
        };
        _monitor.StateChanged += r => App.Dispatcher.TryEnqueue(() => OnStateChanged(r));
        _monitor.CheckingChanged += () => App.Dispatcher.TryEnqueue(() => Changed?.Invoke());
        _monitor.SignedIn += r => App.Dispatcher.TryEnqueue(() => OnSignedIn(r));
    }

    public AppSettings Settings { get; } = AppSettings.Load();

    /// <summary>Debug builds' --pretend-dns-blocked: Windows' DNS "gets no answers" after sign-in.</summary>
    public static bool PretendDnsBlocked { get; set; }

    public LicenseInfo License { get; private set; } = LicenseInfo.Full;

    public DetectionResult? Last => _monitor.Last;

    /// <summary>When Windows refused to register the chosen mode; shown in Settings.</summary>
    public string? RunModeProblem { get; private set; }

    /// <summary>Something the window shows changed. Raised on the UI thread.</summary>
    public event Action? Changed;

    public string NetworkName => _networkName.Name;

    /// <summary>A portal waits for a sign-in that CapPo can help with: the tray and window icons show the feather.</summary>
    public bool SignInNeeded => Last?.State == NetworkState.Portal && License.IsUsable;

    /// <summary>A VPN carrying the traffic, if one is.</summary>
    private TrafficRoute? Vpn => Last?.Network?.Via is { IsVpn: true } via ? via : null;

    public string StatusTitle => !License.IsUsable
        ? "Trial ended"
        : (Last?.State, Last?.Network?.Via) switch
        {
            (null, _) => "Checking…",
            (NetworkState.Online, { IsVpn: true } via) => $"Online through a VPN ({via.Name})",
            (NetworkState.Online, { } via) => $"Online · {via.Name}",
            (NetworkState.Online, _) => $"Online · {NetworkName}",
            (NetworkState.Portal, _) => $"Sign-in needed · {NetworkName}",
            (NetworkState.Unreachable, { IsVpn: true } via) => $"No internet through the VPN ({via.Name})",
            (NetworkState.Unreachable, _) => $"No internet · {NetworkName}",
            _ => "Not connected",
        };

    public string StatusDetail
    {
        get
        {
            var simulated = _engine.IsSimulated && !Engine.IsShowcase ? " (Simulated portal.)" : "";
            if (Last is not { } last)
                return "Looking at the network." + simulated;
            var dns = last.Network is { } n ? string.Join(", ", n.DnsServers) : "";
            var every = $"CapPo checks again when the network changes, and every {Settings.RecheckMinutes} minutes.";
            var turnOffVpn = Vpn is { } vpn
                ? $" A VPN can't get past a sign-in page: turn {vpn.Name} off to sign in, then turn it back on."
                : "";
            return (last.State, last.Network?.Via) switch
            {
                (NetworkState.Online, { } via) => $"Your traffic goes through {via.Name}, over {NetworkName}. Checked at {last.CheckedAt:t}. {every}",
                (NetworkState.Online, _) => $"Checked at {last.CheckedAt:t}. {every}",
                (NetworkState.Portal, _) => $"The network wants you to sign in. Its sign-in page loads with its own DNS ({dns}), in CapPo's window only.{turnOffVpn}",
                (NetworkState.Unreachable, { IsVpn: true } via) => $"Nothing answers through {via.Name}. If {NetworkName} has a sign-in page, the VPN can't get past it: turn the VPN off, sign in, then turn it back on.",
                (NetworkState.Unreachable, _) => $"Connected, but nothing answers: {last.Detail}",
                _ => "Connect to a network to sign in to it.",
            } + simulated;
        }
    }

    public async void Start(LaunchOptions options, DetectionResult? first)
    {
        License = await StoreLicense.GetAsync();
#if STORE_BUILD
        StoreLicense.Changed += () => App.Dispatcher.TryEnqueue(() => _ = RefreshLicenseAsync());
#endif
        if (options.Check && first is not null)
        {
            _oneShot = true;
            if (!License.IsUsable)
            {
                Exit();
                return;
            }
            // Network changes matter while the window is open: On demand's trigger starts CapPo only for a portal, so
            // joining a network that's online (a phone's hotspot) would otherwise wait for the next timed check.
            _monitor.Start(watchNetwork: true, first);
            OnChecked(first);
            OnStateChanged(first);
        }
        else
        {
            EnterTrayMode(showWindow: !options.Startup);
            _monitor.Start(watchNetwork: true);
            if (options.Startup)
                _ = WarnIfNoWebViewAsync();
#if !DEBUG
            // Keeps Windows' registrations in step with the settings (and with this exe's path). Not for debug runs,
            // which would point them at a build folder.
            await ApplyRunModeAsync();
#endif
        }
    }

    // Started at login, with no window: without the WebView2 Runtime there's no sign-in window, so say so once now,
    // while the user is likely online and can install it. (A window opened by hand shows it in Settings instead, and
    // On demand checks stay quiet, or they'd say it at every network change.)
    private async Task WarnIfNoWebViewAsync()
    {
        if (WebViewEnvironment.IsInstalled)
            return;
        Log.Info("No WebView2 Runtime");
        // Give Explorer a moment at login, so the notification isn't lost.
        await Task.Delay(TimeSpan.FromSeconds(5));
        _tray?.Notify(
            "CapPo needs the WebView2 Runtime",
            "Without it, CapPo can't show sign-in pages. Open CapPo to install it.",
            warning: true,
            clicked: () => ShowMainWindow());
    }

    /// <summary>Another launch of CapPo was handed to this one.</summary>
    public void OnRedirected(ExtendedActivationKind kind, string? arguments)
    {
        var options = LaunchOptions.Parse(arguments);
        Log.Info($"Launch handed over ({kind}): {arguments}");
        // On the UI thread from a DispatcherQueue callback, where anything thrown ends the app.
        try
        {
            if (options.Check)
                CheckNow(reportResult: false);
            else if (kind != ExtendedActivationKind.StartupTask && !options.Startup)
                EnterTrayMode(showWindow: true);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Handling a launch handed over failed");
        }
    }

    public void ShowMainWindow(bool about = false)
    {
        if (_main is null)
        {
            _main = new MainWindow();
            _main.Closed += (_, _) =>
            {
                _main = null;
                ExitIfDone();
            };
        }
        _main.ShowPage(about);
        _main.ShowSignInIcon(SignInNeeded);
        _main.Activate();
    }

    /// <param name="automatic">CapPo opens it by itself (a portal showed up), rather than the user from the tray or
    /// Settings: not on a network where the user closed it.</param>
    public void ShowSignIn(bool automatic = false)
    {
        if (Last is not { State: NetworkState.Portal } last || !License.IsUsable)
            return;
        if (_portal is null)
        {
            if (automatic && SignInDismissal.Applies(_networkName.Identity))
            {
                Log.Info($"Not opening the sign-in window: closed by the user on this network at {SignInDismissal.Since:t}");
                return;
            }
            if (!automatic)
                SignInDismissal.Forget();
            var window = new PortalWindow(_engine.Detector.Proxy.Port, last, _networkName.Identity, NetworkName);
            _portal = window;
            _monitor.KeepPolling = true;
            (_lastDnsCheck, _dnsMisses, _dnsThrough) = (0, 0, null);
            window.Activity += _monitor.NoteActivity;
            window.Closed += (_, _) =>
            {
                if (window.ClosedByUser)
                    SignInDismissal.Remember(window.NetworkIdentity);
                _portal = null;
                _monitor.KeepPolling = false;
                ExitIfDone();
            };
        }
        // Already open and the portal is back after a blip: updated where it is. Brought to the front again each time,
        // it took the foreground from whatever the user was typing in, as often as a plane's Wi-Fi flickers.
        else if (automatic)
            return;
        _portal.Present();
    }

    /// <summary>A check is running: Settings says so, and Check now waits for it.</summary>
    public bool IsChecking => _monitor.IsChecking;

    public void CheckNow(bool reportResult)
    {
        // One running already: its result is as fresh. Asking again would only queue another (slow, on a dead network).
        if (_monitor.IsChecking)
        {
            _reportNextCheck |= reportResult;
            return;
        }
        _reportNextCheck = reportResult;
        _monitor.CheckNow();
    }

    public async Task SetModeAsync(RunMode mode)
    {
        Settings.Mode = mode;
        Settings.Save();
        await ApplyRunModeAsync();
    }

    public async Task SetLaunchAtLoginAsync(bool on)
    {
        Settings.LaunchAtLogin = on;
        Settings.Save();
        await ApplyRunModeAsync();
    }

    public void SetSavePasswords(bool on)
    {
        Settings.SavePasswords = on;
        Settings.Save();
        Log.Info(on ? "The sign-in window offers to save passwords" : "The sign-in window doesn't save passwords");
        // An open window follows at once; saved ones are deleted when a window next starts.
        _portal?.ApplyPasswordSetting(on);
    }

    public void SetSignInCloseSeconds(int seconds)
    {
        Settings.SignInCloseSeconds = seconds;
        Settings.Save();
        Log.Info(seconds > 0 ? $"The sign-in window closes {seconds} s after online" : "The sign-in window stays open once online");
    }

    public async Task SetRecheckAsync(int minutes)
    {
        Settings.RecheckMinutes = minutes;
        Settings.Save();
        _monitor.RecheckInterval = Settings.RecheckInterval;
        if (Settings.Mode == RunMode.OnDemand)
            await ApplyRunModeAsync();
        Changed?.Invoke();
    }

    public async Task BuyAsync()
    {
#if STORE_BUILD
        if (_main is null)
            ShowMainWindow();
        if (await StoreLicense.PurchaseAsync(_main!.Handle))
            await RefreshLicenseAsync();
#else
        await Task.CompletedTask;
#endif
    }

    /// <summary>Ends CapPo: tray icon, windows, proxy and all.</summary>
    public async void Exit()
    {
        if (_exiting)
            return;
        _exiting = true;
        Log.Info("Exiting");
        _tray?.Dispose();
        _tray = null;
        _portal?.CloseForExit();
        _main?.Close();
        await _monitor.DisposeAsync();
        await _engine.DisposeAsync();
        Application.Current.Exit();
    }

    private void EnterTrayMode(bool showWindow)
    {
        _oneShot = false;
        if (_tray is null)
        {
            try
            {
                _tray = new TrayController(this);
            }
            catch (InvalidOperationException ex)
            {
                // Without a tray icon, CapPo is a window that exits when closed.
                Log.Error(ex, "No tray icon");
            }
        }
        _monitor.WatchNetwork();
        if (!_watchingConnectivity)
        {
            // Windows' own connectivity check changing its mind (e.g. a VPN's tunnel lost its way out, which changes
            // no address) is worth a check too.
            Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += _ => _monitor.NetworkMayHaveChanged();
            _watchingConnectivity = true;
        }
        if (showWindow || _tray is null)
            ShowMainWindow();
    }

    // A one-shot run ends with its windows; so does a tray app that lost its icon, and one opened in On demand mode,
    // where Windows starts CapPo when it's needed and a copy left in the tray would only repeat its checks.
    private void ExitIfDone()
    {
        if ((_oneShot || _tray is null || Settings.Mode == RunMode.OnDemand) && _portal is null && _main is null)
            Exit();
    }

    private async Task ApplyRunModeAsync()
    {
        RunModeProblem = await RunModeSetup.ApplyAsync(Settings);
        Changed?.Invoke();
    }

#if STORE_BUILD
    private async Task RefreshLicenseAsync()
    {
        License = await StoreLicense.GetAsync();
        _tray?.Update();
        Changed?.Invoke();
        if (License.IsUsable && Last?.State == NetworkState.Portal)
            // Automatic: a license change isn't the user asking, so a window closed on this network stays closed.
            ShowSignIn(automatic: true);
    }
#endif

    private void OnChecked(DetectionResult result)
    {
        if (result.Network?.Fingerprint != _networkName.Fingerprint)
        {
            var name = Engine.NetworkName(result);
            _networkName = (result.Network?.Fingerprint, name, NetworkIdentity.Of(result.Network, name));
        }
        SignInDismissal.Observe(_networkName.Identity);
        // Unreachable twice in a row counts as the network going away (the page reloads once it's back); once doesn't,
        // since flaky networks (a plane's) miss single checks often, and a reload would wipe what the user was typing.
        _unreachableChecks = result.State == NetworkState.Unreachable ? _unreachableChecks + 1 : 0;
        if (_unreachableChecks >= 2)
            _portal?.NetworkWentAway();
        if (result.State == NetworkState.Portal && _portal is not null)
            CheckWindowsDns();
        // Wi-Fi turned off (or airplane mode): a choice, unlike a drop, so the window for that network goes. Checked
        // at every check while there's no network, since the radio may report off a moment after the drop.
        if (result.State == NetworkState.NoNetwork && _portal is { AdapterId: { } adapter } window && WifiRadio.IsOff(adapter))
            window.CloseFor("Wi-Fi is off", "Wi-Fi turned off");
        _tray?.Update();
        _main?.ShowSignInIcon(SignInNeeded);
        if (_reportNextCheck)
        {
            _reportNextCheck = false;
            _tray?.Notify(StatusTitle, StatusDetail);
        }
        Changed?.Invoke();
    }

    private void OnStateChanged(DetectionResult result)
    {
        var identity = _networkName.Identity;
        if (result.State == NetworkState.Portal)
            _portalIdentity = identity;

        // Another network than the window's: its page means nothing here. A drop (no network) isn't another network.
        if (_portal is { } window && result.State != NetworkState.NoNetwork && identity?.SameAs(window.NetworkIdentity) != true)
        {
            if (result.State == NetworkState.Portal)
            {
                window.StartOver(result, identity, NetworkName);
                (_lastDnsCheck, _dnsMisses, _dnsThrough) = (0, 0, null);
                // Another network's sign-in page: news, so to the front.
                window.Present();
            }
            else
                window.CloseFor($"Connected to {NetworkName} instead", "another network");
            return;
        }

        switch (result.State)
        {
            case NetworkState.Portal:
                // Back after a drop: the page broke meanwhile, so load it again.
                if (_portal is { LostNetwork: true } back)
                    back.StartOver(result, identity, NetworkName);
                // Opens it once per capture: closed by the user, it stays closed on this network (SignInDismissal).
                ShowSignIn(automatic: true);
                _portal?.Update(result);
                break;
            case NetworkState.Online:
                if (_portal is { } signedIn)
                    _ = AfterSignInAsync(signedIn);
                break;
            default:
                _portal?.Update(result);
                break;
        }
    }

    /// <summary>
    /// Signed in with the window open. With Windows set to encrypted DNS only, CapPo's check (which uses the network's
    /// DNS) can't tell whether apps can look names up: a network that blocks encrypted DNS leaves them with none. So
    /// Windows' DNS is asked first, a few times, since encrypted DNS can take a moment after a portal lets go. If it
    /// answers (or isn't encrypted only), the window counts down as usual; if not, it stays and says why apps fail.
    /// </summary>
    private async Task AfterSignInAsync(PortalWindow window)
    {
        window.ShowCheckingDns();
        var through = true;
        string? advice = null;
        try
        {
            (through, advice) = await Task.Run(async () =>
            {
                var report = DnsEncryptionReader.Read();
                if (PretendDnsBlocked)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3));
                    return (false, BlockedDnsAdvice(report));
                }
                if (report.Verdict != DnsVerdict.Strict)
                    return (true, null);
                return await WindowsDnsCheck.AnswersWithinAsync(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(5))
                    ? (true, null)
                    : (false, BlockedDnsAdvice(report));
            });
        }
        catch (Exception ex)
        {
            // Unsure: the usual countdown, rather than a warning that may be wrong.
            Log.Error(ex, "Couldn't check Windows' DNS after sign-in");
        }
        // Closed, replaced or captive again meanwhile: the window has moved on (it ignores a stale answer too).
        if (_portal != window || Last?.State != NetworkState.Online)
            return;
        if (through)
            window.ShowOnline(closeAfterSeconds: Settings.SignInCloseSeconds);
        else
        {
            Log.Info("Signed in, but Windows' encrypted DNS doesn't get answers on this network");
            window.ShowDnsBlocked(advice ?? "To use this network, allow unencrypted DNS in Windows' network settings, or turn on a VPN.");
        }
    }

    /// <summary>
    /// What the user can do when encrypted DNS doesn't get through, by where it's set: a setting for all Wi-Fi networks
    /// overrides each network's own, so "for this network" would be advice that does nothing there.
    /// </summary>
    private static string BlockedDnsAdvice(DnsEncryptionReport report)
    {
        if (report.Policy == DohPolicy.Required)
            return "Your organization's settings require encrypted DNS, so only a VPN may get you through here.";
        return report.Main switch
        {
            { ServersFrom: DnsServersFrom.Adapter, IsWireless: true } =>
                "Your DNS is set for all Wi-Fi networks, so to use this one, allow unencrypted fallback there (Windows' "
                + "network settings: Wi-Fi, Hardware properties) while you're here, or turn on a VPN.",
            { ServersFrom: DnsServersFrom.Adapter } =>
                "Your DNS is set for this network adapter, so to use this network, allow unencrypted fallback there (Windows' "
                + "network settings: the adapter's DNS server assignment) while you're here, or turn on a VPN.",
            { ServersFrom: DnsServersFrom.ThisWifiNetwork } =>
                "To use this network, allow unencrypted fallback in its DNS settings (Windows' network settings: this "
                + "Wi-Fi network's properties), or turn on a VPN.",
            _ => "To use this network, allow unencrypted DNS in Windows' network settings, or turn on a VPN.",
        };
    }

    /// <summary>
    /// While held with a sign-in window open, about once a minute: does Windows' own DNS get answers here? Behind a plan
    /// that lets only some apps through, that's what decides whether those apps work; the window's note says so.
    /// </summary>
    private async void CheckWindowsDns()
    {
        var now = Environment.TickCount64;
        if (_lastDnsCheck != 0 && now - _lastDnsCheck < 60_000)
            return;
        _lastDnsCheck = now;
        try
        {
            var (encrypted, answered) = await Task.Run(async () =>
            {
                var verdict = DnsEncryptionReader.Read().Verdict;
                return (verdict is DnsVerdict.Strict or DnsVerdict.Fallback, await WindowsDnsCheck.GetsThroughAsync(TimeSpan.FromSeconds(5)));
            });
            // One lost answer on a fading signal (leaving the gate) isn't "blocked": that takes two in a row.
            _dnsMisses = answered ? 0 : _dnsMisses + 1;
            if (!answered && _dnsMisses < 2)
                return;
            var through = answered;
            if (_dnsThrough != through)
                Log.Info($"Windows' {(encrypted ? "encrypted " : "")}DNS {(through ? "gets" : "doesn't get")} answers on this network");
            _dnsThrough = through;
            _portal?.ShowDns(encrypted, through);
        }
        catch (Exception ex)
        {
            // On the UI thread in an async void: anything thrown would end the app.
            Log.Error(ex, "Couldn't check Windows' DNS");
        }
    }

    private void OnSignedIn(DetectionResult result)
    {
        // Online on another network (a hotspot instead) isn't a sign-in.
        if (!_oneShot && _networkName.Identity?.SameAs(_portalIdentity) == true)
            _tray?.Notify("You're online", $"Signed in to {NetworkName}.");
    }

    /// <summary>
    /// Notes in the log when the UI thread stops answering, and when it answers again. A window that stayed open after
    /// CapPo found the network online was most likely a hung UI thread, which left no trace before.
    /// </summary>
    /// <remarks>Called on the monitor's thread at every check.</remarks>
    private void WatchUiThread()
    {
        var now = Environment.TickCount64;
        var askedAt = Interlocked.Read(ref _uiAskedAt);
        if (askedAt != 0)
        {
            var waited = now - askedAt;
            if (waited > 10_000 && !_uiStallLogged)
            {
                _uiStallLogged = true;
                Log.Info($"The UI thread hasn't answered for {waited / 1000} s");
            }
            return;
        }
        Interlocked.Exchange(ref _uiAskedAt, now);
        App.Dispatcher.TryEnqueue(() =>
        {
            var waited = Environment.TickCount64 - Interlocked.Exchange(ref _uiAskedAt, 0);
            if (_uiStallLogged || waited > 5_000)
                Log.Info($"The UI thread answered after {waited / 1000.0:0.0} s");
            _uiStallLogged = false;
        });
    }
}

