"use strict";

// The dashboard. The side bar (tabs at the bottom on a phone) lists the apps from
// /api/apps. Each app opens in its own frame, made the first time and then kept.
// Home is built from /api/home: Jarvis with the day as a ring (core.js, jarvis.js), then
// the one thing that matters most right now, today's list to tick off, and what's coming.

const $ = (id) => document.getElementById(id);
const en = "en-GB";
const ICONS = {
  home: '<path d="M3 10.5 12 3l9 7.5V20a1 1 0 0 1-1 1h-5v-6h-6v6H4a1 1 0 0 1-1-1z"/>',
  jobs: '<rect x="3" y="7" width="18" height="13" rx="2"/><path d="M9 7V5a1 1 0 0 1 1-1h4a1 1 0 0 1 1 1v2M3 13h18"/>',
  inbox: '<rect x="3" y="5" width="18" height="14" rx="2"/><path d="m3 7 9 6 9-6"/>',
  calendar: '<rect x="3" y="5" width="18" height="16" rx="2"/><path d="M3 10h18M8 3v4M16 3v4"/>',
  hifz: '<path d="M12 6c-2-1.5-5-2-8-1.5V19c3-.5 6 0 8 1.5 2-1.5 5-2 8-1.5V4.5c-3-.5-6 0-8 1.5zM12 6v14.5"/>',
  app: '<rect x="4" y="4" width="16" height="16" rx="3"/>',
  // These are from Lucide (lucide.dev, ISC licence).
  mic: '<path d="M12 19v3"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><rect x="9" y="2" width="6" height="13" rx="3"/>',
  stop: '<rect x="6" y="6" width="12" height="12" rx="2.5" fill="currentColor"/>',
  send: '<path d="m5 12 7-7 7 7"/><path d="M12 19V5"/>',
  close: '<path d="M18 6 6 18"/><path d="m6 6 12 12"/>',
  bulb: '<path d="M15 14c.2-1 .7-1.7 1.5-2.5 1-.9 1.5-2.2 1.5-3.5A6 6 0 0 0 6 8c0 1 .2 2.2 1.5 3.5.7.7 1.3 1.5 1.5 2.5"/><path d="M9 18h6"/><path d="M10 22h4"/>',
  bell: '<path d="M10.268 21a2 2 0 0 0 3.464 0"/><path d="M3.262 15.326A1 1 0 0 0 4 17h16a1 1 0 0 0 .74-1.673C19.41 13.956 18 12.499 18 8A6 6 0 0 0 6 8c0 4.499-1.411 5.956-2.738 7.326"/>',
  note: '<path d="M12 7v14"/><path d="M3 18a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1h5a4 4 0 0 1 4 4 4 4 0 0 1 4-4h5a1 1 0 0 1 1 1v13a1 1 0 0 1-1 1h-6a3 3 0 0 0-3 3 3 3 0 0 0-3-3z"/>',
  site: '<circle cx="12" cy="12" r="10"/><path d="M12 2a14.5 14.5 0 0 0 0 20 14.5 14.5 0 0 0 0-20"/><path d="M2 12h20"/>',
};
const svg = (name) => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICONS[name] || ICONS.app}</svg>`;
const HEADER = { jobs: "X-Jobs", inbox: "X-Inbox", calendar: "X-Agenda" };

/** The sphere and the ring. It only builds itself up the first time the page is opened. */
const core = Core($("core"), $("coreGl"), $("coreRing"), { boot: !sessionStorage.getItem("started") });
sessionStorage.setItem("started", "1");

let apps = [];
let home = null;      // the last /api/home
let lastHome = 0;
let wasAllDone = null; // so the burst only comes when the last thing gets ticked
let wasDone = null;    // so the sphere flashes when one more is done

// ---- Small helpers ----

const pad = (n) => String(n).padStart(2, "0");
const hm = (d) => `${pad(d.getHours())}:${pad(d.getMinutes())}`;
const startOfDay = (d) => new Date(d.getFullYear(), d.getMonth(), d.getDate());
const addDays = (d, n) => new Date(d.getFullYear(), d.getMonth(), d.getDate() + n);
const sameDay = (a, b) => startOfDay(a).getTime() === startOfDay(b).getTime();
const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;

function dayName(d) {
  const diff = Math.round((startOfDay(d) - startOfDay(new Date())) / 86400000);
  if (diff === 0) return "Today";
  if (diff === 1) return "Tomorrow";
  return d.toLocaleDateString(en, { weekday: "long", day: "numeric", month: "short" });
}

/** "in 40 min", "in 2 h", or the time. */
function untilText(d) {
  const min = Math.round((d - new Date()) / 60000);
  if (min <= 0) return "now";
  if (min < 60) return `in ${min} min`;
  if (min < 180) return `in ${Math.round(min / 60)} h`;
  return `at ${hm(d)}`;
}

/** "a, b and c" */
function listText(items) {
  if (items.length <= 1) return items.join("");
  return `${items.slice(0, -1).join(", ")} and ${items[items.length - 1]}`;
}

function el(tag, props = {}, ...kids) {
  const e = Object.assign(document.createElement(tag), props);
  e.append(...kids.flat().filter((k) => k !== null && k !== undefined && k !== false));
  return e;
}

function appOf(id) { return apps.find((a) => a.id === id); }
/** The address of an app's own data, through the dashboard. Only for apps on this Mac. */
function appApi(id, path) {
  const a = appOf(id);
  return a && a.url.startsWith("/apps/") ? a.url + path : null;
}

async function post(url, body, header = "X-Dashboard") {
  const res = await fetch(url, { method: "POST", headers: { "Content-Type": "application/json", [header]: "1" }, body: JSON.stringify(body ?? {}) });
  if (!res.ok) {
    let problem = `Something went wrong (${res.status}).`;
    try { problem = (await res.json()).problem || problem; } catch { /* not JSON */ }
    throw new Error(problem);
  }
  return res.status === 204 ? null : res.json().catch(() => null);
}

// ---- Side bar and frames ----

document.querySelector('[data-icon="home"]').innerHTML = svg("home");

async function loadApps() {
  const data = await (await fetch("api/apps")).json();
  apps = data.apps;
  $("hello").textContent = greeting(data.name);
  for (const a of apps.filter((x) => x.kind !== "jarvis")) { // Jarvis lives on Home
    const link = el("a", { href: `#${a.id}` });
    link.dataset.id = a.id;
    if (a.kind === "hifz") link.classList.add("hifz");
    link.innerHTML = `<span class="ico">${svg(a.kind || a.id)}</span><span class="label"></span><span class="badge" hidden></span>`;
    link.querySelector(".label").textContent = a.name;
    $("nav").append(el("li", {}, link));
  }
}

