using System.Runtime.InteropServices;

namespace CapPo.Core.Network;

/// <summary>
/// Whether a Wi-Fi adapter's radio is off: the user turned Wi-Fi off, or airplane mode is on. Unlike a dropped
/// connection, that's a choice, so a sign-in window waiting for that network can go. Reads only (WLAN API).
/// </summary>
public static partial class WifiRadio
{
    private const uint ClientVersion = 2;
    private const int OpcodeRadioState = 4; // wlan_intf_opcode_radio_state
    private const int MaxPhys = 64;
    private const uint RadioOff = 2; // dot11_radio_state_off

    /// <param name="adapterId">The adapter's GUID in braces, as <see cref="ActiveNetwork.AdapterId"/>.</param>
    /// <returns>True only when the adapter is a Wi-Fi adapter whose every radio is off, in software or by a switch.
    /// False for other adapters, and when Windows won't say.</returns>
    public static bool IsOff(string adapterId) =>
        Guid.TryParse(adapterId, out var guid) && Query(guid) is { Count: > 0 } phys && phys.All(static p => p.Software == RadioOff || p.Hardware == RadioOff);

    /// <summary>The radio states of each of the adapter's radios (PHYs), or null when it isn't a Wi-Fi adapter.</summary>
    internal static unsafe IReadOnlyList<(uint Software, uint Hardware)>? Query(Guid adapter)
    {
        try
        {
            if (WlanOpenHandle(ClientVersion, 0, out _, out var handle) != 0)
                return null;
            try
            {
                if (WlanQueryInterface(handle, &adapter, OpcodeRadioState, 0, out var size, out var data, out _) != 0)
                    return null;
                try
                {
                    if (size < sizeof(uint))
                        return null;
                    var state = (WLAN_RADIO_STATE*)data;
                    var count = (int)Math.Min(state->NumberOfPhys, MaxPhys);
                    var phys = new List<(uint, uint)>(count);
                    for (var i = 0; i < count; i++)
                        phys.Add((state->Phys[i].SoftwareRadioState, state->Phys[i].HardwareRadioState));
                    return phys;
                }
                finally
                {
                    WlanFreeMemory(data);
                }
            }
            finally
            {
                _ = WlanCloseHandle(handle, 0);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // No WLAN service on this edition of Windows.
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PHY_RADIO_STATE
    {
        public uint PhyIndex;
        public uint SoftwareRadioState;
        public uint HardwareRadioState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WLAN_RADIO_STATE
    {
        public uint NumberOfPhys;
        public PhyStates Phys;
    }

    [System.Runtime.CompilerServices.InlineArray(MaxPhys)]
    private struct PhyStates
    {
        private PHY_RADIO_STATE _first;
    }

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanOpenHandle(uint clientVersion, nint reserved, out uint negotiatedVersion, out nint handle);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanCloseHandle(nint handle, nint reserved);

    [LibraryImport("wlanapi.dll")]
    private static unsafe partial uint WlanQueryInterface(nint handle, Guid* interfaceGuid, int opCode, nint reserved,
        out uint dataSize, out nint data, out int opcodeValueType);

    [LibraryImport("wlanapi.dll")]
    private static partial void WlanFreeMemory(nint memory);
}
