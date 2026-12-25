"use strict";

// The calendar page. Events come from iCloud through /api/events. Times are
// sent and read as local clock times without a time zone ("2026-12-10T14:30:00").

const $ = (id) => document.getElementById(id);
const DAY = 86400000;
const en = "en-GB";
// A phone starts on the list, which reads better on a small screen.
let view = localStorage.getItem("agenda.view") || (matchMedia("(max-width: 600px)").matches ? "list" : "month");
let anchor = startOfDay(new Date());
let state = null;
let events = [];
let calendars = new Map();
let pictures = [];   // pictures waiting in the add box
let editing = null;  // the event open in the edit window, or null for a new one

// ---- Dates ----

function startOfDay(d) { return new Date(d.getFullYear(), d.getMonth(), d.getDate()); }
function addDays(d, n) { return new Date(d.getFullYear(), d.getMonth(), d.getDate() + n, d.getHours(), d.getMinutes()); }
function startOfWeek(d) { const s = startOfDay(d); return addDays(s, -((s.getDay() + 6) % 7)); } // Monday
const pad = (n) => String(n).padStart(2, "0");
function ymd(d) { return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`; }
function hm(d) { return `${pad(d.getHours())}:${pad(d.getMinutes())}`; }
function local(d) { return `${ymd(d)}T${hm(d)}:00`; }
function sameDay(a, b) { return ymd(a) === ymd(b); }
function parse(s) { return new Date(s); } // no "Z", so it's read as local time
function fromInputs(date, time) { const [y, m, d] = date.split("-").map(Number); const [h, mi] = (time || "00:00").split(":").map(Number); return new Date(y, m - 1, d, h, mi); }

function range() {
  if (view === "month") {
    const first = new Date(anchor.getFullYear(), anchor.getMonth(), 1);
    const from = startOfWeek(first);
    const last = new Date(anchor.getFullYear(), anchor.getMonth() + 1, 0);
    const to = addDays(startOfWeek(last), 7);
    return { from, to };
  }
  if (view === "week") { const from = startOfWeek(anchor); return { from, to: addDays(from, 7) }; }
  return { from: anchor, to: addDays(anchor, 60) };
}

/** Events that touch this day. An all-day event ends at the start of the day after its last day. */
function onDay(day) {
  const start = startOfDay(day), end = addDays(start, 1);
  return events.filter((e) => e._s < end && (e._e > start || (+e._e === +e._s && e._s >= start)))
    .sort((a, b) => (b.allDay - a.allDay) || (a._s - b._s) || a.title.localeCompare(b.title));
}

function color(e) { return calendars.get(e.calendarId)?.color || "#888"; }
function timeText(e) { return e.allDay ? "All day" : `${hm(e._s)}–${hm(e._e)}`; }

async function api(path, body, opts = {}) {
  const init = body === undefined ? {} : {
    method: "POST",
    headers: body instanceof FormData ? { "X-Agenda": "1" } : { "Content-Type": "application/json", "X-Agenda": "1" },
    body: body instanceof FormData ? body : JSON.stringify(body),
  };
  const res = await fetch(path, { ...init, ...opts });
  if (!res.ok) {
    let problem = `The server answered ${res.status}.`;
    try { problem = (await res.json()).problem || problem; } catch { /* not JSON */ }
    throw new Error(problem);
  }
  return res.status === 204 || res.status === 202 ? null : res.json();
}

function showProblem(text) { $("problem").textContent = text || ""; $("problem").hidden = !text; }

// ---- State: calendars, setup, the phone, recently added ----

async function loadState() {
  try { state = await api("api/state"); } catch (e) { showProblem(e.message); return; }
  calendars = new Map(state.calendars.map((c) => [c.id, c]));
  showProblem(state.problem);

  const needsSetup = !state.user || !state.hasPassword;
  $("setup").hidden = !needsSetup;
  if (!state.user) { $("setupText").textContent = "Put your iCloud email as \"user\" in ~/.agenda/settings.json."; $("setupCmd").hidden = true; }
  else if (!state.hasPassword) {
    $("setupText").textContent = "Add an app-specific password for iCloud to the Keychain. Run this in Terminal and paste the password:";
    $("setupCmd").textContent = state.keychainCommand; $("setupCmd").hidden = false;
  }

  $("cals").replaceChildren(...state.calendars.map((c) => {
    const li = document.createElement("li");
    li.innerHTML = `<span class="dot"></span><span></span>`;
    li.firstChild.style.background = c.color;
    li.lastChild.textContent = c.name;
    return li;
  }));

  $("recent").replaceChildren(...(state.recent.length ? state.recent.map(recentItem) : [Object.assign(document.createElement("li"), { className: "hint", textContent: "Nothing yet." })]));
  $("phoneUser").textContent = state.user || "your own address";
  $("phoneWord").textContent = state.mail.words[0] || "cal";
  $("mailStatus").textContent = state.mail.problem ? state.mail.problem
    : state.mail.lastCheck ? `Checked your mail at ${hm(parse(state.mail.lastCheck))}.` : "";
}

function recentItem(a) {
  const li = document.createElement("li");
  if (a.undone) li.className = "gone";
  const what = document.createElement("div");
  what.className = "what";
  const b = document.createElement("b");
  b.textContent = a.title;
  const s = document.createElement("span");
  const when = parse(a.start);
  const from = { phone: "from your phone", picture: "from a picture", text: "from text", jarvis: "by Jarvis", site: "added here" }[a.source] || "";
  s.textContent = `${when.toLocaleDateString(en, { weekday: "short", day: "numeric", month: "short" })}${a.allDay ? "" : " " + hm(when)} · ${a.undone ? "undone" : from}`;
  what.append(b, s);
  li.append(what);
  if (!a.undone) {
    const u = document.createElement("button");
    u.className = "link";
    u.type = "button";
    u.textContent = "Undo";
    u.onclick = async () => {
      if (!confirm(`Remove "${a.title}" from your calendar?`)) return;
      try { await api(`api/added/${a.id}/undo`, {}); } catch (e) { showProblem(e.message); return; }
      await Promise.all([loadState(), load()]);
    };
    li.append(u);
  }
  return li;
}

// ---- Views ----

async function load() {
  const { from, to } = range();
  $("main").setAttribute("aria-busy", "true");
  try {
    const list = await api(`api/events?from=${encodeURIComponent(local(from))}&to=${encodeURIComponent(local(to))}`);
    events = list.map((e) => ({ ...e, _s: parse(e.start), _e: parse(e.end) }));
  } catch (e) {
    events = [];
    if (state?.hasPassword) showProblem(e.message);
  }
  $("main").setAttribute("aria-busy", "false");
  render();
}

function render() {
  document.querySelectorAll(".views button").forEach((b) => b.setAttribute("aria-selected", String(b.dataset.view === view)));
  if (view === "month") {
    $("title").textContent = anchor.toLocaleDateString(en, { month: "long", year: "numeric" });
    renderMonth();
  } else if (view === "week") {
    const s = startOfWeek(anchor), e = addDays(s, 6);
    $("title").textContent = s.getMonth() === e.getMonth()
      ? `${s.getDate()}–${e.getDate()} ${e.toLocaleDateString(en, { month: "long", year: "numeric" })}`
      : `${s.toLocaleDateString(en, { day: "numeric", month: "short" })} – ${e.toLocaleDateString(en, { day: "numeric", month: "short", year: "numeric" })}`;
    renderWeek();
  } else {
    $("title").textContent = `From ${anchor.toLocaleDateString(en, { day: "numeric", month: "long" })}`;
    renderList();
  }
}

function chip(e, inWeek = false) {
  const b = document.createElement("button");
  b.type = "button";
  b.className = "chip" + (e.allDay ? " allday" : "");
  if (e.allDay) {
    b.style.background = color(e);
    b.textContent = e.title;
  } else if (!inWeek) {
    b.innerHTML = `<span class="dot"></span><span class="t"></span>`;
    b.querySelector(".dot").style.background = color(e);
    b.querySelector(".t").textContent = hm(e._s);
    b.append(e.title);
  }
  b.title = `${e.title}, ${timeText(e)}${e.location ? ", " + e.location : ""}`;
  b.onclick = (ev) => { ev.stopPropagation(); openEdit(e); };
  return b;
}

function renderMonth() {
  const { from, to } = range();
  const box = document.createElement("div");
  box.className = "month";
  const head = document.createElement("div");
  head.className = "wdays";
  for (let i = 0; i < 7; i++) {
    const d = document.createElement("div");
    d.textContent = addDays(from, i).toLocaleDateString(en, { weekday: "short" });
    head.append(d);
  }
  const weeks = document.createElement("div");
  weeks.className = "weeks";
  const today = new Date();
  for (let w = from; w < to; w = addDays(w, 7)) {
    const row = document.createElement("div");
    row.className = "wk";
    for (let i = 0; i < 7; i++) {
      const day = addDays(w, i);
      const cell = document.createElement("div");
      cell.className = "day" + (day.getMonth() !== anchor.getMonth() ? " other" : "") + (sameDay(day, today) ? " today" : "");
      const num = document.createElement("span");
      num.className = "num";
      num.textContent = day.getDate();
      cell.append(num);
      const list = onDay(day);
      list.slice(0, 3).forEach((e) => cell.append(chip(e)));
      if (list.length > 3) {
        const more = document.createElement("button");
        more.type = "button";
        more.className = "more";
        more.textContent = `${list.length - 3} more`;
        more.onclick = (ev) => { ev.stopPropagation(); anchor = day; setView("week"); };
        cell.append(more);
      }
      cell.onclick = () => openNew(fromInputs(ymd(day), "09:00"));
      row.append(cell);
    }
    weeks.append(row);
  }
  box.append(head, weeks);
  $("main").replaceChildren(box);
}

function renderWeek() {
  const from = startOfWeek(anchor);
  const today = new Date();
  const box = document.createElement("div");
  box.className = "week";

  const head = document.createElement("div");
  head.className = "week-head";
  head.append(document.createElement("div"));
  const all = document.createElement("div");
  all.className = "week-all";
  const label = document.createElement("div");
  label.textContent = "all day";
  all.append(label);

  const body = document.createElement("div");
  body.className = "week-body";
  const hours = document.createElement("div");
  hours.className = "hours";
  for (let h = 0; h < 24; h++) {
    const d = document.createElement("div");
    d.textContent = h === 0 ? "" : `${pad(h)}:00`;
    hours.append(d);
  }
  body.append(hours);

  const hourPx = parseFloat(getComputedStyle(document.documentElement).getPropertyValue("--hour")) || 48;
  for (let i = 0; i < 7; i++) {
    const day = addDays(from, i);
    const isToday = sameDay(day, today);
    const h = document.createElement("div");
    if (isToday) h.className = "today";
    h.innerHTML = `<span></span><b></b>`;
    h.firstChild.textContent = day.toLocaleDateString(en, { weekday: "short" });
    h.lastChild.textContent = day.getDate();
    head.append(h);

    const list = onDay(day);
    const a = document.createElement("div");
    list.filter((e) => e.allDay).forEach((e) => a.append(chip(e, true)));
    all.append(a);

    const col = document.createElement("div");
    col.className = "col" + (isToday ? " today" : "");
    col.onclick = (ev) => {
      const y = ev.offsetY;
      const minutes = Math.floor((y / hourPx) * 2) * 30;
      openNew(new Date(day.getFullYear(), day.getMonth(), day.getDate(), Math.floor(minutes / 60), minutes % 60));
    };
    // Side by side when they overlap: each event gets a lane, and a group of overlapping events shares the width.
    const timed = list.filter((e) => !e.allDay);
    const lanes = [];
    const placed = timed.map((e) => {
      const s = Math.max(e._s, startOfDay(day)), f = Math.min(e._e, addDays(startOfDay(day), 1));
      let lane = lanes.findIndex((end) => end <= s);
      if (lane < 0) { lane = lanes.length; lanes.push(f); } else lanes[lane] = f;
      return { e, s, f, lane };
    });
    placed.forEach((p) => {
      const overlapping = placed.filter((q) => q.s < p.f && q.f > p.s);
      const n = Math.max(...overlapping.map((q) => q.lane)) + 1;
      const b = document.createElement("button");
      b.type = "button";
      b.className = "ev";
      const top = ((p.s - startOfDay(day)) / 3600000) * hourPx;
      const height = Math.max(((p.f - p.s) / 3600000) * hourPx - 2, 18);
      Object.assign(b.style, {
        top: `${top}px`, height: `${height}px`, background: color(p.e),
        left: `calc(${(p.lane / n) * 100}% + 2px)`, width: `calc(${100 / n}% - 4px)`, right: "auto",
      });
      b.innerHTML = `<b></b><span></span>`;
      b.firstChild.textContent = p.e.title;
      b.lastChild.textContent = `${hm(p.e._s)}${p.e.location ? " · " + p.e.location : ""}`;
      b.title = `${p.e.title}, ${timeText(p.e)}`;
      b.onclick = (ev) => { ev.stopPropagation(); openEdit(p.e); };
      col.append(b);
    });
    if (isToday) {
      const now = document.createElement("div");
      now.className = "now";
      now.style.top = `${((today - startOfDay(today)) / 3600000) * hourPx}px`;
      col.append(now);
    }
    body.append(col);
  }

  box.append(head, all, body);
  $("main").replaceChildren(box);
  // Start the view at 7:00, or an hour before now if it's later.
  const first = sameDay(startOfWeek(today), from) ? Math.max(7, today.getHours() - 1) : 7;
  body.scrollTop = first * hourPx;
}

function renderList() {
  const box = document.createElement("div");
  box.className = "agenda";
  const today = new Date();
  let any = false;
  for (let d = anchor, i = 0; i < 60; i++, d = addDays(d, 1)) {
    const list = onDay(d);
    if (!list.length) continue;
    any = true;
    const h = document.createElement("h3");
    h.textContent = sameDay(d, today) ? "Today" : sameDay(d, addDays(today, 1)) ? "Tomorrow"
      : d.toLocaleDateString(en, { weekday: "long", day: "numeric", month: "long" });
    if (sameDay(d, today)) h.className = "today";
    box.append(h);
    list.forEach((e) => {
      const b = document.createElement("button");
      b.type = "button";
      b.className = "item";
      b.innerHTML = `<span class="when"></span><span class="what"><b></b><span></span></span>`;
      b.querySelector(".when").textContent = timeText(e);
      const dot = document.createElement("span");
      dot.className = "dot";
      dot.style.background = color(e);
      b.querySelector("b").append(dot, e.title);
      b.querySelector(".what > span").textContent = [e.location, calendars.get(e.calendarId)?.name].filter(Boolean).join(" · ");
      b.onclick = () => openEdit(e);
      const row = document.createElement("div");
      row.className = "item-row";
      row.append(b);
      if (!e.recurring) {
        const tick = document.createElement("button");
        tick.type = "button";
        tick.className = "tick";
        tick.textContent = "✓";
        tick.title = `Done: take "${e.title}" off the calendar`;
        tick.setAttribute("aria-label", tick.title);
        tick.onclick = () => tickOff(e);
        row.append(tick);
      }
      box.append(row);
    });
  }
  if (!any) box.innerHTML = `<p class="empty">Nothing in the next 60 days.</p>`;
  $("main").replaceChildren(box);
}

function setView(v) {
  // Leaving the month that has today in it: start at today, not the 1st.
  const today = startOfDay(new Date());
  if (view === "month" && v !== "month" && anchor.getMonth() === today.getMonth() && anchor.getFullYear() === today.getFullYear()) anchor = today;
  view = v;
  localStorage.setItem("agenda.view", v);
  load();
}

function move(step) {
  if (view === "month") anchor = new Date(anchor.getFullYear(), anchor.getMonth() + step, 1);
  else if (view === "week") anchor = addDays(anchor, 7 * step);
  else anchor = addDays(anchor, 30 * step);
  load();
}

// ---- The edit window ----

function fillCalendars(select, chosen) {
  select.replaceChildren(...(state?.calendars || []).map((c) => new Option(c.name, c.id, false, c.id === chosen)));
}

function openNew(start) {
  editing = null;
  showEdit({ title: "", _s: start, _e: new Date(+start + 3600000), allDay: false, calendarId: state?.calendarId });
}

function openEdit(e) {
  editing = e;
  showEdit(e);
}

function showEdit(e) {
  $("eTitleHead").textContent = editing ? "Event" : "New event";
  $("eTitle").value = e.title;
  $("eAllDay").checked = e.allDay;
  // An all-day event's end is the day after its last day; show the last day.
  const lastDay = e.allDay ? addDays(e._e, -1) < e._s ? e._s : addDays(e._e, -1) : e._e;
  $("eStartDate").value = ymd(e._s);
  $("eStartTime").value = hm(e._s);
  $("eEndDate").value = ymd(lastDay);
  $("eEndTime").value = hm(e._e);
  $("eLocation").value = e.location || "";
  $("eNotes").value = e.notes || "";
  fillCalendars($("eCalendar"), e.calendarId);
  $("eCalendar").disabled = !!editing; // moving between calendars isn't supported yet
  const repeats = !!editing?.recurring;
  $("eRepeat").hidden = !repeats;
  $("eSave").disabled = repeats;
  $("eDelete").hidden = !editing;
  $("eDelete").disabled = repeats;
  $("eDone").hidden = !editing || repeats;
  $("eProblem").hidden = true;
  syncAllDay();
  $("edit").showModal();
  $("eTitle").focus();
}

function syncAllDay() {
  const all = $("eAllDay").checked;
  document.querySelectorAll("#edit .time").forEach((l) => (l.hidden = all));
}
$("eAllDay").onchange = syncAllDay;

// Moving the start moves the end with it, keeping the length.
let lastStart = null;
$("eStartDate").onfocus = $("eStartTime").onfocus = () => { lastStart = fromInputs($("eStartDate").value, $("eStartTime").value); };
$("eStartDate").onchange = $("eStartTime").onchange = () => {
  const s = fromInputs($("eStartDate").value, $("eStartTime").value);
  const f = fromInputs($("eEndDate").value, $("eEndTime").value);
  if (lastStart && !isNaN(s)) {
    const nf = new Date(+f + (s - lastStart));
    $("eEndDate").value = ymd(nf);
    $("eEndTime").value = hm(nf);
  }
  lastStart = s;
};

function draftFromForm() {
  const all = $("eAllDay").checked;
  const start = fromInputs($("eStartDate").value, all ? "00:00" : $("eStartTime").value);
  let end = fromInputs($("eEndDate").value, all ? "00:00" : $("eEndTime").value);
  if (all) end = addDays(end, 1); // stored as the day after the last day
  return {
    title: $("eTitle").value.trim(), start: local(start), end: local(end), allDay: all,
    location: $("eLocation").value.trim() || null, notes: $("eNotes").value.trim() || null,
    calendarId: $("eCalendar").value,
  };
}

$("eForm").onsubmit = async (ev) => {
  ev.preventDefault();
  const d = draftFromForm();
  if (d.end < d.start) { $("eProblem").textContent = "It ends before it starts."; $("eProblem").hidden = false; return; }
  $("eSave").disabled = true;
  try {
    if (editing) await api("api/events/update", { ...d, href: editing.href, etag: editing.eTag, uid: editing.uid, calendarId: editing.calendarId });
    else await api("api/events", d);
    $("edit").close();
    await Promise.all([load(), loadState()]);
  } catch (e) {
    $("eProblem").textContent = e.message;
    $("eProblem").hidden = false;
  } finally {
    $("eSave").disabled = false;
  }
};

$("eDelete").onclick = async () => {
  if (!editing || !confirm(`Delete "${editing.title}"? It goes from your phone too.`)) return;
  try {
    await api("api/events/delete", { href: editing.href, etag: editing.eTag, calendarId: editing.calendarId, start: editing.start, end: editing.end });
    $("edit").close();
    await load();
  } catch (e) {
    $("eProblem").textContent = e.message;
    $("eProblem").hidden = false;
  }
};
$("eCancel").onclick = () => $("edit").close();
$("eDone").onclick = async () => {
  if (!editing) return;
  try {
    await tickOff(editing);
    $("edit").close();
  } catch (e) {
    $("eProblem").textContent = e.message;
    $("eProblem").hidden = false;
  }
};

// ---- Ticking off: the event leaves the calendar, and Undo puts it back ----

let toastTimer = 0;
function toast(text, undo) {
  $("toastText").textContent = text;
  $("toastUndo").hidden = !undo;
  $("toastUndo").onclick = async () => { $("toast").hidden = true; await undo(); };
  $("toast").hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => ($("toast").hidden = true), 8000);
}

async function tickOff(e) {
  const r = await api("api/events/done", { href: e.href, etag: e.eTag, uid: e.uid, calendarId: e.calendarId, title: e.title, start: e.start, end: e.end, allDay: e.allDay });
  events = events.filter((x) => x.href !== e.href);
  render();
  toast(`"${e.title}" is done.`, async () => {
    try { await api(`api/done/${r.id}/undo`, {}); } catch (err) { showProblem(err.message); }
    await load();
  });
}

// ---- Adding from screenshots, photos and text ----

function addPictures(files) {
  for (const f of files) {
    if (!(f.type.startsWith("image/") || /\.heic$/i.test(f.name))) continue;
    if (pictures.length >= 8) break;
    pictures.push(f);
  }
  showPictures();
}

function showPictures() {
  $("thumbs").replaceChildren(...pictures.map((f) => {
    const img = document.createElement("img");
    img.alt = f.name || "Pasted picture";
    if (f.type !== "image/heic") img.src = URL.createObjectURL(f);
    return img;
  }));
  $("clearAdd").hidden = pictures.length === 0 && !$("addText").value;
}

// Pasting a picture anywhere on the page puts it in the add box, unless the edit window is open.
document.addEventListener("paste", (ev) => {
  if ($("edit").open) return;
  const files = [...(ev.clipboardData?.files || [])].filter((f) => f.type.startsWith("image/"));
  if (!files.length) return;
  ev.preventDefault();
  addPictures(files);
  $("addStatus").textContent = "Got it. Press Find events.";
  $("find").focus();
});

const drop = $("drop");
["dragenter", "dragover"].forEach((t) => document.addEventListener(t, (ev) => { ev.preventDefault(); drop.classList.add("over"); }));
["dragleave", "drop"].forEach((t) => document.addEventListener(t, () => drop.classList.remove("over")));
document.addEventListener("drop", (ev) => {
  ev.preventDefault();
  if (ev.dataTransfer?.files?.length) addPictures(ev.dataTransfer.files);
});
$("pick").onchange = () => { addPictures($("pick").files); $("pick").value = ""; };
$("addText").oninput = () => { $("clearAdd").hidden = pictures.length === 0 && !$("addText").value; };
$("addText").onkeydown = (ev) => { if (ev.key === "Enter" && (ev.metaKey || ev.ctrlKey)) $("find").click(); };
$("clearAdd").onclick = () => {
  pictures = [];
  $("addText").value = "";
  $("found").replaceChildren();
  showPictures();
  $("addStatus").textContent = "It reads it on your Mac and shows what it found. Nothing is added until you press Add.";
};

$("find").onclick = async () => {
  const text = $("addText").value.trim();
  if (!pictures.length && !text) { $("addStatus").textContent = "Paste a screenshot, drop a photo, or write something first."; return; }
  const form = new FormData();
  form.append("text", text);
  pictures.forEach((f) => form.append("files", f, f.name || "pasted.png"));
  $("find").disabled = true;
  $("find").textContent = "Reading...";
  $("addStatus").textContent = pictures.length > 1
    ? `Reading ${pictures.length} pictures, one at a time. It takes about half a minute each.`
    : pictures.length ? "Reading the picture. It takes about half a minute." : "Reading.";
  try {
    const drafts = await api("api/read", form);
    showFound(drafts, pictures.length ? "picture" : "text");
    $("addStatus").textContent = drafts.length
      ? drafts.length === 1 ? "Found one event. Check it, then press Add." : `Found ${drafts.length} events. Check them, then press Add.`
      : "Found no event with a date. Try a clearer picture, or type it.";
  } catch (e) {
    $("addStatus").textContent = e.message;
  } finally {
    $("find").disabled = false;
    $("find").textContent = "Find events";
  }
};

function showFound(drafts, source) {
  const cards = drafts.map((d) => {
    const s = parse(d.start), f = parse(d.end);
    const card = document.createElement("div");
    card.className = "found";
    card.innerHTML = `
      <input class="f-title" aria-label="Title">
      <div class="two"><input type="date" class="f-date" aria-label="Date"><input type="time" class="f-start" aria-label="Starts" step="300"><input type="time" class="f-end" aria-label="Ends" step="300"></div>
      <label class="hint"><input type="checkbox" class="f-all"> All day</label>
      <input class="f-loc" placeholder="Place" aria-label="Place">
      <input class="f-notes" placeholder="Notes" aria-label="Notes">
      <p class="hint f-remind" hidden>Reminds you 3 months, 1 month and 1 week before, on your phone too.</p>
      <div class="row"><select class="f-cal" aria-label="Calendar"></select><button class="btn primary small f-add" type="button">Add</button></div>`;
    const q = (c) => card.querySelector(c);
    q(".f-title").value = d.title;
    q(".f-date").value = ymd(s);
    q(".f-start").value = hm(s);
    q(".f-end").value = hm(f);
    q(".f-all").checked = d.allDay;
    q(".f-loc").value = d.location || "";
    q(".f-notes").value = d.notes || "";
    fillCalendars(q(".f-cal"), state?.calendarId);
    if (d.expires) {
      // Only what runs out and when: no place or notes from an ID card.
      q(".f-remind").hidden = false;
      q(".f-loc").hidden = q(".f-notes").hidden = true;
    }
    const syncTimes = () => { q(".f-start").hidden = q(".f-end").hidden = q(".f-all").checked; };
    q(".f-all").onchange = syncTimes;
    syncTimes();
    q(".f-add").onclick = async () => {
      const all = q(".f-all").checked;
      const start = fromInputs(q(".f-date").value, all ? "00:00" : q(".f-start").value);
      let end = all ? addDays(start, 1) : fromInputs(q(".f-date").value, q(".f-end").value || q(".f-start").value);
      if (!all && end <= start) end = new Date(+start + 3600000);
      q(".f-add").disabled = true;
      try {
        await api("api/events", {
          title: q(".f-title").value.trim(), start: local(start), end: local(end), allDay: all,
          location: q(".f-loc").value.trim() || null, notes: q(".f-notes").value.trim() || null,
          calendarId: q(".f-cal").value, source, expires: !!d.expires,
        });
        q(".row").innerHTML = `<span class="added">Added ✓</span>`;
        anchor = startOfDay(start);
        await Promise.all([load(), loadState()]);
      } catch (e) {
        q(".f-add").disabled = false;
        $("addStatus").textContent = e.message;
      }
    };
    return card;
  });
  $("found").replaceChildren(...cards);
}

// ---- Buttons and keys ----

document.querySelectorAll(".views button").forEach((b) => (b.onclick = () => setView(b.dataset.view)));
$("prev").onclick = () => move(-1);
$("next").onclick = () => move(1);
$("today").onclick = () => { anchor = startOfDay(new Date()); load(); };
$("newEvent").onclick = () => {
  const now = new Date();
  openNew(new Date(now.getFullYear(), now.getMonth(), now.getDate(), now.getHours() + 1, 0));
};

document.addEventListener("keydown", (ev) => {
  if ($("edit").open || ev.metaKey || ev.ctrlKey || ev.altKey) return;
  if (["INPUT", "TEXTAREA", "SELECT"].includes(document.activeElement.tagName)) return;
  const k = ev.key.toLowerCase();
  if (ev.key === "ArrowLeft") move(-1);
  else if (ev.key === "ArrowRight") move(1);
  else if (k === "t") $("today").click();
  else if (k === "m") setView("month");
  else if (k === "w") setView("week");
  else if (k === "l") setView("list");
  else if (k === "n") $("newEvent").click();
  else return;
  ev.preventDefault();
});

loadState().then(load);
setInterval(loadState, 60000);