function greeting(name) {
  const h = new Date().getHours();
  const part = h < 5 ? "Good night" : h < 12 ? "Good morning" : h < 18 ? "Good afternoon" : "Good evening";
  return name ? `${part}, ${name}` : part;
}

function frameFor(a) {
  let view = $(`app-${a.id}`);
  if (view) return view;
  view = el("section", { className: "view", id: `app-${a.id}` });
  const frame = el("iframe", { src: a.url, title: a.name });
  // Copying cover letters, pasting screenshots and reciting need these inside the frame.
  frame.allow = "clipboard-read; clipboard-write; microphone; autoplay; fullscreen; screen-wake-lock";
  frame.addEventListener("load", () => {
    if (!view.hidden) matchTop();
    // Ticking something off inside an app changes the badges: count again a moment later. And a tap may open another page in it.
    const used = () => { soonHome(); setTimeout(matchTop, 200); };
    try {
      for (const ev of ["click", "change", "keyup"]) frame.contentWindow.addEventListener(ev, used, { passive: true });
    } catch { /* an app from another address */ }
  });
  view.append(frame);
  $("views").append(view);
  return view;
}

/** The colour at the top of a page: what's fixed there (Hifz's tabs, the bar over a page of the Quran), otherwise the page itself. */
function topColor(doc) {
  const win = doc.defaultView;
  const solid = (c) => c && c !== "transparent" && !/rgba\(.*,\s*0\)$/.test(c);
  let color = null;
  for (let n = doc.elementFromPoint(win.innerWidth / 2, 2); n && n !== doc.body; n = n.parentElement) {
    const cs = win.getComputedStyle(n);
    if (!color && solid(cs.backgroundColor)) color = cs.backgroundColor;
    if (color && (cs.position === "fixed" || cs.position === "sticky")) return color;
  }
  const body = win.getComputedStyle(doc.body).backgroundColor;
  return solid(body) ? body : win.getComputedStyle(doc.documentElement).backgroundColor;
}

/** Any CSS colour (oklab, rgba…) as plain #rrggbb, laid over the dashboard's background, which the iPhone understands. */
const paint = document.createElement("canvas").getContext("2d", { willReadFrequently: true });
function asHex(color) {
  if (!paint) return color;
  paint.fillStyle = getComputedStyle($("home")).backgroundColor;
  paint.fillRect(0, 0, 1, 1);
  paint.fillStyle = color;
  paint.fillRect(0, 0, 1, 1);
  const [r, g, b] = paint.getImageData(0, 0, 1, 1).data;
  return "#" + [r, g, b].map((v) => v.toString(16).padStart(2, "0")).join("");
}

