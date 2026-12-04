"use strict";

// The inbox page. Lists come from /api/mails and /api/search, one page of 50 at a time.

const $ = (id) => document.getElementById(id);
const PAGE = 50;
let view = "important";     // important, all or search
let lastList = "important"; // where to go back to when the search box is emptied
let offset = 0;
let state = null;
let pollTimer = null;
let searchTimer = null;

async function api(path, body) {
  const opts = body === undefined ? {} : {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-Inbox": "1" },
    body: JSON.stringify(body),
  };
  const res = await fetch(path, opts);
  if (!res.ok) {
    let problem = `The server answered ${res.status}.`;
    try { problem = (await res.json()).problem || problem; } catch { /* not JSON */ }
    throw new Error(problem);
  }
  return res.status === 204 || res.status === 202 ? null : res.json();
}

function when(iso) {
  const d = new Date(iso);
  const now = new Date();
  if (d.toDateString() === now.toDateString())
    return d.toLocaleTimeString("sv-SE", { hour: "2-digit", minute: "2-digit" });
  const opts = { day: "numeric", month: "short" };
  if (d.getFullYear() !== now.getFullYear()) opts.year = "numeric";
  return d.toLocaleDateString("en-GB", opts);
}

function escapeHtml(s) {
  return s.replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
}

// ---- State: counts, the check in progress, setup ----

async function loadState() {
  try {
    state = await api("api/state");
  } catch (e) {
    $("problem").textContent = e.message;
    $("problem").hidden = false;
    return;
  }
  const s = state.status;
  $("nImportant").textContent = state.counts.important || "";
  $("nAll").textContent = state.counts.all || "";
  $("checkNow").disabled = s.running;
  if (s.running) {
    $("statusText").textContent = s.total ? `${s.stage}: ${s.done} of ${s.total}` : `${s.stage}…`;
  } else {
    $("statusText").textContent = state.lastCheck ? `Checked ${when(state.lastCheck)}` : "Not checked yet";
  }
  $("problem").textContent = s.problem || "";
  $("problem").hidden = !s.problem;
  showSetup();
  fillCategories();

  clearTimeout(pollTimer);
  pollTimer = setTimeout(async () => {
    const before = countsKey;
    await loadState();
    if (countsKey !== before) refreshQuietly();
  }, s.running ? 3000 : 60000);
  countsKey = `${state.counts.all}/${state.counts.important}/${state.counts.unsorted}`;
}

let countsKey = "";
let lastRefresh = 0;

// New mail came in or got sorted. Redraw the list, but not while I'm reading
// an email or scrolled down, and not more than every 15 seconds.
function refreshQuietly() {
  if (view === "search" || document.querySelector(".mail.on") || window.scrollY > 100) return;
  if (Date.now() - lastRefresh < 15000) return;
  load(false);
}

function showSetup() {
  const steps = $("setupSteps");
  steps.innerHTML = "";
  if (!state.user) {
    $("setupText").textContent = "Tell it which mailbox to read.";
    steps.innerHTML = "<li>Open <code>~/.inbox/settings.json</code> and put your email address in <code>mailUser</code>.</li>";
  } else if (!state.hasPassword) {
    $("setupText").textContent = `It needs an app-specific password for ${state.user}, kept in the Keychain.`;
    steps.innerHTML = "<li>Make an app-specific password at account.apple.com (Sign-In and Security).</li>" +
      "<li>Run this in Terminal and paste the password when it asks:<code class=\"cmd\"></code></li>" +
      "<li>Press Check now.</li>";
    steps.querySelector(".cmd").textContent = state.keychainCommand;
  }
  $("setup").hidden = steps.children.length === 0;
}

function fillCategories() {
  const sel = $("category");
  const have = [...sel.options].map((o) => o.value);
  for (const c of state.categories) {
    if (have.includes(c)) continue;
    const o = document.createElement("option");
    o.value = c;
    o.textContent = c[0].toUpperCase() + c.slice(1);
    sel.append(o);
  }
}

