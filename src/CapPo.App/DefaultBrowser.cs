using System.Runtime.InteropServices;

namespace CapPo.App;

/// <summary>Which browser Windows opens web addresses in, and CapPo Associate, the extension for Edge.</summary>
/// <remarks>
/// At a captive portal Windows may open http://www.msftconnecttest.com/redirect in the default browser; CapPo Associate
/// sends that one address to its own page, which closes the tab (or the window, when it's the only tab). Edge opens
/// links from other apps in one profile, so the extension helps only there. It exists for Edge only (decided
/// 2026-12-06: Chrome and Firefox versions if someone asks).
/// </remarks>
internal static partial class DefaultBrowser
{
    public const string AssociateUrl = "https://microsoftedge.microsoft.com/addons/detail/jlgoglalkioimicnigpmbaidbokemfib";

    /// <summary>Opens the extension's page in Edge, whichever browser is the default (Chrome can't install it).</summary>
    public static async Task OpenAssociatePageAsync()
    {
        if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("microsoft-edge:" + AssociateUrl)))
            await Windows.System.Launcher.LaunchUriAsync(new Uri(AssociateUrl));
    }

    /// <summary>
    /// Whether the default browser for http is Edge (any channel: MSEdgeHTM, MSEdgeBHTML…); null when Windows doesn't say.
    /// </summary>
    public static bool? IsEdge() => Query(AssocstrProgId) is { } progId ? progId.StartsWith("MSEdge", StringComparison.OrdinalIgnoreCase) : null;

    /// <summary>The default browser's name, e.g. "Microsoft Edge" or "Google Chrome"; null when Windows doesn't say.</summary>
    public static string? Name() => Query(AssocstrFriendlyAppName);

    private const int AssocstrFriendlyAppName = 4;
    private const int AssocstrProgId = 20;

    /// <summary>About the http handler, as Windows resolves it (UserChoice, or the newer UserChoiceLatest).</summary>
    private static string? Query(int what)
    {
        const int AssocfIsProtocol = 0x1000;
        var buffer = new char[256];
        var length = (uint)buffer.Length;
        if (AssocQueryString(AssocfIsProtocol, what, "http", null, buffer, ref length) != 0 || length <= 1)
            return null;
        return new string(buffer, 0, (int)length - 1);
    }

    [LibraryImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int AssocQueryString(int flags, int str, string assoc, string? extra, [Out] char[] output, ref uint outputLength);
}