/** The bar under the clock, and the iPhone's own strip behind the clock, follow the app on screen. */
function matchTop() {
  let color = getComputedStyle($("home")).backgroundColor;
  const view = [...document.querySelectorAll(".view")].find((v) => !v.hidden && v.id !== "home");
  if (!view && $("stage").getBoundingClientRect().bottom > 60) color = getComputedStyle($("stage")).getPropertyValue("--st-1").trim();
  try {
    const doc = view?.querySelector("iframe").contentDocument;
    if (doc?.body) color = topColor(doc);
  } catch { /* an app from another address: keep the dashboard's colour */ }
  color = asHex(color);
  $("underClock").style.backgroundColor = color;
  document.body.style.backgroundColor = color; // what Safari puts behind the clock when it isn't opened like an app
  document.querySelectorAll('meta[name="theme-color"]').forEach((m) => (m.content = color));
}

function show(id) {
  const a = appOf(id);
  if (!a || a.kind === "jarvis") id = "home";
  document.querySelectorAll("#nav a").forEach((l) => {
    if (l.dataset.id === id) l.setAttribute("aria-current", "page");
    else l.removeAttribute("aria-current");
  });
  document.querySelectorAll(".view").forEach((v) => (v.hidden = true));
  if (id !== "home") {
    frameFor(a).hidden = false;
    $("openOut").href = a.url;
    $("openOut").hidden = false;
    document.title = `${a.name} · Dashboard`;
  } else {
    $("home").hidden = false;
    $("openOut").hidden = true;
    document.title = "Dashboard";
  }
  if (Date.now() - lastHome > 3000) loadHome();
  matchTop();
}

/** Opens an app. With a place, on that list inside it. */
function open(id, place) {
  if (place) frameFor(appOf(id)).querySelector("iframe").src = `${appOf(id).url}#${place}`;
  if (location.hash === `#${id}`) show(id);
  else location.hash = id;
}

window.addEventListener("hashchange", () => show(location.hash.slice(1)));
document.addEventListener("click", (ev) => {
  const go = ev.target.closest("[data-go]");
  if (go) open(go.dataset.go);
});

let homeTimer = 0;
/** Counts again 1.5 s after the last thing done in an app, so the requests it sends have landed. */
function soonHome() {
  clearTimeout(homeTimer);
  homeTimer = setTimeout(loadHome, 1500);
}

function badge(id, n) {
  const b = document.querySelector(`#nav a[data-id="${id}"] .badge`);
  if (!b) return;
  b.textContent = n;
  b.hidden = !n;
}

// ---- Undo ----

let toastTimer = 0;
function toast(text, undo) {
  $("toastText").textContent = text;
  $("toastUndo").hidden = !undo;
  $("toastUndo").onclick = async () => {
    $("toast").hidden = true;
    try { await undo(); } catch (e) { toast(e.message); }
    loadHome();
  };
  $("toast").hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => ($("toast").hidden = true), 7000);
}

// ---- Home: turning /api/home into tasks and things done ----

function part(kind) { return home?.parts.find((p) => p.kind === kind); }

/**
 * What's still to do today, each with how to tick it off. score decides what goes on top:
 * something happening now beats a job closing today, which beats email, and so on.
 */
