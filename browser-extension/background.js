const HOST_NAME = "com.auther.browser_host";
let port = null;
let taskGroupId = null;

function connectHost() {
  try {
    port = chrome.runtime.connectNative(HOST_NAME);
    port.onMessage.addListener(async (msg) => {
      const response = await handleBridgeCommand(msg);
      port.postMessage({ id: msg.id, ...response });
    });
    port.onDisconnect.addListener(() => {
      port = null;
      setTimeout(connectHost, 4000);
    });
  } catch (e) {
    setTimeout(connectHost, 5000);
  }
}

async function ensureTaskTab(url) {
  const tab = await chrome.tabs.create({ url, active: false });
  try {
    if (taskGroupId === null) {
      taskGroupId = await chrome.tabs.group({ tabIds: [tab.id] });
      await chrome.tabGroups.update(taskGroupId, { title: "Auther", color: "blue" });
    } else {
      await chrome.tabs.group({ groupId: taskGroupId, tabIds: [tab.id] });
    }
  } catch {}
  return tab;
}

async function handleBridgeCommand(msg) {
  const { operation, payload = {} } = msg;
  try {
    if (operation === "tabs") {
      const tabs = await chrome.tabs.query({});
      return { ok: true, tabs: tabs.map((t) => ({ id: t.id, title: t.title, url: t.url, current: t.active })) };
    }
    if (operation === "open") {
      const tab = payload.tabId
        ? await chrome.tabs.update(payload.tabId, { url: payload.url })
        : await ensureTaskTab(payload.url);
      return { ok: true, tabId: tab.id, url: tab.url };
    }
    if (operation === "snapshot" || operation === "extract") {
      const [active] = payload.tabId
        ? [await chrome.tabs.get(payload.tabId)]
        : await chrome.tabs.query({ active: true, currentWindow: true });
      const [{ result }] = await chrome.scripting.executeScript({
        target: { tabId: active.id },
        files: ["content.js"]
      });
      return { ok: true, tabId: active.id, snapshot: result };
    }
    if (operation === "screenshot") {
      const dataUrl = await chrome.tabs.captureVisibleTab(null, { format: "png" });
      return { ok: true, screenshotDataUrl: dataUrl };
    }
    return { ok: false, error: `Unsupported operation: ${operation}` };
  } catch (err) {
    return { ok: false, error: String(err) };
  }
}

connectHost();
