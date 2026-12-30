/**
 * NovaDownloader Browser Extension - Background Service Worker (Manifest V3)
 * Manages media sniffing, cookie extraction, and Native Messaging communication.
 */

const NATIVE_HOST_NAME = "com.novadownloader.host";

// Supported extensions and MIME patterns
const MEDIA_EXTENSIONS = [
  ".mp4", ".m4v", ".webm", ".mkv", ".m3u8", ".mpd", ".ts",
  ".flv", ".avi", ".mov", ".wmv", ".mp3", ".m4a", ".aac",
  ".wav", ".ogg", ".opus", ".flac"
];

const STREAM_MANIFEST_EXTENSIONS = [".m3u8", ".mpd"];

const MEDIA_MIME_PREFIXES = [
  "video/",
  "audio/",
  "application/x-mpegurl",
  "application/vnd.apple.mpegurl",
  "application/dash+xml",
  "application/vnd.ms-sstr+xml",
  "application/octet-stream" // checked along with file extension
];

// In-memory cache of detected media per tab: tabId -> Map(url -> mediaItem)
const tabMediaStore = new Map();
const tabLastPageKey = new Map();
let altBypassUntil = 0;

/**
 * Context Menus (Right-click actions)
 */
function setupContextMenus() {
  if (!chrome.contextMenus) return;
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: "nova-download-target",
      title: "Download with NovaDownloader",
      contexts: ["link", "video", "audio", "image"]
    });
    chrome.contextMenus.create({
      id: "nova-sep",
      type: "separator",
      contexts: ["page"]
    });
    chrome.contextMenus.create({
      id: "nova-download-all-links",
      title: "Download all links with NovaDownloader",
      contexts: ["page"]
    });
    chrome.contextMenus.create({
      id: "nova-download-all-images",
      title: "Download all images with NovaDownloader",
      contexts: ["page"]
    });
    chrome.contextMenus.create({
      id: "nova-download-all-videos",
      title: "Download all videos with NovaDownloader",
      contexts: ["page"]
    });
  });
}

chrome.runtime.onInstalled.addListener(setupContextMenus);
chrome.runtime.onStartup.addListener(setupContextMenus);

if (chrome.contextMenus) {
  chrome.contextMenus.onClicked.addListener(async (info, tab) => {
    if (info.menuItemId === "nova-download-target") {
      const targetUrl = info.linkUrl || info.srcUrl || "";
      if (!targetUrl || !/^https?:|^ftp:|^magnet:/i.test(targetUrl)) return;
      const cookies = await chrome.cookies.getAll({ url: targetUrl }).catch(() => []);
      const cookieString = (cookies || []).map((c) => `${c.name}=${c.value}`).join("; ");
      await sendNativeMessageAsync({
        action: "DOWNLOAD_URL",
        url: targetUrl,
        filename: extractFilename(targetUrl),
        cookies: cookieString,
        userAgent: navigator.userAgent,
        referer: info.pageUrl || (tab ? tab.url : ""),
        pageTitle: tab ? tab.title : "",
        pageUrl: info.pageUrl || (tab ? tab.url : "")
      });
      return;
    }

    if (!tab || !tab.id) return;
    if (info.menuItemId === "nova-download-all-links"
      || info.menuItemId === "nova-download-all-images"
      || info.menuItemId === "nova-download-all-videos") {
      const mode = info.menuItemId.replace("nova-download-all-", "");
      try {
        const [{ result: links }] = await chrome.scripting.executeScript({
          target: { tabId: tab.id },
          args: [mode],
          func: (scanMode) => {
            const seen = new Set();
            const out = [];
            const push = (url, text) => {
              if (!url || !/^https?:/i.test(url) || seen.has(url)) return;
              seen.add(url);
              out.push({ url, linkText: (text || "").trim().slice(0, 120) });
            };
            if (scanMode === "links") {
              document.querySelectorAll("a[href]").forEach((a) => push(a.href, a.textContent));
            } else if (scanMode === "images") {
              document.querySelectorAll("img[src]").forEach((img) => push(img.currentSrc || img.src, img.alt || "image"));
            } else if (scanMode === "videos") {
              document.querySelectorAll("video, video source, a[href]").forEach((el) => {
                const u = el.currentSrc || el.src || el.href || "";
                if (/\.(mp4|mkv|webm|mov|m3u8|mpd)(\?|$)/i.test(u) || el.tagName === "VIDEO") {
                  push(u, document.title);
                }
              });
            }
            return out.slice(0, 500);
          }
        });
        if (Array.isArray(links) && links.length > 0) {
          const cookies = await chrome.cookies.getAll({ url: tab.url || links[0].url }).catch(() => []);
          const cookieString = (cookies || []).map((c) => `${c.name}=${c.value}`).join("; ");
          await sendNativeMessageAsync({
            action: "BATCH_DOWNLOAD_LINKS",
            links,
            pageUrl: tab.url || "",
            pageTitle: tab.title || "",
            referer: tab.url || "",
            userAgent: navigator.userAgent,
            cookies: cookieString
          });
        }
      } catch (err) {
        console.warn("[NovaDownloader] Context menu batch scan failed:", err);
      }
    }
  });
}