// ---- Lists ----

async function load(more) {
  lastRefresh = Date.now();
  offset = more ? offset + PAGE : 0;
  const q = $("q").value.trim();
  let path;
  if (view === "search") {
    const p = new URLSearchParams({ q, offset });
    if ($("qImportant").checked) p.set("important", "true");
    if ($("qSort").value === "newest") p.set("newest", "true");
    path = "api/search?" + p;
  } else {
    const p = new URLSearchParams({ view, offset });
    if (view === "all" && $("category").value) p.set("category", $("category").value);
    path = "api/mails?" + p;
  }

  let rows;
  try {
    rows = await api(path);
  } catch (e) {
    $("message").textContent = e.message;
    return;
  }
  if (view === "search" && $("q").value.trim() !== q) return; // a newer search is on its way

  const list = $("mails");
  if (!more) list.innerHTML = "";
  rows.forEach((r) => list.append(row(r)));
  $("more").hidden = rows.length < PAGE;

  const shown = list.children.length;
  if (shown > 0) $("message").textContent = view === "search" ? `${shown}${rows.length === PAGE ? "+" : ""} found` : "";
  else if (view === "search") $("message").textContent = "Nothing found. Try fewer or shorter words.";
  else if (state && state.status.running) $("message").textContent = "Reading your email. They show up here as they're sorted.";
  else if (view === "important") $("message").textContent = "Nothing important. Nice.";
  else $("message").textContent = "No email yet.";
}

function row(r) {
  const li = $("mailRow").content.firstElementChild.cloneNode(true);
  li.dataset.id = r.id;
  const sender = r.fromName || r.fromAddress;
  li.querySelector(".from").textContent = sender;
  li.querySelector(".date").textContent = when(r.received);
  li.querySelector(".subject").textContent = r.subject || "(no subject)";

  const summary = li.querySelector(".summary");
  if (r.kind !== "Inbox") summary.insertAdjacentHTML("beforeend", `<span class="tag">${escapeHtml(r.kind === "Sent" ? "Sent" : r.folder)}</span>`);
  else if (r.category) summary.insertAdjacentHTML("beforeend", `<span class="tag">${escapeHtml(r.category)}</span>`);
  if (r.hasAttachments) summary.insertAdjacentHTML("beforeend", '<span class="tag" title="Has attachments">📎</span>');
  if (r.snippet) {
    // The search marks hits with \u0001 and \u0002. Escape first, then turn them into <mark>.
    summary.insertAdjacentHTML("beforeend", escapeHtml(r.snippet).replace(/\u0001/g, "<mark>").replace(/\u0002/g, "</mark>"));
  } else if (r.summary) {
    summary.append(r.summary);
  }

  const star = li.querySelector(".star");
  if (r.kind === "Inbox") {
    star.textContent = "★";
    star.classList.toggle("yes", r.isImportant);
    star.setAttribute("aria-label", r.isImportant ? "Important. Mark as not important" : "Mark as important");
    star.title = r.isImportant ? "Important" : "Not important";
    star.onclick = () => setMark(li, r, !r.isImportant);
  } else {
    star.disabled = true;
  }

  const done = li.querySelector(".done");
  if (r.kind === "Inbox") {
    li.classList.toggle("is-done", r.done);
    done.classList.toggle("yes", r.done);
    done.setAttribute("aria-label", r.done ? "Done. Move back to important" : "Done, move out of important");
    done.title = r.done ? "Done (click to undo)" : "Done";
    done.onclick = () => setDone(li, r, !r.done);
  } else {
    done.hidden = true;
  }

  const open = li.querySelector(".open");
  open.setAttribute("aria-expanded", "false");
  open.onclick = () => toggle(li, r);
  return li;
}

