using CapPo.App.RunModes;
using CapPo.Core.Detection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace CapPo.App;

/// <summary>
/// Starts CapPo: as the tray app, as a one-shot <c>--check</c> (which needs no UI at all unless there's a portal),
/// or as the Store build's background task server. Hands launches to the copy already running.
/// </summary>
public static class Program
{
    // A one-shot check retries a little while the network comes up, then gives up.
    private const int CheckAttempts = 3;
    private static readonly TimeSpan CheckRetryDelay = TimeSpan.FromSeconds(1);

    [STAThread]
    private static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var options = LaunchOptions.Parse(args);
        WebViewEnvironment.PretendMissing = options.PretendNoWebView2;
        AppController.PretendDnsBlocked = options.PretendDnsBlocked;

#if STORE_BUILD
        if (options.BackgroundTaskServer)
            return Background.ComServer.Run();
#endif
        if (options.Unregister)
        {
            Task.Run(RunModeSetup.RemoveAllAsync).GetAwaiter().GetResult();
            return 0;
        }

        // One CapPo per user. A second launch (e.g. --check while the tray app runs) goes to the first.
        var main = AppInstance.FindOrRegisterForKey("main");
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        if (!main.IsCurrent)
        {
            // From another thread: blocking this STA thread on it can deadlock (as in Firmly).
            Task.Run(() => main.RedirectActivationToAsync(activation).AsTask()).Wait();
            return 0;
        }

        if (activation.Kind == ExtendedActivationKind.StartupTask)
            options = options with { Startup = true };
        // A Run key or startup task left over from Always running mode.
        if (options.Startup && AppSettings.Load().Mode == RunMode.OnDemand)
            return 0;

        var engine = Engine.Create(options);
        DetectionResult? first = null;
        if (options.Check)
        {
            first = Task.Run(() => CheckOnceAsync(engine)).GetAwaiter().GetResult();
            var network = NetworkIdentity.Of(first.Network, Engine.NetworkName(first));
            SignInDismissal.Observe(network);
            var dismissed = first.State == NetworkState.Portal && SignInDismissal.Applies(network);
            if (dismissed)
                Log.Info($"Not opening the sign-in window: closed by the user on this network at {SignInDismissal.Since:t}");
            if (first.State != NetworkState.Portal || dismissed)
            {
                Task.Run(() => engine.DisposeAsync().AsTask()).Wait();
                return 0;
            }
#if !STORE_BUILD
            if (!options.Detached)
            {
                // Released first: the copy makes its own (and with --simulate-portal, wants the same port).
                Task.Run(() => engine.DisposeAsync().AsTask()).Wait();
                if (StartDetached(main))
                    return 0;
                engine = Engine.Create(options);
            }
#endif
        }

        main.Activated += (_, e) =>
        {
            // Read here, while the redirecting process waits, not later on the UI thread: in the packaged build Data
            // can be a proxy into that process, which exits right after. Read once the UI thread got to it (busy
            // opening a sign-in window), it threw "RPC server unavailable" inside a DispatcherQueue callback, which
            // ends the app.
            ExtendedActivationKind kind;
            string? arguments;
            try
            {
                kind = e.Kind;
                arguments = (e.Data as Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs)?.Arguments;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Couldn't read a launch handed over");
                return;
            }
            App.Dispatcher?.TryEnqueue(() => App.Controller?.OnRedirected(kind, arguments));
        };
        Application.Start(_1 =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(options, engine, first);
        });
        return 0;
    }

#if !STORE_BUILD
    /// <summary>
    /// GitHub build, On demand: this run is the scheduled task's, which ends with this process. Holding the sign-in
    /// window here would keep the task running, so Task Scheduler skips the triggers meanwhile and ends it after two
    /// hours (a long flight's window with it). The window goes to a copy of its own instead, as the Store build's
    /// background task does; later launches hand over to that copy.
    /// </summary>
    /// <returns>Whether the copy started; if not, this process shows the window itself.</returns>
    private static bool StartDetached(AppInstance main)
    {
        try
        {
            // Let the copy take "main": otherwise it would hand its launch straight back to this process.
            main.UnregisterKey();
            var arguments = Environment.GetCommandLineArgs().Skip(1).Append("--detached");
            var info = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            foreach (var argument in arguments)
                info.ArgumentList.Add(argument);
            using var copy = System.Diagnostics.Process.Start(info);
            Log.Info($"Portal found: the sign-in window opens in a copy of its own (process {copy?.Id})");
            return copy is not null;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't start a copy for the sign-in window; opening it here");
            AppInstance.FindOrRegisterForKey("main");
            return false;
        }
    }
#endif

    private static async Task<DetectionResult> CheckOnceAsync(Engine engine)
    {
        DetectionResult result = null!;
        for (var attempt = 1; attempt <= CheckAttempts; attempt++)
        {
            result = await engine.Detector.CheckAsync();
            // Online or portal: settled. No network or no answer yet: DHCP or the portal may still be coming up.
            if (result.State is NetworkState.Online or NetworkState.Portal)
                break;
            if (attempt < CheckAttempts)
                await Task.Delay(CheckRetryDelay);
        }
        Log.Info($"One-shot check: {result.State}");
        return result;
    }
}