// Load persistent state from session storage on worker startup
chrome.storage.session.get(null).then((items) => {
  for (const [key, list] of Object.entries(items)) {
    if (key.startsWith("tab_media_") && Array.isArray(list)) {
      const tabId = parseInt(key.replace("tab_media_", ""), 10);
      if (!isNaN(tabId)) {
        const map = new Map();
        list.forEach((item) => map.set(item.url, item));
        tabMediaStore.set(tabId, map);
      }
    }
  }
}).catch(() => {
  // session storage might not be supported in older Chrome builds, fallback to memory
});

/**
 * Format raw byte size to human readable string (e.g. 142.5 MB)
 */
function formatBytes(bytes) {
  if (!bytes || bytes <= 0) return null;
  const k = 1024;
  const sizes = ["B", "KB", "MB", "GB", "TB"];
  const i = Math.floor(Math.log(bytes) / Math.log(k));
  return parseFloat((bytes / Math.pow(k, i)).toFixed(1)) + " " + sizes[i];
}

/**
 * Extract filename from URL or Content-Disposition
 */
function extractFilename(url, contentDisposition) {
  if (contentDisposition) {
    const filenameMatch = contentDisposition.match(/filename\*?=(?:UTF-8'')?["']?([^"';]+)["']?/i);
    if (filenameMatch && filenameMatch[1]) {
      try {
        return decodeURIComponent(filenameMatch[1].trim());
      } catch (e) {
        return filenameMatch[1].trim();
      }
    }
  }

  try {
    const parsed = new URL(url);
    const pathname = parsed.pathname;
    const segments = pathname.split("/").filter(Boolean);
    if (segments.length > 0) {
      const last = decodeURIComponent(segments[segments.length - 1]);
      if (last.includes(".") && !last.endsWith(".")) {
        return last;
      }
    }
  } catch (e) {
    // ignore
  }

  return "video_" + Date.now() + ".mp4";
}

/**
 * Infer quality label (e.g. 1080p, 720p, 4K, HLS)
 */
function inferQuality(url, width, height) {
  if (height) {
    if (height >= 2160) return "4K 2160p";
    if (height >= 1440) return "2K 1440p";
    if (height >= 1080) return "1080p FHD";
    if (height >= 720) return "720p HD";
    if (height >= 480) return "480p SD";
    return height + "p";
  }

  const lower = url.toLowerCase();
  if (lower.includes("2160p") || lower.includes("4k")) return "4K 2160p";
  if (lower.includes("1440p") || lower.includes("2k")) return "2K 1440p";
  if (lower.includes("1080p") || lower.includes("1080")) return "1080p FHD";
  if (lower.includes("720p") || lower.includes("720")) return "720p HD";
  if (lower.includes("480p") || lower.includes("480")) return "480p SD";
  if (lower.includes("360p") || lower.includes("360")) return "360p";
  if (lower.includes("240p")) return "240p";
  if (lower.endsWith(".m3u8") || lower.includes(".m3u8?")) return "HLS Stream";
  if (lower.endsWith(".mpd") || lower.includes(".mpd?")) return "DASH Stream";
  return "Standard";
}

/**
 * Infer file extension from URL or MIME
 */
function inferExtension(url, mimeType) {
  const lowerUrl = url.toLowerCase();
  for (const ext of MEDIA_EXTENSIONS) {
    if (lowerUrl.includes(ext)) return ext.replace(".", "").toUpperCase();
  }
  if (mimeType) {
    if (mimeType.includes("mp4")) return "MP4";
    if (mimeType.includes("webm")) return "WEBM";
    if (mimeType.includes("mpegurl")) return "M3U8";
    if (mimeType.includes("dash")) return "MPD";
    if (mimeType.includes("matroska")) return "MKV";
    if (mimeType.includes("audio/mpeg") || mimeType.includes("mp3")) return "MP3";
  }
  return "MP4";
}

/**
 * Update tab badge counter
 */