function openTasks() {
  const now = new Date();
  const tasks = [];

  const cal = part("calendar");
  if (cal?.up) {
    for (const e of cal.data.events) {
      const s = new Date(e.start), f = new Date(e.end);
      if (!(e.allDay ? sameDay(s, now) || (s <= now && f > now) : sameDay(s, now))) continue;
      const minutes = (s - now) / 60000;
      const ended = !e.allDay && f <= now;
      tasks.push({
        key: `ev:${e.href}`, app: cal.id, color: e.color,
        title: e.title,
        sub: [e.allDay ? "All day" : `${hm(s)}–${hm(f)}`, e.location].filter(Boolean).join(" · "),
        when: e.allDay ? "Today" : ended ? "Done?" : untilText(s),
        clock: e.allDay ? "" : hm(s),
        soon: !e.allDay && !ended && minutes < 90,
        kicker: e.allDay ? "Today" : ended ? "Did you do it?" : minutes <= 0 ? "Happening now" : `Coming up ${untilText(s)}`,
        score: e.allDay ? 55 : ended ? 30 : minutes < 90 ? 100 : 50,
        tick: e.recurring || !appApi(cal.id, "") ? null : async () => {
          const r = await post(appApi(cal.id, "api/events/done"), { href: e.href, etag: e.eTag, uid: e.uid, calendarId: e.calendarId, title: e.title, start: e.start, end: e.end, allDay: e.allDay }, HEADER.calendar);
          return () => post(appApi(cal.id, `api/done/${r.id}/undo`), {}, HEADER.calendar);
        },
        doneText: `"${e.title}" is done.`,
      });
    }
  }

  const jobs = part("jobs");
  if (jobs?.up) {
    for (const j of jobs.data.due) {
      tasks.push({
        key: `job:${j.id}`, app: jobs.id,
        title: j.headline,
        sub: `${j.employer} · ${j.points} points`,
        when: j.daysLeft === 0 ? "Last day" : "Tomorrow",
        soon: j.daysLeft === 0,
        urgent: j.daysLeft === 0,
        kicker: j.daysLeft === 0 ? "Last day to apply" : "Closes tomorrow",
        score: j.daysLeft === 0 ? 90 : 40,
        open: "Apply",
        skip: appApi(jobs.id, "") ? async () => {
          await post(appApi(jobs.id, "api/mark"), { ids: [j.id], mark: "NotInterested" }, HEADER.jobs);
          return () => post(appApi(jobs.id, "api/mark"), { ids: [j.id], mark: "None" }, HEADER.jobs);
        } : null,
        skipText: `Skipped "${j.headline}".`,
      });
    }
    // The daily run only needs me when it has stopped, hasn't started, or runs out of jobs.
    const a = jobs.data.auto;
    const auto = !a ? null
      : a.stopped ? { title: "Autopilot has stopped", sub: a.stopped, when: "Now", score: 80, open: "Have a look" }
      : !a.on && a.ready ? { title: `${plural(a.ready, "job is", "jobs are")} ready to apply for`, sub: "Press Start once, then it goes by itself every day", when: "2 min", score: 75, open: "Open Autopilot" }
      : a.on && a.held && a.ready < 10 ? { title: `${plural(a.held, "job waits", "jobs wait")} for an answer from you`, sub: "One tap each, and then they go by themselves", when: "2 min", score: 35, open: "Answer" }
      : null;
    if (auto) tasks.push({ key: "autopilot", app: jobs.id, place: "auto", kicker: "Autopilot for jobs", ...auto });
  }

  const mail = part("inbox");
  if (mail?.up) {
    mail.data.top.forEach((m, i) => {
      const r = new Date(m.received);
      tasks.push({
        key: `mail:${m.id}`, app: mail.id,
        title: m.from,
        sub: m.summary || m.subject,
        when: sameDay(r, now) ? hm(r) : r.toLocaleDateString(en, { day: "numeric", month: "short" }),
        kicker: "Email waiting for you",
        score: 70 - i,
        tick: appApi(mail.id, "") ? async () => {
          await post(appApi(mail.id, `api/mails/${m.id}/done`), { done: true }, HEADER.inbox);
          return () => post(appApi(mail.id, `api/mails/${m.id}/done`), { done: false }, HEADER.inbox);
        } : null,
        doneText: `Email from ${m.from} is done.`,
      });
    });
  }

  const hifz = part("hifz");
  if (hifz?.up && !hifz.data.doneAt) {
    tasks.push({
      key: "hifz", app: hifz.id,
      title: "Hifz",
      sub: "Today's new portion and revision",
      when: "Today",
      kicker: "Don't forget",
      score: 60,
      open: "Open Hifz",
      tick: async () => {
        await post("api/hifz", { done: true });
        return () => post("api/hifz", { done: false });
      },
      doneText: "Hifz is done for today.",
    });
  }

  return tasks.sort((a, b) => b.score - a.score);
}

/** What got done today, from every app, newest first. */
function doneToday() {
  const out = [];
  const cal = part("calendar");
  if (cal?.up) for (const d of cal.data.doneToday) out.push({ kind: "calendar", title: d.title, at: d.at, text: `finished ${d.title}` });
  const mail = part("inbox");
  if (mail?.up) for (const d of mail.data.doneToday) out.push({ kind: "inbox", title: `Email from ${d.from}`, sub: d.summary || d.subject, at: d.at });
  const jobs = part("jobs");
  if (jobs?.up) for (const d of jobs.data.appliedToday) out.push({ kind: "jobs", title: `Applied: ${d.headline}`, sub: d.employer, at: d.at });
  const hifz = part("hifz");
  if (hifz?.up && hifz.data.doneAt) out.push({ kind: "hifz", title: "Hifz for today", at: hifz.data.doneAt });
  return out.sort((a, b) => new Date(b.at) - new Date(a.at));
}

