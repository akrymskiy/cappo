*Sign-in page? I know a guy.*

Sign in to captive portals (airport, hotel, library and café Wi-Fi) while Windows keeps your DNS encrypted. Only the sign-in window uses the portal's DNS. See [cappo.krymskiy.net](https://cappo.krymskiy.net/).

### What's new in 1.1

Tried on airport and airline Wi-Fi:

- **The sign-in window follows the network.** If the Wi-Fi drops, it waits for that network to come back and reloads the sign-in page; a single blip leaves it alone. If you join another network that's online (your phone's hotspot), it closes; another network with its own sign-in page takes it over. Turning Wi-Fi off closes it.
- **Limited plans.** Some plans let only a few apps through, such as messaging only on a flight, which looks like a sign-in page to CapPo. After a few quiet minutes the window says so, and whether Windows' DNS gets through on that network. CapPo checks less often meanwhile.
- **A window you close stays closed** on that network, even in On demand mode, until you're on another network. Open it from CapPo's icon or Settings.
- **Saved passwords.** The sign-in window can save what you type on pages that want an account, such as an airline's (Settings > **Offer to save passwords**, on by default). It can't use the passwords saved in Edge.
- **Fixes:** a crash when two checks found a portal at the same moment, which closed the window right after it opened; a check that timed out could stop CapPo checking; opening Settings rewrote CapPo's startup entries; the Settings page now has names for screen readers.

### Install

1. Download the zip for your PC: **x64** for most PCs, **ARM64** for PCs with an ARM processor such as Snapdragon (Settings > System > About > System type says which).
2. Unzip it anywhere, open the CapPo folder, and run `CapPo.exe`. It adds itself to the Start menu.

**Windows may warn you the first time** ("Windows protected your PC"), because this build isn't code-signed: click **More info**, then **Run anyway**. If Smart App Control blocks it, or you'd rather skip the warning, get the [Microsoft Store version](https://apps.microsoft.com/detail/9NHT91D939HJ). `SHA256SUMS.txt` has the zips' checksums.

To remove CapPo, run `CapPo.exe --unregister` (it removes its Start menu shortcut, startup entry and scheduled task), then delete the folder and `%LocalAppData%\CapPo`.

Needs Windows 10 version 2004 or later, or Windows 11. Questions or problems: [Support](https://cappo.krymskiy.net/support).