function updateBadge(tabId) {
  const map = tabMediaStore.get(tabId);
  const count = map ? map.size : 0;
  if (count > 0) {
    chrome.action.setBadgeText({ text: count.toString(), tabId });
    chrome.action.setBadgeBackgroundColor({ color: "#6366f1", tabId });
  } else {
    chrome.action.setBadgeText({ text: "", tabId });
  }

  // Persist to session storage
  if (map && map.size > 0) {
    const list = Array.from(map.values());
    chrome.storage.session.set({ ["tab_media_" + tabId]: list }).catch(() => {});
  } else {
    chrome.storage.session.remove("tab_media_" + tabId).catch(() => {});
  }
}

/**
 * Add or update a media item for a tab
 */
function addMediaItem(tabId, item) {
  if (!tabId || tabId < 0 || !item || !item.url) return;

  // Ignore blob: or chrome: or data: urls for network downloads
  if (item.url.startsWith("blob:") && !item.originalUrl) {
    // If blob, keep for player reference if it has title
    if (!item.title) return;
  }
  if (item.url.startsWith("data:") || item.url.startsWith("chrome://")) return;

  if (!tabMediaStore.has(tabId)) {
    tabMediaStore.set(tabId, new Map());
  }

  const map = tabMediaStore.get(tabId);
  if (!map.has(item.url)) {
    map.set(item.url, item);
    updateBadge(tabId);
    console.log(`[NovaDownloader] Detected media on tab ${tabId}: ${item.title || item.url}`);
  }
}

/**
 * Native Messaging sender with Promise wrapper
 */
function sendNativeMessageAsync(payload) {
  return new Promise((resolve, reject) => {
    try {
      chrome.runtime.sendNativeMessage(NATIVE_HOST_NAME, payload, (response) => {
        if (chrome.runtime.lastError) {
          console.warn("[NovaDownloader] Native message error:", chrome.runtime.lastError.message);
          resolve({
            status: "error",
            connected: false,
            message: chrome.runtime.lastError.message
          });
        } else {
          resolve(response || { status: "ok", connected: true });
        }
      });
    } catch (err) {
      console.error("[NovaDownloader] Native messaging exception:", err);
      resolve({ status: "error", connected: false, message: err.message });
    }
  });
}

/**
 * WebRequest Sniffer: Inspect response headers for media files
 */
chrome.webRequest.onHeadersReceived.addListener(
  (details) => {
    // Only inspect main frame and sub frames, ignore chrome internal requests
    if (details.tabId < 0) return;

    const url = details.url;
    const lowerUrl = url.toLowerCase();

    // Ignore YouTube/MSE raw byte-range playback chunks
    if (lowerUrl.includes("googlevideo.com/videoplayback")) return;

    // Check extension
    const hasMediaExt = MEDIA_EXTENSIONS.some((ext) => lowerUrl.includes(ext));

    let contentType = "";
    let contentLength = 0;
    let contentDisposition = "";

    if (details.responseHeaders) {
      for (const h of details.responseHeaders) {
        const name = h.name.toLowerCase();
        if (name === "content-type") contentType = (h.value || "").toLowerCase();
        if (name === "content-length") contentLength = parseInt(h.value || "0", 10);
        if (name === "content-disposition") contentDisposition = h.value || "";
      }
    }

    const hasMediaMime = MEDIA_MIME_PREFIXES.some((mime) => contentType.includes(mime));
    const isManifest = STREAM_MANIFEST_EXTENSIONS.some((ext) => lowerUrl.includes(ext));

    // Filter out tiny chunks (< 150KB) unless it's an HLS/DASH manifest
    if (!hasMediaExt && !hasMediaMime) return;
    if (contentLength > 0 && contentLength < 150 * 1024 && !isManifest) return;

    const filename = extractFilename(url, contentDisposition);
    const extension = inferExtension(url, contentType);
    const quality = inferQuality(url);
    const formattedSize = formatBytes(contentLength);

    const mediaItem = {
      url: url,
      filename: filename,
      title: filename,
      pageUrl: details.initiator || details.documentUrl || "",
      quality: quality,
      extension: extension,
      mimeType: contentType,
      size: contentLength,
      formattedSize: formattedSize,
      source: isManifest ? "manifest_stream" : "webrequest",
      timestamp: Date.now()
    };

    addMediaItem(details.tabId, mediaItem);
  },
  { urls: ["<all_urls>"] },
  ["responseHeaders"]
);

/**
 * Handle incoming messages from popup and content scripts
 */
