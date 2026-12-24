/*
 * Hifz Tracker service worker: makes the installed app open and work offline.
 *  - Pages: network first (so updates arrive), the saved copy when offline or when the connection is too slow.
 *  - Built files (/_next/static, icons): saved once; their names change when they change.
 *  - Never touches the AI route, sign-in/sync (other sites) or anything but GET.
 * Your progress lives in the browser's database, not here; this only stores the app itself.
 */
const VERSION = "hifz-v3";
/** What listens to you (src/recite/ear-worker.ts) is kept here by itself, from one version of the app to the next. */
const EAR = "hifz-ear";
const SCOPE = new URL(self.registration.scope);
const PAGES = ["", "read/", "plan/", "progress/", "guide/", "settings/", "checkin/", "onboarding/", "adjust/", "contact/", "privacy/"];
/** A page isn't waited for longer than this when there's a saved copy of it. */
const PATIENCE_MS = 4000;

/**
 * Saves a page and the scripts, styles and fonts it asks for, so it opens offline before you've been to it.
 * It's saved under the address it ended up at (Vercel drops the slash at the end) and as a new response,
 * because a browser won't open a page from a saved redirect.
 */
async function savePage(cache, page) {
  const res = await fetch(new URL(page, SCOPE), { cache: "reload" });
  if (!res.ok) return;
  const html = await res.text();
  await cache.put(res.url, new Response(html, { headers: { "content-type": "text/html; charset=utf-8", vary: res.headers.get("vary") ?? "" } }));
  const files = new Set(html.match(/[^"'\\\s(]*\/_next\/static\/[^"'\\\s)]+/g));
  await Promise.allSettled([...files].map((f) => cacheFirst(new Request(new URL(f, res.url)))));
}

self.addEventListener("install", (event) => {
  event.waitUntil(
    caches
      .open(VERSION)
      .then((c) => Promise.allSettled(PAGES.map((p) => savePage(c, p))))
      .then(() => self.skipWaiting()),
  );
});

self.addEventListener("activate", (event) => {
  event.waitUntil(
    caches
      .keys()
      .then((keys) => Promise.all(keys.filter((k) => k !== VERSION && k !== EAR).map((k) => caches.delete(k))))
      .then(() => self.clients.claim()),
  );
});

const isStatic = (url) => url.pathname.includes("/_next/static/") || url.pathname.includes("/icons/") || /\.(woff2?|png|ico|svg)$/.test(url.pathname);

async function networkFirst(request, fallbackUrl) {
  const cache = await caches.open(VERSION);
  const saved = () => cache.match(request, { ignoreSearch: true });
  const fresh = fetch(request).then((res) => {
    if (res.ok) cache.put(request, res.clone());
    return res;
  });
  const tooSlow = new Promise((resolve) => setTimeout(resolve, PATIENCE_MS)).then(saved).then((hit) => hit || fresh);
  try {
    return await Promise.race([fresh, tooSlow]);
  } catch {
    const hit = (await saved()) || (fallbackUrl && (await cache.match(fallbackUrl)));
    if (hit) return hit;
    throw new Error("offline");
  }
}

async function cacheFirst(request) {
  const cache = await caches.open(VERSION);
  const hit = await cache.match(request);
  if (hit) return hit;
  const res = await fetch(request);
  if (res.ok) cache.put(request, res.clone());
  return res;
}

self.addEventListener("fetch", (event) => {
  const { request } = event;
  if (request.method !== "GET") return;
  const url = new URL(request.url);
  if (url.origin !== SCOPE.origin || !url.href.startsWith(SCOPE.href)) return;
  if (url.pathname.includes("/api/")) return;
  if (request.mode === "navigate") return event.respondWith(networkFirst(request, SCOPE.href));
  if (isStatic(url)) return event.respondWith(cacheFirst(request));
  event.respondWith(networkFirst(request));
});
