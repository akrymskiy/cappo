using CapPo.App.Tray;
using CapPo.Core.Detection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;

namespace CapPo.App;

/// <summary>
/// Shows the captive portal's sign-in page in WebView2, through CapPo's proxy. CapPo keeps checking meanwhile
/// (<see cref="PortalMonitor"/>); once online, the window says so and closes a few seconds later, unless kept open.
/// </summary>
public sealed partial class PortalWindow : Window
{
    private static readonly TimeSpan CloseDelay = TimeSpan.FromSeconds(1.5);
    // Nothing happening in the window this long while still held: say a limited plan looks like this.
    private static readonly TimeSpan LimitedHintAfter = TimeSpan.FromMinutes(3);

    private readonly int _proxyPort;
    private readonly WindowIcon _icon;
    private Uri _signInUrl;
    private string _networkName;
    private bool _closingForGood;
    private string? _closeReason;
    private bool _clicked;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _limitedHint;
    private string? _dnsNote;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _countdown;
    private int _secondsLeft;
    // Online on this window's network; Windows' DNS being checked before saying more; the user kept it open after a
    // sign-in (until another network's).
    private bool _online;
    private bool _checkingDns;
    private bool _keptOpen;

    /// <param name="identity">Which network this window signs in to (<see cref="NetworkIdentity"/>).</param>
    internal PortalWindow(int proxyPort, DetectionResult result, NetworkIdentity? identity, string networkName)
    {
        _proxyPort = proxyPort;
        _signInUrl = result.SignInUrl ?? ConnectivityProbe.ProbeUrl;
        NetworkIdentity = identity;
        AdapterId = result.Network?.AdapterId;
        _networkName = networkName;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        _icon = new WindowIcon(this, AppTitleBar);
        Size(1000, 780);
        _limitedHint = DispatcherQueue.CreateTimer();
        _limitedHint.Interval = LimitedHintAfter;
        _limitedHint.IsRepeating = false;
        _limitedHint.Tick += (_, _) => ShowLimitedHint();
        _limitedHint.Start();
        _countdown = DispatcherQueue.CreateTimer();
        _countdown.Interval = TimeSpan.FromSeconds(1);
        _countdown.Tick += (_, _) => OnCountdownTick();
        Update(result);
        Activated += OnActivated;
        Closed += (_, _) =>
        {
            _limitedHint.Stop();
            _countdown.Stop();
            Log.Info($"Sign-in window closed ({_closeReason ?? (_online ? "by the user, after signing in" : "by the user")})");
            Web.Close();
        };
        _ = StartAsync();
    }

    /// <summary>Something happened in the window (a page loaded, the user clicked it): CapPo checks often again.</summary>
    internal event Action? Activity;

    /// <summary>
    /// The user closed it before signing in (not CapPo, and not after online): it stays closed on this network.
    /// </summary>
    internal bool ClosedByUser => !_closingForGood && !_online;

    private void OnActivity()
    {
        // The hint is for a window left alone; anything happening starts the wait over. Online, there's no wait.
        _limitedHint.Stop();
        if (!_online)
            _limitedHint.Start();
        Activity?.Invoke();
    }

    private void ShowLimitedHint()
    {
        if (_closingForGood || _online)
            return;
        LimitedBar.Message = "Some plans, such as messaging only on a flight, let a few apps through but not web pages, "
            + "so CapPo can't tell them from a sign-in page. If you're done here, close this window: CapPo won't open it "
            + "again by itself on this network." + (_dnsNote is null ? "" : " " + _dnsNote);
        if (!LimitedBar.IsOpen)
        {
            LimitedBar.IsOpen = true;
            Log.Info("Sign-in window: still held after a while with nothing happening; said a limited plan looks like this");
        }
    }

    /// <summary>What CapPo found about Windows' own DNS on this network, for the limited-plan note.</summary>
    internal void ShowDns(bool encrypted, bool getsThrough)
    {
        var dns = encrypted ? "Windows' encrypted DNS" : "Windows' DNS (not encrypted)";
        _dnsNote = getsThrough
            ? $"{dns} gets through on this network, so apps the plan allows can look up names."
            : $"{dns} doesn't get through on this network, so apps can't look up names, even ones the plan allows.";
        if (LimitedBar.IsOpen)
            ShowLimitedHint();
    }