async function setDone(li, r, done) {
  try {
    await api(`api/mails/${r.id}/done`, { done });
  } catch (e) { $("message").textContent = e.message; return; }
  if (done && view === "important") {
    // Leaves the list. Undo puts it back.
    const next = li.nextSibling;
    li.remove();
    const msg = $("message");
    msg.textContent = "Moved to Everything. ";
    const undo = document.createElement("button");
    undo.className = "link";
    undo.type = "button";
    undo.textContent = "Undo";
    undo.onclick = async () => {
      await api(`api/mails/${r.id}/done`, { done: false });
      msg.textContent = "";
      const back = row({ ...r, done: false });
      $("mails").insertBefore(back, next && next.parentNode ? next : null);
      loadState();
    };
    msg.append(undo);
    loadState();
  } else {
    await refreshRow(li, r.id);
  }
}

async function toggle(li, r) {
  const detail = li.querySelector(".detail");
  const open = li.querySelector(".open");
  if (!detail.hidden) {
    detail.hidden = true;
    li.classList.remove("on");
    open.setAttribute("aria-expanded", "false");
    return;
  }
  let m;
  try { m = await api(`api/mails/${r.id}`); } catch (e) { $("message").textContent = e.message; return; }
  r = m.row;
  li.classList.add("on");
  open.setAttribute("aria-expanded", "true");
  detail.hidden = false;

  const parts = [`From ${r.fromName ? `${r.fromName} <${r.fromAddress}>` : r.fromAddress}`];
  if (m.to.length) parts.push(`to ${m.to.slice(0, 4).join(", ")}${m.to.length > 4 ? ` and ${m.to.length - 4} more` : ""}`);
  parts.push(new Date(r.received).toLocaleString("en-GB", { dateStyle: "medium", timeStyle: "short" }));
  if (r.folder !== "INBOX") parts.push(`in ${r.folder}`);
  if (m.attachments.length) parts.push(`attachments: ${m.attachments.join(", ")}`);
  if (r.kind === "Inbox") parts.push(why(r));
  detail.querySelector(".meta").textContent = parts.join(" · ");
  detail.querySelector(".text").textContent = m.body || "(This email has no text.)";
  setUpReply(li, m);

  const actions = detail.querySelector(".actions");
  actions.innerHTML = "";
  if (m.mailLink) {
    const a = document.createElement("a");
    a.className = "btn small";
    a.href = m.mailLink;
    a.textContent = "Show in Mail";
    actions.append(a);
  }
  if (r.kind === "Inbox") {
    const who = r.fromName || r.fromAddress;
    if (r.senderRule === null) {
      actions.append(button(`Always important from ${who}`, () => setSender(li, r, true)));
      actions.append(button(`Never important from ${who}`, () => setSender(li, r, false)));
    } else {
      actions.append(button(`Stop treating ${who} as ${r.senderRule ? "always" : "never"} important`, () => setSender(li, r, null)));
    }
    if (r.mark !== null) actions.append(button("Undo my mark", () => setMark(li, r, null)));
  }
}

// The reply box: the AI writes a draft from my note, I change it, and it opens in Mail.
function setUpReply(li, m) {
  const box = li.querySelector(".reply");
  const r = m.row;
  box.hidden = r.kind === "Sent";
  if (box.hidden) return;
  const note = box.querySelector(".note");
  const text = box.querySelector("textarea");
  const hint = box.querySelector(".hint");
  const say = (t, problem = false) => { hint.textContent = t; hint.classList.toggle("problem", problem); };
  text.value = m.draft || "";
  say(`To ${m.replyTo}`);

  const write = box.querySelector(".write");
  write.onclick = async () => {
    write.disabled = true;
    write.textContent = "Writing...";
    say("The local AI is writing. It takes up to a minute, longer while it's sorting mail.");
    try {
      const res = await api(`api/mails/${r.id}/reply`, { note: note.value.trim() || null });
      text.value = res.text;
      say("Check it, fill in anything in [brackets], then open it in Mail.");
    } catch (e) {
      say(e.message, true);
    } finally {
      write.disabled = false;
      write.textContent = "Write again";
    }
  };
  text.onchange = () => api(`api/mails/${r.id}/draft`, { text: text.value }).catch((e) => say(e.message, true));

  box.querySelector(".copy").onclick = async () => {
    await navigator.clipboard.writeText(text.value);
    say("Copied.");
  };

  const openMail = box.querySelector(".open-mail");
  openMail.onclick = async () => {
    if (/\[[^\]]+\]/.test(text.value) && !confirm("The reply still has something in [brackets]. Open it anyway?")) return;
    openMail.disabled = true;
    try {
      await api(`api/mails/${r.id}/open-reply`, { text: text.value });
      say("Opened in Mail. Check it and press send there. It's marked done.");
      li.classList.add("is-done");
      li.querySelector(".done").classList.add("yes");
      loadState();
    } catch (e) {
      say(e.message, true);
    } finally {
      openMail.disabled = false;
    }
  };
}