chrome.runtime.onMessage.addListener((request, sender, sendResponse) => {
  const action = (request.action || request.type || "").toUpperCase();
  const tabId = request.tabId || (sender.tab ? sender.tab.id : null);

  switch (action) {
    case "GET_MEDIA": {
      const targetTabId = request.tabId || (sender.tab ? sender.tab.id : null);
      const map = tabMediaStore.get(targetTabId);
      const rank = (q) => {
        const s = (q || "").toLowerCase();
        if (s.includes("2160") || s.includes("4k")) return 100;
        if (s.includes("1440") || s.includes("2k")) return 90;
        if (s.includes("1080")) return 80;
        if (s.includes("720")) return 70;
        if (s.includes("480")) return 50;
        if (s.includes("hls") || s.includes("dash")) return 40;
        return 10;
      };
      const mediaList = map
        ? Array.from(map.values()).sort((a, b) => rank(b.quality) - rank(a.quality))
        : [];
      sendResponse({ mediaList: mediaList });
      return true;
    }

    case "MEDIA_FOUND": {
      if (tabId && request.media) {
        if (Array.isArray(request.media)) {
          request.media.forEach((m) => addMediaItem(tabId, m));
        } else {
          addMediaItem(tabId, request.media);
        }
      }
      sendResponse({ status: "ok" });
      return true;
    }

    case "CLEAR_MEDIA": {
      if (tabId && tabMediaStore.has(tabId)) {
        tabMediaStore.delete(tabId);
        updateBadge(tabId);
      }
      sendResponse({ status: "ok" });
      return true;
    }

    case "SET_ALT_BYPASS": {
      altBypassUntil = request.active ? Date.now() + 5000 : 0;
      sendResponse({ status: "ok" });
      return true;
    }

    case "GET_HOST_EXCLUDED": {
      const host = (request.host || "").toLowerCase();
      chrome.storage.local.get({ excludedHosts: [] }, (res) => {
        const list = Array.isArray(res.excludedHosts) ? res.excludedHosts : [];
        sendResponse({ excluded: !!host && list.includes(host) });
      });
      return true;
    }

    case "TOGGLE_EXCLUDE_HOST": {
      const host = (request.host || "").toLowerCase();
      chrome.storage.local.get({ excludedHosts: [] }, (res) => {
        const list = Array.isArray(res.excludedHosts) ? res.excludedHosts : [];
        const idx = list.indexOf(host);
        let excluded = false;
        if (idx >= 0) {
          list.splice(idx, 1);
        } else if (host) {
          list.push(host);
          excluded = true;
        }
        chrome.storage.local.set({ excludedHosts: list }, () => {
          sendResponse({ excluded });
        });
      });
      return true;
    }

    case "CHECK_HOST": {
      sendNativeMessageAsync({ action: "PING" }).then((resp) => {
        sendResponse(resp);
      });
      return true; // Keep channel open for async response
    }

    case "DOWNLOAD_URL": {
      const targetUrl = request.url;
      if (!targetUrl) {
        sendResponse({ status: "error", message: "Missing URL" });
        return true;
      }

      // Fetch cookies for target URL (and root .youtube.com domain when on YouTube) so auth cookies are complete
      (async () => {
        const cookieMap = new Map();
        try {
          const urlCookies = await chrome.cookies.getAll({ url: targetUrl });
          (urlCookies || []).forEach((c) => cookieMap.set(c.name, c.value));
          if (/youtube\.com|youtu\.be/i.test(targetUrl)) {
            const ytCookies = await chrome.cookies.getAll({ domain: "youtube.com" });
            (ytCookies || []).forEach((c) => cookieMap.set(c.name, c.value));
          }
        } catch { }
        const cookieString = Array.from(cookieMap.entries())
          .map(([k, v]) => `${k}=${v}`)
          .join("; ");

        const payload = {
          action: "DOWNLOAD_URL",
          url: targetUrl,
          filename: request.filename || extractFilename(targetUrl),
          cookies: cookieString,
          userAgent: navigator.userAgent,
          referer: request.referer || (sender.tab ? sender.tab.url : ""),
          headers: request.headers || {},
          fileSize: request.fileSize || request.size || 0,
          mimeType: request.mimeType || "",
          pageTitle: request.pageTitle || (sender.tab ? sender.tab.title : ""),
          pageUrl: request.pageUrl || (sender.tab ? sender.tab.url : ""),
          quality: request.quality || null,
          downloadDirectory: request.downloadDirectory || null
        };

        console.log("[NovaDownloader] Forwarding download to native host:", payload.url);

        const resp = await sendNativeMessageAsync(payload);
        sendResponse(resp);
      })();

      return true; // Keep message channel open for async response
    }

    case "BATCH_DOWNLOAD_LINKS": {
      const links = Array.isArray(request.links) ? request.links : [];
      if (links.length === 0) {
        sendResponse({ status: "error", message: "No links selected" });
        return true;
      }

      const refUrl = request.pageUrl || (sender.tab ? sender.tab.url : "") || links[0].url;
      (async () => {
        let cookieString = "";
        try {
          const cookies = await chrome.cookies.getAll({ url: refUrl });
          cookieString = (cookies || []).map((c) => `${c.name}=${c.value}`).join("; ");
        } catch { }

        const payload = {
          action: "BATCH_DOWNLOAD_LINKS",
          links: links,
          pageUrl: request.pageUrl || (sender.tab ? sender.tab.url : ""),
          pageTitle: request.pageTitle || (sender.tab ? sender.tab.title : ""),
          referer: request.referer || (sender.tab ? sender.tab.url : ""),
          userAgent: navigator.userAgent,
          cookies: cookieString
        };

        console.log(`[NovaDownloader] Forwarding ${links.length} selected links to desktop app.`);
        const resp = await sendNativeMessageAsync(payload);
        sendResponse(resp);
      })();

      return true;
    }

    default:
      sendResponse({ status: "ignored" });
      return false;
  }
});