/** One line on the day: "You finished Lab 3, dealt with 2 emails and did your Hifz." */
function recapText(done) {
  const bits = [];
  const ev = done.filter((d) => d.kind === "calendar");
  if (ev.length) bits.push(ev.length <= 2 ? `finished ${listText(ev.map((d) => d.title))}` : `finished ${ev.length} things in your calendar`);
  const mails = done.filter((d) => d.kind === "inbox").length;
  if (mails) bits.push(`dealt with ${plural(mails, "email", "emails")}`);
  const applied = done.filter((d) => d.kind === "jobs").length;
  if (applied) bits.push(`applied for ${plural(applied, "job", "jobs")}`);
  if (done.some((d) => d.kind === "hifz")) bits.push("did your Hifz");
  return bits.length ? `You ${listText(bits)}.` : "";
}

/** What tomorrow holds: events and jobs that close. */
function tomorrowText() {
  const t = addDays(new Date(), 1);
  const bits = [];
  const cal = part("calendar");
  if (cal?.up) {
    const evs = cal.data.events.filter((e) => sameDay(new Date(e.start), t));
    bits.push(...evs.slice(0, 2).map((e) => e.allDay ? e.title : `${e.title} at ${hm(new Date(e.start))}`));
    if (evs.length > 2) bits.push(`${evs.length - 2} more`);
  }
  const jobs = part("jobs");
  const closing = jobs?.up ? jobs.data.due.filter((j) => j.daysLeft === 1).length : 0;
  if (closing) bits.push(`${plural(closing, "job closes", "jobs close")}`);
  return bits.length ? `Tomorrow: ${listText(bits)}.` : "Nothing planned for tomorrow yet.";
}

// ---- Home: drawing it ----

/** The page opens from the phone's own copy, but the Mac can't be reached. */
function away() {
  const here = location.hostname === "localhost";
  $("hero").hidden = false;
  $("hero").className = "next";
  $("hero").replaceChildren(
    el("p", { className: "kicker" }, "Not connected"),
    el("h2", {}, here ? "The dashboard isn't answering." : "I can't reach your Mac."),
    el("p", { className: "sub" }, here ? "It starts by itself, so try again in a minute." : "Check that it's on, and that Tailscale is on here."),
    el("div", { className: "actions" }, el("button", { type: "button", className: "btn primary", onclick: () => start(true) }, "Try again")));
  lostJarvis();
}

async function loadHome(again) {
  lastHome = Date.now();
  $("today").textContent = new Date().toLocaleDateString(en, { weekday: "long", day: "numeric", month: "long" });
  try { home = await (await fetch("api/home")).json(); }
  catch {
    // A phone that just woke up needs a moment before it has a network.
    if (again) away(); else setTimeout(() => loadHome(true), 2000);
    return;
  }
  $("hello").textContent = greeting(home.name);
  $("updated").textContent = `Updated ${hm(new Date())}.`;
  drawToday();
  drawCards();
  if (typeof loadJarvis === "function") loadJarvis();
  if (typeof loadStudy === "function") loadStudy();
}

function drawToday() {
  const tasks = openTasks();
  const done = doneToday();
  const total = tasks.length + done.length;
  const blind = part("calendar")?.up === false; // then nobody knows if the day is clear
  const allDone = !blind && tasks.length === 0 && done.length > 0;

  // The ring: what's in the calendar today. The sphere turns green when everything is done.
  const cal = part("calendar");
  const today = (cal?.up ? cal.data.events : [])
    .filter((e) => !e.allDay)
    .map((e) => ({ start: new Date(e.start), end: new Date(e.end) }))
    .filter((e) => sameDay(e.start, new Date()) || (e.start < new Date() && e.end > new Date()));
  const next = today.filter((e) => e.end > new Date()).sort((x, y) => x.start - y.start)[0];
  core.day(today.map((e) => ({ ...e, next: e === next })));
  core.color(allDone ? "green" : "orange");
  $("stage").classList.toggle("green", allDone);
  $("todayCount").textContent = total ? `${done.length} of ${total} done` : "";

  drawHero(tasks, done, allDone, blind);

  $("todayBlock").hidden = total === 0;
  $("tasks").replaceChildren(...tasks.map(taskRow));
  $("doneList").replaceChildren(...done.map(doneRow));

  // Badges: what's waiting in each app.
  const count = (app) => tasks.filter((t) => t.app === app).length;
  for (const a of apps) badge(a.id, count(a.id));
  badge("home", tasks.length);

  if (wasDone !== null && done.length > wasDone) core.pulse();
  wasDone = done.length;
  if (allDone && wasAllDone === false) burst();
  wasAllDone = allDone;
}

