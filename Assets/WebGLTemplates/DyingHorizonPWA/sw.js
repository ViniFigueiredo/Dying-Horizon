/* Dying Horizon PWA Service Worker */
const CACHE_VERSION = "dh-pwa-dev-v1";
const BUILD_PRECACHE_URLS = [];

const SHELL_ASSETS = [
  "./",
  "./index.html",
  "./manifest.webmanifest",
  "./config.js",
  "./pwa.css",
  "./pwa.js",
  "./icons/icon-192.png",
  "./icons/icon-512.png",
  "./icons/icon-maskable-512.png",
  "./icons/apple-touch-icon.png",
  "./icons/favicon-32.png"
];

const NETWORK_ONLY_PREFIXES = [
  "/ws",
  "/healthz",
  "/readyz",
  "/status",
  "/metrics"
];

self.addEventListener("install", (event) => {
  event.waitUntil(
    caches.open(CACHE_VERSION).then(async (cache) => {
      const targets = SHELL_ASSETS.concat(BUILD_PRECACHE_URLS);
      await Promise.all(
        targets.map((asset) =>
          cache.add(new Request(asset, { cache: "reload" })).catch(() => undefined)
        )
      );
    })
  );
});

self.addEventListener("activate", (event) => {
  event.waitUntil(
    caches
      .keys()
      .then((keys) =>
        Promise.all(
          keys
            .filter((key) => key.startsWith("dh-pwa-") && key !== CACHE_VERSION)
            .map((key) => caches.delete(key))
        )
      )
      .then(() => self.clients.claim())
  );
});

self.addEventListener("message", (event) => {
  if (event.data && event.data.type === "SKIP_WAITING") {
    self.skipWaiting();
  }
});

function isNetworkOnlyPath(pathname) {
  for (let i = 0; i < NETWORK_ONLY_PREFIXES.length; i++) {
    const prefix = NETWORK_ONLY_PREFIXES[i];
    if (pathname === prefix || pathname.startsWith(prefix + "/")) {
      return true;
    }
  }
  return false;
}

function isCacheFirstAsset(pathname) {
  return (
    pathname.includes("/Build/") ||
    pathname.startsWith("/icons/") ||
    pathname.includes("/icons/")
  );
}

self.addEventListener("fetch", (event) => {
  const req = event.request;
  if (req.method !== "GET") return;
  if (req.headers && req.headers.get("upgrade") === "websocket") return;

  const url = new URL(req.url);
  if (url.origin !== self.location.origin) return;
  if (isNetworkOnlyPath(url.pathname)) return;

  if (isCacheFirstAsset(url.pathname)) {
    event.respondWith(
      caches.open(CACHE_VERSION).then(async (cache) => {
        const cached = await cache.match(req);
        if (cached) return cached;
        const fresh = await fetch(req);
        if (fresh && fresh.ok) {
          cache.put(req, fresh.clone()).catch(() => undefined);
        }
        return fresh;
      })
    );
    return;
  }

  // Network-first with cache fallback for HTML navigations and app-shell assets
  event.respondWith(
    fetch(req)
      .then((fresh) => {
        if (fresh && fresh.ok) {
          const copy = fresh.clone();
          caches.open(CACHE_VERSION).then((c) => c.put(req, copy)).catch(() => undefined);
        }
        return fresh;
      })
      .catch(async () => {
        const cached = await caches.match(req);
        if (cached) return cached;
        if (req.mode === "navigate") {
          const indexFallback = await caches.match("./index.html");
          if (indexFallback) return indexFallback;
        }
        return new Response("Offline", { status: 503, statusText: "Offline" });
      })
  );
});
