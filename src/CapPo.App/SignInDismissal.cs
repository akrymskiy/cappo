namespace CapPo.App;

/// <summary>
/// The user closed the sign-in window on a network: CapPo doesn't open it there again by itself, also across starts,
/// since On demand mode starts CapPo anew at every network change and re-check (on a flight, a plan that lets only
/// messaging through looks like a portal for hours). Kept until CapPo sees another network, or for
/// <see cref="Lasts"/>, so the same flight's Wi-Fi on the next trip gets its window. A network of the same name behind
/// another gateway (another café's "attwifi") is another network here. Opening the window from CapPo
/// ends it. A drop (no network) doesn't.
/// </summary>
internal static class SignInDismissal
{
    private static readonly TimeSpan Lasts = TimeSpan.FromHours(12);
    private static readonly Lock s_lock = new();
    private static bool s_loaded;
    private static (NetworkIdentity Network, DateTimeOffset At)? s_entry;

    // Plain lines, not JSON: five values, and nothing for trimming to break.
    private static string FilePath => Path.Combine(AppInfo.DataDirectory, "dismissed.txt");

    /// <summary>Whether the window was closed on this network: don't open it by itself.</summary>
    public static bool Applies(NetworkIdentity? network)
    {
        lock (s_lock)
        {
            Load();
            return network is not null && s_entry is { } e && e.Network.SamePlace(network) && DateTimeOffset.Now - e.At < Lasts;
        }
    }

    /// <summary>When it was closed, for the log.</summary>
    public static DateTimeOffset? Since
    {
        get
        {
            lock (s_lock)
            {
                Load();
                return s_entry?.At;
            }
        }
    }

    public static void Remember(NetworkIdentity? network)
    {
        if (network is null)
            return;
        lock (s_lock)
        {
            s_entry = (network, DateTimeOffset.Now);
            s_loaded = true;
            Write([network.AdapterId, network.Name ?? "", network.Addresses, s_entry.Value.At.ToString("O"), network.GatewayMac ?? ""]);
        }
        Log.Info("Sign-in window closed by the user: CapPo won't open it again by itself on this network");
    }

    public static void Forget()
    {
        lock (s_lock)
        {
            Load();
            if (s_entry is null)
                return;
            s_entry = null;
            Write(null);
        }
        Log.Info("The sign-in window may open again by itself");
    }

    /// <summary>A check saw this network: another one than the dismissed one ends it. No network doesn't.</summary>
    public static void Observe(NetworkIdentity? network)
    {
        bool another;
        lock (s_lock)
        {
            Load();
            another = network is not null && s_entry is { } e && !e.Network.SamePlace(network);
        }
        if (another)
            Forget();
    }

    private static void Load()
    {
        if (s_loaded)
            return;
        s_loaded = true;
        try
        {
            // A fifth line, the gateway's MAC, since 1.1.1; older files have four.
            if (File.Exists(FilePath) && File.ReadAllLines(FilePath) is [var adapter, var name, var addresses, var at, .. var rest]
                && DateTimeOffset.TryParse(at, null, System.Globalization.DateTimeStyles.RoundtripKind, out var when))
                s_entry = (new NetworkIdentity(adapter, name.Length == 0 ? null : name, addresses)
                {
                    GatewayMac = rest is [{ Length: > 0 } mac, ..] ? mac : null,
                }, when);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error(ex, "Couldn't read which network the sign-in window was closed on");
        }
    }

    private static void Write(string[]? lines)
    {
        try
        {
            if (lines is null)
                File.Delete(FilePath);
            else
            {
                Directory.CreateDirectory(AppInfo.DataDirectory);
                File.WriteAllLines(FilePath, lines);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error(ex, "Couldn't save which network the sign-in window was closed on");
        }
    }
}