function drawHero(tasks, done, allDone, blind) {
  const hero = $("hero");
  const recap = recapText(done);
  const evening = new Date().getHours() >= 18;
  hero.hidden = false;
  hero.className = "next";

  if (tasks.length) {
    const t = tasks[0];
    const left = tasks.length - 1;
    if (t.key === "hifz") hero.classList.add("hifz");
    const actions = [];
    if (t.tick) actions.push(el("button", { type: "button", className: "btn primary", onclick: () => tickTask(t) }, "Done ✓"));
    actions.push(el("button", { type: "button", className: t.tick ? "btn" : "btn primary", onclick: () => open(t.app, t.place) }, t.open || "Open"));
    if (t.skip) actions.push(el("button", { type: "button", className: "btn", onclick: () => skipTask(t) }, "Skip"));
    hero.replaceChildren(
      el("div", { className: "top" },
        el("div", {},
          el("p", { className: "kicker" }, t.kicker),
          el("h2", {}, t.title),
          t.sub ? el("p", { className: "sub" }, t.sub) : null),
        t.clock ? el("span", { className: "clock" }, t.clock) : null),
      el("div", { className: "actions" }, actions),
      el("p", { className: "peek" }, blind ? "Your calendar isn't answering, so there may be more today." :
        done.length
          ? `${evening ? "Before you finish: " : "So far: "}${recap.replace(/^You /, "you ")} ${left ? `${plural(left, "more thing", "more things")} after this.` : "This is the last one."}`
          : left ? `${plural(left, "more thing", "more things")} today after this.` : "This is the only thing today."));
    return;
  }

  if (allDone) {
    hero.classList.add("clear");
    hero.replaceChildren(
      el("p", { className: "kicker" }, "All done for today"),
      el("h2", {}, evening ? "That's the day. Well done." : "Everything's ticked off."),
      el("p", { className: "sub" }, recap),
      el("ul", { className: "recap" }, done.slice(0, 6).map((d) => el("li", {}, d.title))),
      el("p", { className: "peek" }, tomorrowText()));
    return;
  }

  if (blind) {
    hero.replaceChildren(
      el("p", { className: "kicker" }, "Today"),
      el("h2", {}, "I can't see your calendar."),
      el("p", { className: "sub" }, part("calendar").problem),
      el("div", { className: "actions" }, el("button", { type: "button", className: "btn primary", onclick: loadHome }, "Try again")));
    return;
  }

  hero.replaceChildren(
    el("p", { className: "kicker" }, "Today"),
    el("h2", {}, "A clear day."),
    el("p", { className: "sub" }, "Nothing due and nothing waiting."),
    el("p", { className: "peek" }, tomorrowText()));
}

function taskRow(t) {
  const li = el("li", { className: "task" + (t.urgent ? " urgent" : "") + (t.key === "hifz" ? " hifz" : "") });
  const tick = el("button", { type: "button", className: "tick" + (t.tick ? "" : " placeholder"), textContent: "✓" });
  if (t.tick) {
    tick.title = "Done";
    tick.setAttribute("aria-label", `Done: ${t.title}`);
    tick.onclick = () => tickTask(t, li, tick);
  } else tick.tabIndex = -1;
  const dot = t.color ? el("span", { className: "t-kind" }) : null;
  if (dot) dot.style.background = t.color;
  const main = el("button", { type: "button", className: "t-main", onclick: () => open(t.app, t.place) },
    el("span", { className: "t-title" }, dot, t.title),
    t.sub ? el("span", { className: "t-sub" }, t.sub) : null);
  li.append(tick, main, el("span", { className: "t-when" + (t.soon ? " soon" : "") }, t.when));
  if (t.skip) {
    const x = el("button", { type: "button", className: "skip", textContent: "✕", title: "Not interested" });
    x.setAttribute("aria-label", `Not interested: ${t.title}`);
    x.onclick = () => skipTask(t, li);
    li.append(x);
  }
  return li;
}

function doneRow(d) {
  return el("li", { className: "task" },
    el("span", { className: "tick on", textContent: "✓", ariaHidden: "true" }),
    el("span", { className: "t-main" }, el("span", { className: "t-title" }, d.title), d.sub ? el("span", { className: "t-sub" }, d.sub) : null),
    el("span", { className: "t-when" }, d.at ? hm(new Date(d.at)) : ""));
}

