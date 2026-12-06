// Close the tab this page is in; when it's the window's only tab, close the window instead, since closing the last
// tab right after Edge started leaves a new tab page behind. None of these calls need the "tabs" permission:
// tabs.query without it still counts tabs, it just leaves out their addresses.
// window.close() is the fallback, for when the page didn't open as a tab of its own.
chrome.tabs.getCurrent((tab) => {
  if (!tab || tab.id === undefined) {
    window.close();
  } else {
    chrome.tabs.query({ windowId: tab.windowId }, (tabs) => {
      if (tabs.length === 1) {
        chrome.windows.remove(tab.windowId);
      } else {
        chrome.tabs.remove(tab.id);
      }
    });
  }
  setTimeout(() => {
    const stuck = document.getElementById("stuck");
    if (stuck) stuck.hidden = false;
  }, 3500);
});
