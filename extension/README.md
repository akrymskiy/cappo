# CapPo Associate

A browser extension for CapPo users. When Windows finds a captive portal, it opens
`http://www.msftconnecttest.com/redirect` in the default browser. With encrypted DNS that tab usually fails, and
CapPo's sign-in window handles the portal anyway. CapPo Associate closes the tab as it opens.

How it works:

- `rules.json`: one redirect rule. The browser itself sends that address to the extension's own `close.html`
  before anything goes out on the network, so it works on any network and even when the browser was closed.
- `close.js`: closes the tab, or its window when the tab is the only one in it.
- Permissions: redirect rules (`declarativeNetRequestWithHostAccess`) and access to `www.msftconnecttest.com` only.
  It reads no pages, keeps nothing and sends nothing.

To try it: open `edge://extensions` (or `chrome://extensions`), turn on Developer mode, choose Load unpacked and pick
this folder. Then run `cmd /c start http://www.msftconnecttest.com/redirect`, which is what Windows does.

Icons come from `tools/make-icons.cs`; `listing/` holds store artwork and isn't part of the extension's package.