async function tickTask(t, li, tick) {
  if (tick) tick.classList.add("on");
  if (li) li.classList.add("leaving");
  try {
    const undo = await t.tick();
    toast(t.doneText, undo);
  } catch (e) {
    if (tick) tick.classList.remove("on");
    if (li) li.classList.remove("leaving");
    toast(e.message);
    return;
  }
  await loadHome();
}

async function skipTask(t, li) {
  if (li) li.classList.add("leaving");
  try {
    const undo = await t.skip();
    toast(t.skipText, undo);
  } catch (e) {
    if (li) li.classList.remove("leaving");
    toast(e.message);
    return;
  }
  await loadHome();
}

function burst() {
  if (matchMedia("(prefers-reduced-motion: reduce)").matches) return;
  const box = el("div", { className: "confetti" });
  const colors = ["#f0703a", "#22c55e", "#facc15", "#38bdf8", "#f472b6", "#fff"];
  for (let i = 0; i < 36; i++) {
    const p = el("i");
    const angle = Math.random() * Math.PI * 2, dist = 120 + Math.random() * 220;
    p.style.background = colors[i % colors.length];
    p.style.setProperty("--x", `${Math.cos(angle) * dist}px`);
    p.style.setProperty("--y", `${Math.sin(angle) * dist + 120}px`);
    p.style.setProperty("--r", `${Math.random() * 720 - 360}deg`);
    p.style.animationDelay = `${Math.random() * 120}ms`;
    box.append(p);
  }
  document.body.append(box);
  setTimeout(() => box.remove(), 1600);
}

// ---- The cards below: this week, jobs, email ----

function row(when, title, sub, go, extra) {
  const b = el("button", { type: "button", className: "row" },
    el("span", { className: "when" }, when),
    el("span", {}, el("b", {}, title), sub ? el("small", {}, sub) : null),
    extra || null);
  b.onclick = () => open(go);
  return el("li", {}, b);
}

function stat(n, label, hot = false) {
  return el("div", { className: "stat" + (hot && n > 0 ? " hot" : "") }, el("b", {}, String(n)), el("span", {}, label));
}

function drawCards() {
  for (const p of home.parts) {
    const id = { jobs: "cardJobs", inbox: "cardInbox", calendar: "cardCalendar" }[p.kind];
    if (!id) continue;
    $(id).hidden = false;
    const body = $(id).querySelector(".body");
    if (!p.up) { body.replaceChildren(el("p", { className: "problem" }, p.problem)); continue; }
    body.replaceChildren(...{ calendar: comingUp, inbox: inboxCard, jobs: jobsCard }[p.kind](p));
  }
}

/** The next days after today. Today is in the list above. */
function comingUp(p) {
  const tomorrow = addDays(new Date(), 1);
  const events = p.data.events
    .map((e) => ({ ...e, s: new Date(e.start) }))
    .filter((e) => e.s >= tomorrow)
    .sort((a, b) => a.s - b.s)
    .slice(0, 8);
  if (!events.length) return [el("p", { className: "empty" }, "Nothing in the coming week.")];
  const out = [];
  let day = null, ul = null;
  for (const e of events) {
    if (!day || !sameDay(day, e.s)) {
      day = e.s;
      out.push(el("h3", { className: "day-head" }, dayName(e.s)));
      ul = el("ul", { className: "list" });
      out.push(ul);
    }
    const dot = el("span", { className: "dot" });
    dot.style.background = e.color || "var(--muted)";
    const li = row(e.allDay ? "All day" : hm(e.s), [dot, e.title], e.location, p.id);
    // Done early? Tick it off here too.
    if (!e.recurring && appApi(p.id, "")) {
      const t = {
        tick: async () => {
          const r = await post(appApi(p.id, "api/events/done"), { href: e.href, etag: e.eTag, uid: e.uid, calendarId: e.calendarId, title: e.title, start: e.start, end: e.end, allDay: e.allDay }, HEADER.calendar);
          return () => post(appApi(p.id, `api/done/${r.id}/undo`), {}, HEADER.calendar);
        },
        doneText: `"${e.title}" is done.`,
      };
      const tick = el("button", { type: "button", className: "tick small", textContent: "✓", title: "Done" });
      tick.setAttribute("aria-label", `Done: ${e.title}`);
      tick.onclick = () => tickTask(t, li, tick);
      li.classList.add("with-tick");
      li.append(tick);
    }
    ul.append(li);
  }
  return out;
}

function inboxCard(p) {
  const d = p.data;
  const out = [el("div", { className: "stats" }, stat(d.important, "important", true), stat(d.doneToday.length, "done today"))];
  out.push(el("p", { className: "muted" }, d.important ? "They're in Today above." : "Nothing important waiting."));
  if (d.lastCheck) out.push(el("p", { className: "muted" }, `Checked at ${hm(new Date(d.lastCheck))}.`));
  return out;
}