    private void OnCloseWindow(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Settings' "Offer to save passwords": what's typed on sign-in pages (airline and hotel accounts) is saved in this
    /// window's own browser data, in CapPo's folder, encrypted by Windows for the user; Edge's saved passwords aren't
    /// reachable from here. Off: nothing is offered, and what was saved is deleted.
    /// </summary>
    internal async void ApplyPasswordSetting(bool on)
    {
        if (Web.CoreWebView2 is not { } core)
            return;
        core.Settings.IsPasswordAutosaveEnabled = on;
        core.Settings.IsGeneralAutofillEnabled = on;
        if (on)
            return;
        try
        {
            await core.Profile.ClearBrowsingDataAsync(
                CoreWebView2BrowsingDataKinds.PasswordAutosave | CoreWebView2BrowsingDataKinds.GeneralAutofill);
        }
        catch (Exception ex)
        {
            // On the UI thread in an async void: anything thrown would end the app.
            Log.Error(ex, "Couldn't delete the sign-in window's saved passwords");
        }
    }

    /// <summary>CapPo is exiting: not the user closing it on this network.</summary>
    internal void CloseForExit()
    {
        _closingForGood = true;
        _closeReason ??= "CapPo exiting";
        Close();
    }

    /// <summary>
    /// The network this window is for: its sign-in page means nothing on another one. A drop and a reconnection to the
    /// same network keep it; see <see cref="AppController"/>.
    /// </summary>
    internal NetworkIdentity? NetworkIdentity { get; private set; }

    /// <summary>The adapter that network is on, to tell whether its Wi-Fi radio was turned off.</summary>
    internal string? AdapterId { get; private set; }

    /// <summary>The network went away (or stopped answering) since the page was loaded: reload it once it's back.</summary>
    internal bool LostNetwork { get; private set; }

    /// <summary>The network stopped answering for more than one check in a row: the page likely broke meanwhile.</summary>
    internal void NetworkWentAway() => LostNetwork = true;

    /// <summary>
    /// Shows the window above all others, and keeps it there until the user clicks it. Windows won't let a background
    /// app take the foreground, so Activate alone leaves it behind whatever the user is in; and the browser Windows
    /// opens for the portal a moment later would cover it again. Being on top without focus also leaves the user's
    /// typing where it was.
    /// </summary>
    internal void Present()
    {
        _clicked = false;
        Activate();
        BringIntoView();
        Log.Info($"Sign-in window shown: {Placement()}");
        if (NativeMethods.GetForegroundWindow() != Handle)
            Flash();
        _ = CheckShownAsync();
    }

    // Once, opened at login, the window was shown yet not to be seen until opened again from the tray. This records
    // where it was, and brings it into view again.
    private async Task CheckShownAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (_closingForGood || _clicked)
            return;
        Log.Info($"Sign-in window 3 s later: {Placement()}");
        if (!InView())
        {
            BringIntoView();
            Log.Info($"Sign-in window shown again: {Placement()}");
        }
    }