function why(r) {
  if (r.mark !== null) return "you marked it";
  if (r.senderRule !== null) return `you said this sender is ${r.senderRule ? "always" : "never"} important`;
  if (r.judgedBy === "ai") return "sorted by the local AI";
  if (r.judgedBy === "rules") return r.important ? "you've written to this sender" : "sorted by the rules";
  return "not sorted yet";
}

function button(text, onclick) {
  const b = document.createElement("button");
  b.type = "button";
  b.className = "btn small";
  b.textContent = text;
  b.onclick = onclick;
  return b;
}

async function setMark(li, r, important) {
  try {
    await api(`api/mails/${r.id}/mark`, { important });
  } catch (e) { $("message").textContent = e.message; return; }
  await refreshRow(li, r.id);
}

async function setSender(li, r, important) {
  try {
    await api("api/senders", { address: r.fromAddress, important });
  } catch (e) { $("message").textContent = e.message; return; }
  // Every email from this sender changes, so reload the list but keep this one open.
  await load(false);
  await loadState();
  const again = document.querySelector(`.mail[data-id="${r.id}"]`);
  if (again) {
    again.querySelector(".open").click();
    again.scrollIntoView({ block: "nearest" });
  }
}

/** Redraws one row after a change, and keeps it open if it was. */
async function refreshRow(li, id) {
  const wasOpen = li.classList.contains("on");
  const m = await api(`api/mails/${id}`);
  const fresh = row(m.row);
  li.replaceWith(fresh);
  if (wasOpen) await toggle(fresh, m.row);
  loadState();
}

// ---- Tabs, search and buttons ----

function select(v) {
  view = v;
  if (v !== "search") lastList = v;
  document.querySelectorAll("#tabs button").forEach((b) => b.setAttribute("aria-selected", String(b.dataset.view === v)));
  $("category").hidden = v !== "all";
  load(false);
}

document.querySelectorAll("#tabs button").forEach((b) => (b.onclick = () => select(b.dataset.view)));
$("category").onchange = () => load(false);
$("more").onclick = () => load(true);

$("q").addEventListener("input", () => {
  clearTimeout(searchTimer);
  searchTimer = setTimeout(() => {
    const has = $("q").value.trim().length > 0;
    $("searchTab").hidden = !has;
    select(has ? "search" : lastList);
  }, 250);
});
$("searchForm").onsubmit = (e) => { e.preventDefault(); if ($("q").value.trim()) select("search"); };
$("qImportant").onchange = $("qSort").onchange = () => { if ($("q").value.trim()) select("search"); };

// "/" jumps to the search box, like on many sites.
document.addEventListener("keydown", (e) => {
  if (e.key === "/" && !["INPUT", "TEXTAREA", "SELECT"].includes(document.activeElement.tagName)) { e.preventDefault(); $("q").focus(); }
});

$("checkNow").onclick = async () => {
  $("checkNow").disabled = true;
  try { await api("api/check", {}); } catch (e) { $("problem").textContent = e.message; $("problem").hidden = false; }
  setTimeout(loadState, 500);
};

loadState().then(() => load(false));