/**
 * Tab cleanup listeners
 */
chrome.tabs.onRemoved.addListener((tabId) => {
  tabMediaStore.delete(tabId);
  chrome.storage.session.remove("tab_media_" + tabId).catch(() => {});
});

chrome.tabs.onUpdated.addListener((tabId, changeInfo, tab) => {
  if (changeInfo.url || (changeInfo.status === "loading" && tab?.url)) {
    const rawUrl = changeInfo.url || tab.url || "";
    try {
      const parsed = new URL(rawUrl);
      const pageKey = `${parsed.origin}${parsed.pathname}`;
      const prev = tabLastPageKey.get(tabId);
      if (prev && prev !== pageKey) {
        tabMediaStore.delete(tabId);
        updateBadge(tabId);
      }
      tabLastPageKey.set(tabId, pageKey);
    } catch {
      tabMediaStore.delete(tabId);
      updateBadge(tabId);
    }
  }
});

/**
 * Intercept standard browser downloads and hand off to NovaDownloader when enabled & online
 * Hold Alt while clicking a link to bypass interception and use the browser downloader.
 */
chrome.downloads.onCreated.addListener(async (downloadItem) => {
  try {
    if (Date.now() < altBypassUntil) {
      altBypassUntil = 0;
      return;
    }

    const url = downloadItem.finalUrl || downloadItem.url;
    if (!url || (!url.startsWith("http://") && !url.startsWith("https://"))) return;

    const settings = await chrome.storage.local.get({
      autoIntercept: true,
      excludedHosts: [],
      minInterceptBytes: 0
    });
    if (!settings.autoIntercept) return;

    try {
      const host = new URL(url).hostname.toLowerCase();
      const refHost = downloadItem.referrer ? new URL(downloadItem.referrer).hostname.toLowerCase() : "";
      const excluded = Array.isArray(settings.excludedHosts) ? settings.excludedHosts : [];
      if (excluded.includes(host) || (refHost && excluded.includes(refHost))) return;
    } catch { }

    if (settings.minInterceptBytes > 0 && downloadItem.fileSize > 0 && downloadItem.fileSize < settings.minInterceptBytes) {
      return;
    }

    const ping = await sendNativeMessageAsync({ action: "PING" });
    if (!ping || ping.status === "error") return;

    // Cancel browser download and forward to NovaDownloader
    await chrome.downloads.cancel(downloadItem.id).catch(() => {});
    await chrome.downloads.erase({ id: downloadItem.id }).catch(() => {});

    const cookies = await chrome.cookies.getAll({ url }).catch(() => []);
    const cookieString = (cookies || []).map((c) => `${c.name}=${c.value}`).join("; ");

    await sendNativeMessageAsync({
      action: "DOWNLOAD_URL",
      url,
      filename: downloadItem.filename ? downloadItem.filename.split(/[\\/]/).pop() : extractFilename(url),
      cookies: cookieString,
      userAgent: navigator.userAgent,
      referer: downloadItem.referrer || "",
      fileSize: downloadItem.fileSize > 0 ? downloadItem.fileSize : 0,
      mimeType: downloadItem.mime || ""
    });
  } catch (err) {
    console.warn("[NovaDownloader] Download intercept skipped:", err);
  }
});

console.log("[NovaDownloader] Background service worker initialized.");
