*Sign-in page? I know a guy.*

Sign in to captive portals (airport, hotel, library and café Wi-Fi) while Windows keeps your DNS encrypted. Only the sign-in window uses the portal's DNS. See [cappo.krymskiy.net](https://cappo.krymskiy.net/).

### What's new in 1.1.1

- **A moment to read what the portal shows after you sign in.** The sign-in window now says **You're online** above the page and closes 5 seconds later. Click **Keep open**, or click in the page, and it stays. Settings > **Once you're online** chooses 5, 10 or 30 seconds, or keeping it open. Notes no longer cover the top of the page; they push it down.
- **It tells you when encrypted DNS can't get through.** Some networks block encrypted DNS, even after you sign in. If Windows is set to encrypted DNS only and gets no answers once you're online, the window stays open and says so, with what you can do about it, instead of just saying you're online.
- **More sign-ins work, and get noticed:**
  - Pages now load on networks whose DNS answers IPv4 lookups but ignores IPv6 ones.
  - CapPo notices the sign-in (and clears Windows' DNS cache) even when a check in between times out.
  - On slow Wi-Fi in On demand mode, the page no longer reloads while you type.
  - A network that doesn't answer yet is tried again within a minute or two, instead of at the next re-check.
- **A window you close stays closed only at that place.** Closing it on one café's "attwifi" no longer keeps it closed at another café's.
- **On demand (this GitHub version):** the sign-in window no longer closes after two hours, which mattered on long flights. Opening CapPo yourself in On demand mode, closing its window now ends it.
- **Safer sign-in window:** a sign-in page can't reach services running on your own PC through its network address, and the window no longer contacts Edge's background services or SmartScreen.
- **Fixes:** connections to a portal server that never answers no longer pile up; if the sign-in window's browser failed to start once, it now tries again next time.

### Also in 1.1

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