    // Restored, on top, and on the virtual desktop the user is looking at.
    private void BringIntoView()
    {
        if (VirtualDesktop.IsOnCurrentDesktop(Handle) == false)
            VirtualDesktop.MoveTo(Handle, NativeMethods.GetForegroundWindow());
        AppWindow.Show(activateWindow: false);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            if (presenter.State == OverlappedPresenterState.Minimized)
                presenter.Restore();
            presenter.IsAlwaysOnTop = true;
        }
    }

    private bool InView() =>
        NativeMethods.IsWindowVisible(Handle) && !NativeMethods.IsIconic(Handle) && Cloaked() == 0
        && (NativeMethods.GetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOPMOST) != 0
        && VirtualDesktop.IsOnCurrentDesktop(Handle) != false;

    // Non-zero when DWM hides the window though it's shown: 1 by the app, 2 by the shell (another virtual desktop), 4 by its owner.
    private unsafe int Cloaked()
    {
        int cloaked;
        return NativeMethods.DwmGetWindowAttribute(Handle, NativeMethods.DWMWA_CLOAKED, &cloaked, sizeof(int)) == 0 ? cloaked : 0;
    }

    // Clicked: the user has found it, so it goes back to being an ordinary window.
    private void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState != WindowActivationState.PointerActivated)
            return;
        _clicked = true;
        OnActivity();
        if (AppWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: true } presenter)
            presenter.IsAlwaysOnTop = false;
    }

    private nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    // The taskbar button flashes until the window comes to the foreground.
    private unsafe void Flash()
    {
        var info = new NativeMethods.FLASHWINFO
        {
            cbSize = (uint)sizeof(NativeMethods.FLASHWINFO),
            hwnd = Handle,
            dwFlags = NativeMethods.FLASHW_TRAY | NativeMethods.FLASHW_TIMERNOFG,
        };
        NativeMethods.FlashWindowEx(&info);
    }

    private unsafe string Placement()
    {
        var hwnd = Handle;
        var states = new List<string> { NativeMethods.IsWindowVisible(hwnd) ? "visible" : "hidden" };
        if (NativeMethods.IsIconic(hwnd))
            states.Add("minimized");
        if ((NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOPMOST) != 0)
            states.Add("on top");
        if (Cloaked() is var cloaked and not 0)
            states.Add($"cloaked ({cloaked})");
        states.Add(VirtualDesktop.IsOnCurrentDesktop(hwnd) switch
        {
            true => "on this desktop",
            false => "on another desktop",
            null => "desktop unknown",
        });
        var at = AppWindow.Position;
        var size = AppWindow.Size;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;

        var foreground = NativeMethods.GetForegroundWindow();
        NativeMethods.GetWindowThreadProcessId(foreground, out var pid);
        var title = stackalloc char[100];
        var length = NativeMethods.GetWindowText(foreground, title, 100);
        string process;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            process = p.ProcessName;
        }
        catch (ArgumentException)
        {
            process = "?";
        }
        return $"{string.Join(", ", states)}, at {at.X},{at.Y} {size.Width}×{size.Height} on screen {area.X},{area.Y} "
            + $"{area.Width}×{area.Height}; foreground {(foreground == hwnd ? "this window" : $"{process} \"{new string(title, 0, length)}\"")}";
    }

    /// <summary>Shows what the latest check of this window's network found.</summary>
    internal void Update(DetectionResult result)
    {
        // The window's own network, by name: with no network at all, there's nothing else to call it.
        var name = _networkName;
        Title = AppTitleBar.Title = $"Sign in to {name}";
        _icon.Show(signIn: result.State == NetworkState.Portal);
        // A real drop. One check timing out isn't (see NetworkWentAway): reloading then could wipe a half-typed sign-in.
        if (result.State == NetworkState.NoNetwork)
            LostNetwork = true;
        if (result.State == NetworkState.Portal)
            NotOnline();
        var vpn = result.Network?.Via is { IsVpn: true } via ? via.Name : null;
        StatusText.Text = result.State switch
        {
            NetworkState.Portal when vpn is not null =>
                $"Waiting for you to sign in to {name}. If the page doesn't load, turn the VPN ({vpn}) off to sign in.",
            NetworkState.Portal => $"Waiting for you to sign in to {name}. CapPo checks every few seconds.",
            NetworkState.Online => "You're online.",
            NetworkState.NoNetwork => $"Not connected. Waiting for {name} to come back.",
            _ => $"Connected to {name}, but the internet isn't reachable yet.",
        };
    }

    /// <summary>Opens a sign-in page again, e.g. when the portal's API names a new one.</summary>
    internal void Navigate(Uri url)
    {
        _signInUrl = url;
        if (Web.CoreWebView2 is { } core)
            core.Navigate(url.AbsoluteUri);
    }

    /// <summary>
    /// Loads the sign-in page afresh: for the same network once it's back (the page broke while it was gone), or for
    /// another network with a sign-in page of its own.
    /// </summary>
    internal void StartOver(DetectionResult result, NetworkIdentity? identity, string networkName)
    {
        var another = identity?.SameAs(NetworkIdentity) != true;
        Log.Info(another ? $"Sign-in window: now for {networkName}" : $"Sign-in window: {networkName} is back; loading its sign-in page again");
        NetworkIdentity = identity;
        AdapterId = result.Network?.AdapterId;
        _networkName = networkName;
        LostNetwork = false;
        _dnsNote = null;
        LimitedBar.IsOpen = false;
        NotOnline();
        if (another)
            _keptOpen = false;
        Update(result);
        Navigate(result.SignInUrl ?? ConnectivityProbe.ProbeUrl);
        OnActivity();
    }

    /// <summary>
    /// Online on this window's network: the sign-in worked. Says so over the page, which stays in sight, while CapPo
    /// checks whether Windows' DNS gets through; then <see cref="ShowOnline"/> or <see cref="ShowDnsBlocked"/>.
    /// </summary>
    internal void ShowCheckingDns()
    {
        if (_closingForGood || _online)
            return;
        _online = true;
        _checkingDns = true;
        _limitedHint.Stop();
        LimitedBar.IsOpen = false;
        SetOnlineBar(InfoBarSeverity.Success, "You're online", "Checking whether your DNS gets through…", "Close window");
    }

    /// <summary>
    /// Windows' DNS gets through: closes <paramref name="closeAfterSeconds"/> later unless kept open (the button, or a
    /// click or key in the page). With 0 (Settings: keep it open), it offers to close instead.
    /// </summary>
    internal void ShowOnline(int closeAfterSeconds)
    {
        if (_closingForGood || !_checkingDns)
            return;
        _checkingDns = false;
        if (closeAfterSeconds > 0 && !_keptOpen)
        {
            _secondsLeft = closeAfterSeconds;
            SetOnlineBar(InfoBarSeverity.Success, "You're online", CountdownMessage(), "Keep open");
            _countdown.Start();
            _ = WatchPageForKeepOpenAsync();
            Log.Info($"Sign-in window: online; closing in {closeAfterSeconds} s unless kept open");
        }
        else
        {
            ShowKeptOpen();
            Log.Info(_keptOpen ? "Sign-in window: online again; still kept open" : "Sign-in window: online; left open (Settings)");
        }
    }

    /// <summary>
    /// Signed in, but Windows is set to encrypted DNS only and it gets no answers here (the network blocks it, most
    /// likely): apps can't look names up, though CapPo's check passed. Stays open and says what the user can do.
    /// </summary>
    /// <param name="advice">What the user can do, by where their encrypted DNS is set.</param>
    internal void ShowDnsBlocked(string advice)
    {
        if (_closingForGood || !_checkingDns)
            return;
        _checkingDns = false;
        SetOnlineBar(InfoBarSeverity.Warning, "Signed in, but your encrypted DNS can't get through",
            "Windows gets no answers from your encrypted DNS on this network, so apps can't look up names. " + advice,
            "Close window");
        NetworkSettingsLink.Visibility = Visibility.Visible;
    }

    private void SetOnlineBar(InfoBarSeverity severity, string title, string message, string button)
    {
        OnlineBar.Severity = severity;
        OnlineBar.Title = title;
        OnlineBar.Message = message;
        OnlineButton.Content = button;
        NetworkSettingsLink.Visibility = Visibility.Collapsed;
        OnlineBar.IsOpen = true;
    }

    private async void OnNetworkSettings(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:network"));

    private string CountdownMessage() => $"This window closes in {_secondsLeft} s.";

    private void OnCountdownTick()
    {
        if (--_secondsLeft > 0)
        {
            OnlineBar.Message = CountdownMessage();
            return;
        }
        _countdown.Stop();
        _closingForGood = true;
        _closeReason = "signed in";
        Close();
    }

    private void KeepOpen(string how)
    {
        if (!_countdown.IsRunning)
            return;
        _countdown.Stop();
        _keptOpen = true;
        ShowKeptOpen();
        Log.Info($"Sign-in window: kept open after sign-in ({how})");
    }

    private void ShowKeptOpen() => SetOnlineBar(InfoBarSeverity.Success, "You're online",
        "This window uses the network's DNS. For anything else, use your browser.", "Close window");

    private void OnOnlineButton(object sender, RoutedEventArgs e)
    {
        if (_countdown.IsRunning)
            KeepOpen("Keep open");
        else
            Close();
    }

    private const string KeepOpenMessage = "cappo:keep-open";

    // A click or a key in the page while the countdown runs: the user is doing something there (the portal's page after
    // sign-in), so it stays. Only the countdown listens; a page can do no more with this than keep the window open.
    private async Task WatchPageForKeepOpenAsync()
    {
        if (Web.CoreWebView2 is not { } core)
            return;
        try
        {
            await core.ExecuteScriptAsync(
                "(() => { const keep = () => window.chrome?.webview?.postMessage('" + KeepOpenMessage + "'); "
                + "addEventListener('pointerdown', keep, { capture: true, once: true }); "
                + "addEventListener('keydown', keep, { capture: true, once: true }); })();");
        }
        catch (Exception ex)
        {
            // The page may be gone mid-navigation; the button still works.
            Log.Info($"Sign-in window: couldn't watch the page for clicks: {ex.Message}");
        }
    }

    // Not online after all (the sign-in page is back): the countdown and the note go, and it waits for the sign-in again.
    private void NotOnline()
    {
        if (!_online)
            return;
        _online = false;
        _checkingDns = false;
        _countdown.Stop();
        OnlineBar.IsOpen = false;
        _limitedHint.Start();
        Log.Info("Sign-in window: the sign-in page is back");
    }

    /// <summary>Says why it's going (another network, Wi-Fi turned off), then closes.</summary>
    internal async void CloseFor(string message, string reason)
    {
        if (_closingForGood)
            return;
        _closingForGood = true;
        _closeReason = reason;
        _countdown.Stop();
        LimitedBar.IsOpen = false;
        OnlineBar.IsOpen = false;
        ConnectedTitle.Text = message;
        ConnectedPanel.Visibility = Visibility.Visible;
        StatusText.Text = message + ".";
        await Task.Delay(CloseDelay);
        Close();
    }

    private async Task StartAsync()
    {
        if (!WebViewEnvironment.IsInstalled)
        {
            Log.Info("No WebView2 Runtime: the sign-in page can't be shown");
            ShowError("This window needs the Microsoft Edge WebView2 Runtime, which isn't installed, so it can't show the "
                + $"sign-in page. Once you're online, install it from {WebViewEnvironment.DownloadUrl}");
            return;
        }
        try
        {
            await Web.EnsureCoreWebView2Async(await WebViewEnvironment.GetAsync(_proxyPort));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "WebView2 didn't start");
            ShowError($"The sign-in page couldn't be shown: {ex.Message}");
            return;
        }

        var core = Web.CoreWebView2;
        ApplyPasswordSetting(App.Controller?.Settings.SavePasswords ?? true);
        core.Settings.IsStatusBarEnabled = true;
        // No SmartScreen: it would send each address to Microsoft, and a portal blocks it until sign-in anyway.
        core.Settings.IsReputationCheckingRequired = false;
#if !DEBUG
        core.Settings.AreDevToolsEnabled = false;
#endif
        // Portals that open a new window for their terms or sign-in: keep it here, behind the same proxy.
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            core.Navigate(e.Uri);
        };
        core.WebMessageReceived += (_, e) =>
        {
            string? message;
            try
            {
                message = e.TryGetWebMessageAsString();
            }
            catch (ArgumentException)
            {
                // Not a string: not ours.
                return;
            }
            if (message == KeepOpenMessage)
                KeepOpen("clicked in the page");
        };
        core.SourceChanged += (_, _) => ShowAddress(core.Source);
        core.HistoryChanged += (_, _) =>
        {
            BackButton.IsEnabled = core.CanGoBack;
            // Pages that change without loading anew (single-page sign-ins) still say something happened.
            OnActivity();
        };
        core.NavigationStarting += (_, _) => OnActivity();
        core.NavigationCompleted += (_, e) =>
        {
            var host = Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) ? uri.Host : "?";
            Log.Info(e.IsSuccess ? $"Sign-in window loaded {host} (HTTP {e.HttpStatusCode})" : $"Sign-in window: {host} didn't load: {e.WebErrorStatus}");
        };
        core.Navigate(_signInUrl.AbsoluteUri);
    }

    private void ShowAddress(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri))
        {
            AddressText.Text = source;
            LockIcon.Visibility = Visibility.Collapsed;
            return;
        }
        AddressText.Text = uri.Host;
        LockIcon.Visibility = uri.Scheme == Uri.UriSchemeHttps ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void OnBack(object sender, RoutedEventArgs e) => Web.CoreWebView2?.GoBack();

    private void OnReload(object sender, RoutedEventArgs e) => Web.CoreWebView2?.Reload();

    // The probe page: portals redirect it to their sign-in page, which brings back a page closed by mistake.
    private void OnStartOver(object sender, RoutedEventArgs e) => Web.CoreWebView2?.Navigate(_signInUrl.AbsoluteUri);

    private void Size(int width, int height)
    {
        var scale = NativeMethods.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var w = Math.Min((int)(width * scale), area.Width);
        var h = Math.Min((int)(height * scale), area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + ((area.Width - w) / 2), area.Y + ((area.Height - h) / 2), w, h));
    }
}
