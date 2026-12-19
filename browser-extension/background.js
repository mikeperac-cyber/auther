const HOST_NAME = "com.auther.browser_host";
// Chrome kills the native-messaging port when a host message exceeds 1 MB; keep screenshot data URLs well below it.
const MAX_SCREENSHOT_CHARS = 900000;

let port = null;
let taskGroupId = null;

function connectHost() {
  try {
    port = chrome.runtime.connectNative(HOST_NAME);
    port.onMessage.addListener((msg) => {
      // Capture the port before awaiting: a reconnect can reassign (or null) the module-level variable
      // while the handler runs, and posting on a dead port throws.
      const p = port;
      if (!p || !msg) return;
      handleBridgeCommand(msg).then(
        (response) => postReply(p, msg.id, response),
        (err) => postReply(p, msg.id, { ok: false, error: String(err) })
      );
    });
    port.onDisconnect.addListener(() => {
      port = null;
      setTimeout(connectHost, 4000);
    });
  } catch (e) {
    setTimeout(connectHost, 5000);
  }
}

function postReply(p, id, response) {
  if (!p) return;
  try {
    p.postMessage({ id, ...response });
  } catch {}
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
      return { ok: true, screenshotDataUrl: await captureScreenshot() };
    }
    return { ok: false, error: `Unsupported operation: ${operation}` };
  } catch (err) {
    return { ok: false, error: String(err) };
  }
}

// JPEG at quality 70 is many times smaller than the old full-resolution PNG data URL. Very large or
// dense viewports still overflow, so the image is then downscaled through an OffscreenCanvas (available
// in service workers) in steps until the base64 payload fits.
async function captureScreenshot() {
  const dataUrl = await chrome.tabs.captureVisibleTab(null, { format: "jpeg", quality: 70 });
  if (dataUrl.length <= MAX_SCREENSHOT_CHARS) return dataUrl;

  const bitmap = await createImageBitmap(await (await fetch(dataUrl)).blob());
  try {
    for (const scale of [0.75, 0.6, 0.5, 0.4, 0.3]) {
      const width = Math.max(1, Math.round(bitmap.width * scale));
      const height = Math.max(1, Math.round(bitmap.height * scale));
      const canvas = new OffscreenCanvas(width, height);
      canvas.getContext("2d").drawImage(bitmap, 0, 0, width, height);
      const scaled = await blobToDataUrl(await canvas.convertToBlob({ type: "image/jpeg", quality: 0.7 }));
      if (scaled.length <= MAX_SCREENSHOT_CHARS) return scaled;
    }
  } finally {
    bitmap.close();
  }
  throw new Error("screenshot too large to send");
}

function blobToDataUrl(blob) {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result);
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(blob);
  });
}

connectHost();