function jobsCard(p) {
  const d = p.data;
  const out = [el("div", { className: "stats" },
    stat(d.fresh, "new", true),
    stat(d.open, "to look at"),
    stat(d.applied, "applied"),
    d.mail ? stat(d.mail, "job emails", true) : null)];
  if (d.auto) out.push(el("p", { className: "muted" }, d.auto.stopped ? "Autopilot has stopped."
    : !d.auto.on ? "Autopilot is off."
    : `Autopilot ${d.auto.doneToday ? "is done for today" : `starts at ${d.auto.time}`}, ${plural(d.auto.ready, "job", "jobs")} ready.`));
  if (!d.top.length) out.push(el("p", { className: "empty" }, "No open jobs right now."));
  const ul = el("ul", { className: "list jobs" });
  for (const j of d.top) {
    const left = j.daysLeft === null || j.daysLeft === undefined ? ""
      : j.daysLeft <= 0 ? "Last day" : j.daysLeft === 1 ? "1 day left" : `${j.daysLeft} days left`;
    ul.append(row(el("span", { className: "pts" }, String(j.points)), j.headline,
      [j.employer, j.place].filter(Boolean).join(" · "), p.id,
      el("span", { className: "left" + (j.daysLeft !== null && j.daysLeft <= 3 ? " soon" : "") }, left)));
  }
  out.push(ul);
  return out;
}

// ---- Installing it as an app ----

const standalone = matchMedia("(display-mode: standalone)").matches || navigator.standalone === true;
let installEvent = null;

function showInstall() {
  if (standalone || localStorage.getItem("dashboard.install") === "no") return;
  const ios = /iPhone|iPad|iPod/.test(navigator.userAgent) || (navigator.platform === "MacIntel" && navigator.maxTouchPoints > 1);
  const how = $("installHow");
  if (installEvent) {
    how.textContent = "It opens full screen, like an app.";
    $("installBtn").hidden = false;
  } else if (ios) {
    how.innerHTML = 'In Safari, tap Share <svg class="share" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-label="Share"><path d="M12 3v12M8 7l4-4 4 4"/><path d="M6 11H5a1 1 0 0 0-1 1v8a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-8a1 1 0 0 0-1-1h-1"/></svg>, then Add to Home Screen.';
  } else if (matchMedia("(max-width: 760px)").matches) {
    how.textContent = "In the browser menu, choose Add to Home screen.";
  } else {
    return; // On the Mac, Safari's File > Add to Dock does it; no need to nag.
  }
  $("install").hidden = false;
}

window.addEventListener("beforeinstallprompt", (ev) => {
  ev.preventDefault();
  installEvent = ev;
  showInstall();
});
$("installBtn").onclick = async () => {
  if (!installEvent) return;
  installEvent.prompt();
  await installEvent.userChoice;
  installEvent = null;
  $("install").hidden = true;
};
$("installClose").onclick = () => {
  localStorage.setItem("dashboard.install", "no");
  $("install").hidden = true;
};
showInstall();

if ("serviceWorker" in navigator) navigator.serviceWorker.register("sw.js").catch(() => { /* works without it */ });

$("refresh").onclick = loadHome;

// Hifz runs from this same address and says when today's portion is all done. Then it's ticked off here too.
window.addEventListener("message", async (e) => {
  if (e.origin !== location.origin || e.data?.hifz !== "done") return;
  const d = new Date();
  const today = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
  if (e.data.date !== today || part("hifz")?.data?.doneAt) return;
  try {
    await post("api/hifz", { done: true });
    toast("Hifz is ticked off for today.", () => post("api/hifz", { done: false }));
  } catch { /* the tick on Home still works */ }
  loadHome();
});

async function start(again) {
  if (!apps.length) {
    try { await loadApps(); }
    catch { if (again) away(); else setTimeout(() => start(true), 2000); return; }
    show(location.hash.slice(1) || "home");
  }
  loadHome(again);
}
document.addEventListener("DOMContentLoaded", () => start());
// Keeps the counts fresh, even while an app is open, and catches up when the phone wakes.
setInterval(() => { if (!document.hidden) start(); }, 30000);
document.addEventListener("visibilitychange", () => { if (!document.hidden && Date.now() - lastHome > 3000) start(); });
// The apps can change between light and dark, or move to another page, so check the top colour now and then.
setInterval(() => { if (!document.hidden) matchTop(); }, 2000);
new IntersectionObserver(matchTop, { root: $("home"), threshold: [0, .05, .1, .2] }).observe($("stage"));
