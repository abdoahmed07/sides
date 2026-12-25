"use strict";

// Keeps a copy of the dashboard's own page, so it opens like an app even when the
// Mac can't be reached. Always tries the network first, so changes show up at once.
// Data (/api) and the apps (/apps) are never kept: they must be fresh.

const CACHE = "dashboard-v3";
const SHELL = ["./", "index.html", "style.css", "core.js", "app.js", "jarvis.js", "study.js", "ear.js", "manifest.webmanifest", "icon.svg",
  "icons/apple-touch-icon.png", "icons/icon-192.png", "icons/icon-512.png"];

self.addEventListener("install", (ev) => {
  ev.waitUntil(caches.open(CACHE).then((c) => c.addAll(SHELL)).then(() => self.skipWaiting()));
});

self.addEventListener("activate", (ev) => {
  ev.waitUntil(caches.keys()
    .then((keys) => Promise.all(keys.filter((k) => k !== CACHE).map((k) => caches.delete(k))))
    .then(() => self.clients.claim()));
});

self.addEventListener("fetch", (ev) => {
  const url = new URL(ev.request.url);
  if (ev.request.method !== "GET" || url.origin !== location.origin) return;
  if (url.pathname.startsWith("/api/") || url.pathname.startsWith("/apps/")) return;
  ev.respondWith(
    fetch(ev.request)
      .then((res) => {
        if (res.ok) { const copy = res.clone(); caches.open(CACHE).then((c) => c.put(ev.request, copy)); }
        return res;
      })
      .catch(() => caches.match(ev.request, { ignoreSearch: true }).then((hit) => hit || caches.match("index.html"))));
});
