"use strict";

// Talking to Jarvis: tap the sphere and speak, or write. The Jarvis app on this Mac
// (passed through at /apps/jarvis/) answers one line of JSON at a time, so the answer
// shows while it's being written:
//   { doing } what it's busy with, { text } a piece of the answer, { clear } what it wrote so
//   far was only thinking out loud, { card } something it did or found, { problem } what went wrong,
//   { patient } what I say next can take a while.

const EXAMPLES = [
  "Remind me tomorrow at 5 to call home",
  "I want to look at leasing a car",
  "What do I have on Thursday?",
  "Dentist on 7 January at 2",
  "Today I learnt that a hash index can't do ranges",
];

/** Before bed there's another thing to say first. */
const examples = () => (new Date().getHours() >= 20 || new Date().getHours() < 4 ? ["Empty my head", ...EXAMPLES] : EXAMPLES);

const jv = { state: null, gone: false, busy: false, stop: null, ear: null, patient: false };
const jarvisApi = (path) => appApi("jarvis", `api/${path}`);
const jarvisPost = (path, body) => post(jarvisApi(path), body, "X-Jarvis");
/** A website it built is on this Mac, everything else is on the internet. */
const siteUrl = (url) => (/^sites\/[\w-]+\/$/.test(url) ? appApi("jarvis", url) : null);
const wide = matchMedia("(min-width: 1040px)");

/** What a tap on the sphere does right now. */
function button(icon, label) {
  $("coreMic").innerHTML = icon ? svg(icon) : "";
  $("core").setAttribute("aria-label", label);
}

$("askSend").innerHTML = svg("send");
$("talkClose").innerHTML = svg("close");

// ---- What Jarvis knows and did ----

async function loadJarvis() {
  if (!jarvisApi("")) return;
  try { jv.state = await (await fetch(jarvisApi("state"))).json(); jv.gone = false; }
  catch { jv.state = null; jv.gone = true; }
  if (!jv.busy && !jv.ear) rest(); // with what it can do now
  const s = jv.state;
  $("thoughtsBlock").hidden = !s?.thoughts.length;
  $("didBlock").hidden = !s || (!s.did.length && !s.paused);
  if (!s) return;
  // A thought that's open to read stays as it is.
  if (!$("thoughts").querySelector("details[open]")) $("thoughts").replaceChildren(...s.thoughts.map(thoughtRow));
  const ready = s.thoughts.filter((t) => t.ready).length;
  $("thoughtsCount").textContent = ready ? `${ready} ready to look at` : "";
  $("thoughtsMore").hidden = !s.more;
  $("thoughtsMore").textContent = `Show ${s.more} more`;
  $("signIn").hidden = !(s.signedOut && s.thoughts.some((t) => t.look && !t.found));
  $("did").replaceChildren(...s.did.map(didRow));
  $("pause").textContent = s.paused ? "Start Jarvis again" : "Pause Jarvis";
}

function thoughtRow(t) {
  const act = (label, path, done, main) => el("button", { type: "button", className: "btn small" + (main ? " primary" : ""), onclick: async (e) => {
    const li = e.target.closest("li");
    try {
      const r = await jarvisPost(path, {});
      li.querySelector("details").open = false;
      li.classList.add("leaving");
      toast(done, r?.undo ? () => jarvisPost(`undo/${r.undo}`, {}) : null);
      loadHome();
    } catch (err) { toast(err.message); }
  } }, label);
  const site = t.url && siteUrl(t.url);
  const bulb = el("span", { className: "bulb", ariaHidden: "true" });
  bulb.innerHTML = svg("bulb");
  const found = el("div", { className: "found" });
  if (t.found) found.append(...rich(t.found));
  else found.append(el("p", { className: "muted" }, t.looking ? "Jarvis is looking this up right now." : t.note || "Saved. Nothing looked up yet."));
  if (t.sources?.length) found.append(sourceList(t.sources));
  if (t.related?.length) found.append(el("p", { className: "muted" }, `You wrote earlier: ${t.related.map((r) => r.text).join(" ")}`));
  found.append(el("div", { className: "actions" },
    site ? el("a", { className: "btn small primary", href: site, target: "_blank", rel: "noopener" }, "Open it") : null,
    act("Done with it", `thoughts/${t.id}/done`, "Done with that thought.", !site),
    t.found || t.looking ? null : act("Look it up", `thoughts/${t.id}/look`, "Jarvis is looking it up."),
    act("Tomorrow", `thoughts/${t.id}/later`, "It comes back tomorrow.")));
  const state = el("span", { className: "state" }, t.ready ? "Ready" : t.looking ? "Looking" : "");
  const li = el("li", { className: "thought" + (t.ready ? " ready" : "") }, el("details", {},
    el("summary", {}, bulb,
      el("span", { className: "t-main" }, el("span", { className: "t-title" }, t.title), t.sub ? el("span", { className: "t-sub" }, t.sub) : null),
      state),
    found));
  // Once it's been opened it isn't new anymore.
  if (t.ready) {
    li.firstChild.addEventListener("toggle", () => {
      li.classList.remove("ready");
      state.textContent = "";
      $("thoughtsCount").textContent = "";
      jarvisPost(`thoughts/${t.id}/seen`, {}).catch(() => {});
    }, { once: true });
  }
  return li;
}
$("thoughtsMore").onclick = () => ask("Show my thoughts");

function didRow(d) {
  const undo = d.undo ? el("button", { type: "button", className: "link", onclick: async () => {
    try { await jarvisPost(`undo/${d.undo}`, {}); toast("Undone."); } catch (e) { toast(e.message); }
    loadHome();
  } }, "Undo") : null;
  if (undo) undo.setAttribute("aria-label", `Undo: ${d.title}`);
  return el("li", { className: d.undone ? "undone" : "" },
    el("span", { className: "t-main" }, el("span", { className: "t-title" }, d.title), el("span", { className: "t-sub" }, d.sub)), undo);
}

$("pause").onclick = async () => {
  try { await jarvisPost("pause", { paused: !jv.state?.paused }); } catch (e) { toast(e.message); }
  loadJarvis();
};

// ---- The line under the sphere ----

let example = 0;
/** Back to waiting, with one thing you could say at a time. */
function lostJarvis() {
  jv.gone = true;
  if (!jv.busy && !jv.ear) rest();
}

function rest() {
  const timer = !jv.gone && !jv.state?.paused && typeof studyTimer === "function" && studyTimer();
  const [say, eg, label] = timer ? [timer.left, timer.title, "Talk to Jarvis"] : jv.gone ? ["Jarvis isn't answering", "Tap to try again", "Try again"]
    : jv.state?.paused ? ["Paused", "", "Start Jarvis again"]
    : ["Tap and talk", `“${examples()[example % examples().length]}”`, "Talk to Jarvis"];
  core.mode(jv.gone || jv.state?.paused ? "paused" : "idle");
  $("coreSay").textContent = say;
  $("coreEg").textContent = eg;
  button("mic", label);
}
setInterval(() => {
  if (document.hidden || jv.busy || jv.ear || document.body.classList.contains("in-talk") || studyTimer()) return;
  $("coreEg").style.opacity = 0;
  setTimeout(() => { example++; if (!jv.busy && !jv.ear) rest(); $("coreEg").style.opacity = ""; }, 350);
}, 6000);

// ---- Opening and closing the conversation ----

function openTalk() {
  if (document.body.classList.contains("in-talk")) return;
  document.body.classList.add("in-talk");
  $("home").classList.add("talking");
  $("home").scrollTop = 0;
  $("talk").hidden = false;
  $("talkClose").hidden = false;
  if (!$("talk").children.length) drawStarters();
  matchTop();
}

function closeTalk() {
  if (jv.ear) jv.ear.cancel();
  $("askText").blur();
  document.body.classList.remove("in-talk");
  $("home").classList.remove("talking");
  $("talk").hidden = true;
  $("talkClose").hidden = true;
  if (!jv.busy) rest();
  loadHome();
}

function drawStarters() {
  const box = el("div", { className: "starters" });
  for (const text of examples().slice(0, 3)) box.append(el("button", { type: "button", onclick: () => ask(text) }, `“${text}”`));
  $("talk").replaceChildren(box);
}

$("talkClose").onclick = closeTalk;
document.addEventListener("keydown", (e) => { if (e.key === "Escape" && document.body.classList.contains("in-talk")) closeTalk(); });
// The keyboard on a phone covers the bottom of the page: lift the writing row above it.
// Only while I write here. The calendar and the other apps look after their own fields.
if (window.visualViewport) {
  const lift = () => {
    // innerHeight shrinks together with the keyboard on an iPhone, the page's own height doesn't.
    const kb = document.activeElement === field ? Math.round(document.documentElement.clientHeight - visualViewport.height) : 0;
    const up = kb > 80;
    document.documentElement.style.setProperty("--kb", `${up ? kb : 0}px`);
    document.body.classList.toggle("typing", up);
    // The iPhone also pushes the whole page up to show the field. The page made room by itself, so back down it goes.
    if (up && visualViewport.offsetTop > 0) scrollTo(0, 0);
  };
  visualViewport.addEventListener("resize", lift);
  visualViewport.addEventListener("scroll", lift);
}

// ---- Writing ----

const field = $("askText");
field.addEventListener("input", () => ($("askSend").disabled = !field.value.trim() || jv.busy));
field.addEventListener("focus", () => { if (!wide.matches) openTalk(); });
field.addEventListener("keydown", (e) => {
  if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); $("ask").requestSubmit(); }
});
$("ask").addEventListener("submit", (e) => {
  e.preventDefault();
  const text = field.value.trim();
  if (!text || jv.busy) return;
  field.value = "";
  $("askSend").disabled = true;
  if (document.body.classList.contains("typing")) field.blur(); // the answer gets the room of the keyboard
  ask(text);
});

// ---- Talking ----

$("core").onclick = () => {
  if (jv.ear) return jv.ear.finish();
  if (jv.busy) return jv.stop?.();
  if (jv.gone) return start(true);
  if (jv.state?.paused) return $("pause").click();
  listen();
};

/** Records until you've been quiet for a moment, or until you tap again. */
async function listen() {
  openTalk();
  $("talk").querySelector(".starters")?.remove();
  const Ctx = window.AudioContext || window.webkitAudioContext;
  const ctx = new Ctx(); // made in the tap itself, or the iPhone keeps it silent
  let stream;
  try {
    stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
    await ctx.resume();
    await ctx.audioWorklet.addModule("ear.js");
  } catch {
    stream?.getTracks().forEach((t) => t.stop());
    ctx.close();
    answerBox().append(el("p", {}, "I can't use the microphone. Allow it for this page, or write to me instead."));
    rest();
    return;
  }
  const source = ctx.createMediaStreamSource(stream);
  const meter = ctx.createAnalyser();
  meter.fftSize = 256;
  meter.smoothingTimeConstant = .7;
  const tap = new AudioWorkletNode(ctx, "ear");
  const pieces = [];
  tap.port.onmessage = (e) => pieces.push(e.data);
  source.connect(meter);
  source.connect(tap);

  core.mode("listen");
  // Emptying my head: I stop to think in between, so a short silence isn't the end.
  const [quiet, nothing, most] = jv.patient ? [6000, 20000, 180000] : [1500, 8000, 90000];
  $("coreSay").textContent = jv.patient ? "Take your time" : "I'm listening";
  button("stop", "I'm done talking");

  const wave = new Float32Array(meter.fftSize), bins = new Uint8Array(meter.frequencyBinCount);
  const start = performance.now();
  let floor = .03, heard = 0, lastLoud = 0, over = false;
  const timer = setInterval(() => {
    meter.getFloatTimeDomainData(wave);
    meter.getByteFrequencyData(bins);
    const loud = Math.sqrt(wave.reduce((s, v) => s + v * v, 0) / wave.length);
    const at = performance.now();
    // How loud the room is: the quietest moment so far. People start talking right away, so it can't be measured first.
    floor = Math.max(.004, Math.min(.03, floor * 1.002, loud));
    if (loud > Math.max(floor * 2.4, .011)) { heard += 40; lastLoud = at; }
    core.hear(Math.min(1, loud * 7), bins);
    if (heard > 200 && at - lastLoud > quiet) finish();
    else if (heard <= 200 && at - start > nothing) { cancel(); answerBox().append(el("p", {}, "I didn't hear anything. Tap and try again.")); }
    else if (at - start > most) finish();
  }, 40);

  function close() {
    over = true;
    clearInterval(timer);
    stream.getTracks().forEach((t) => t.stop());
    const rate = ctx.sampleRate;
    ctx.close();
    jv.ear = null;
    return rate;
  }
  function cancel() { if (!over) { close(); rest(); } }
  async function finish() {
    if (over) return;
    const rate = close();
    jv.busy = true;
    core.mode("think");
    $("coreSay").textContent = "Writing it down";
    button("", "Writing down what you said");
    let text = "";
    try {
      const res = await fetch(jarvisApi("hear"), { method: "POST", headers: { "Content-Type": "audio/wav", "X-Jarvis": "1" }, body: wav(pieces, rate) });
      const r = await res.json();
      if (!res.ok) throw new Error(r.problem);
      text = r.text;
    } catch (e) {
      jv.busy = false;
      answerBox().append(el("p", {}, e.message && !/fetch|JSON|load/i.test(e.message) ? e.message : "I couldn't reach your Mac. Is it on?"));
      rest();
      return;
    }
    jv.busy = false;
    if (text) ask(text);
    else { answerBox().append(el("p", {}, "I didn't catch that. Tap and try again.")); rest(); }
  }
  jv.ear = { finish, cancel };
}

/** The pieces as one 16 kHz sound file, which is what the speech model wants. */
function wav(pieces, rate) {
  const all = new Float32Array(pieces.reduce((n, p) => n + p.length, 0));
  let at = 0;
  for (const p of pieces) { all.set(p, at); at += p.length; }
  const step = rate / 16000, n = Math.floor(all.length / step);
  const out = new DataView(new ArrayBuffer(44 + n * 2));
  const str = (o, s) => [...s].forEach((c, i) => out.setUint8(o + i, c.charCodeAt(0)));
  str(0, "RIFF"); out.setUint32(4, 36 + n * 2, true); str(8, "WAVEfmt ");
  out.setUint32(16, 16, true); out.setUint16(20, 1, true); out.setUint16(22, 1, true);
  out.setUint32(24, 16000, true); out.setUint32(28, 32000, true); out.setUint16(32, 2, true); out.setUint16(34, 16, true);
  str(36, "data"); out.setUint32(40, n * 2, true);
  for (let i = 0; i < n; i++) {
    const a = Math.floor(i * step), b = Math.max(a + 1, Math.floor((i + 1) * step));
    let sum = 0;
    for (let k = a; k < b; k++) sum += all[k];
    out.setInt16(44 + i * 2, Math.max(-1, Math.min(1, sum / (b - a))) * 32767, true);
  }
  return new Blob([out], { type: "audio/wav" });
}

// ---- Asking, and the answer as it comes ----

function answerBox() {
  $("talk").querySelector(".starters")?.remove();
  const box = el("div", { className: "from-jarvis" });
  $("talk").append(box);
  scrollDown();
  return box;
}
function scrollDown() {
  const talk = $("talk"), mine = [...talk.querySelectorAll(".from-me")].at(-1);
  // To the end, but never past what I said last: a long answer is read from the top.
  talk.scrollTop = mine ? talk.scrollTop + mine.getBoundingClientRect().top - talk.getBoundingClientRect().top - 24 : talk.scrollHeight;
}

async function ask(text) {
  if (jv.busy) return;
  if (!jarvisApi("")) { openTalk(); answerBox().append(el("p", {}, "Jarvis isn't set up on this Mac yet.")); return; }
  openTalk();
  $("talk").querySelectorAll(".starters, .choices").forEach((e) => e.remove()); // an answered question needs no buttons
  $("talk").append(el("p", { className: "from-me" }, text));
  const box = answerBox();
  const doing = el("p", { className: "doing" }, "Thinking");
  box.append(doing);
  jv.busy = true;
  jv.patient = false;
  core.mode("think");
  $("coreSay").textContent = "Thinking";
  button("stop", "Stop");
  const abort = new AbortController();
  // Something that's being looked up is told to stop and says so itself. Everything else just ends here.
  jv.stop = async () => {
    jv.stop = null;
    const r = await jarvisPost("stop", {}).catch(() => null);
    if (r?.stopped) setTimeout(() => abort.abort(), 4000);
    else abort.abort();
  };
  let answer = "", words = null, did = false;
  const show = (line) => {
    if (line.doing) { doing.textContent = line.doing; $("coreSay").textContent = line.doing; }
    if (line.clear) { words?.remove(); words = null; }
    if (line.text) {
      // What it says after a card goes below that card.
      if (!words) { answer = ""; words = el("div", { className: "words" }); doing.before(words); }
      answer += line.text;
      words.replaceChildren(...rich(answer));
    }
    if (line.card) { doing.before(card(line.card)); words = null; did ||= !!line.card.undo || line.card.kind === "sorted"; }
    if (line.patient) jv.patient = true;
    if (line.problem) { doing.before(el("p", {}, ...inline(line.problem))); words = null; }
    scrollDown();
  };
  try {
    const res = await fetch(jarvisApi("say"), { method: "POST", signal: abort.signal, headers: { "Content-Type": "application/json", "X-Jarvis": "1" }, body: JSON.stringify({ text }) });
    if (!res.ok || !res.body) throw new Error((await res.json().catch(() => ({}))).problem || "Jarvis isn't answering. It starts by itself, so try again in a minute.");
    const read = res.body.pipeThrough(new TextDecoderStream()).getReader();
    let half = "";
    for (;;) {
      const { value, done } = await read.read();
      if (done) break;
      const lines = (half + value).split("\n");
      half = lines.pop();
      for (const l of lines) if (l.trim()) show(JSON.parse(l)); // an empty one only says it's still there
    }
  } catch (e) {
    if (e.name === "AbortError") show({ problem: "Stopped." });
    else show({ problem: e.message && !/fetch|network|load/i.test(e.message) ? e.message : "I couldn't reach your Mac. Is it on?" });
  }
  doing.remove();
  jv.busy = false;
  jv.stop = null;
  $("askSend").disabled = !field.value.trim();
  if (did) core.pulse();
  if (!jv.ear) rest();
  loadHome();
  scrollDown();
}

// ---- Cards: what it did, and what it found ----

const MARKS = { event: "calendar", moved: "calendar", removed: "calendar", reminder: "bell", thought: "bulb", note: "note", site: "site", mark: "app" };

function card(c) {
  if (c.kind === "agenda") {
    return el("ul", { className: "agenda" }, c.items.map((i) => i.day ? el("li", { className: "day" }, i.day)
      : el("li", { className: i.past ? "past" : i.when ? "" : "wide" },
        i.when ? el("time", {}, i.when) : null, el("span", {}, el("b", {}, i.title), i.sub ? el("small", {}, i.sub) : null))));
  }
  if (c.kind === "sorted") return el("div", { className: "sorted" }, c.items.map((i, n) => { const row = card(i); row.style.setProperty("--i", n); return row; }));
  if (c.kind === "site") return siteCard(c);
  if (c.kind === "sources") return sourceList(c.items);
  if (c.kind === "choices") {
    return el("div", { className: "choices" }, c.items.map((i, n) => el("button", { type: "button", className: "pill" + (n === 0 && c.confirm ? " main" : ""), onclick: () => ask(i) }, i)));
  }
  const mark = el("span", { className: "mark", ariaHidden: "true" });
  mark.innerHTML = svg(MARKS[c.kind] || "app");
  const box = el("div", { className: "card" }, mark, el("span", { className: "what" }, el("b", {}, c.title), c.sub ? el("small", {}, c.sub) : null));
  if (c.undo) box.append(undoPill(c, () => box.classList.add("undone")));
  return box;
}

function undoPill(c, after) {
  return el("button", { type: "button", className: "pill", ariaLabel: `Undo: ${c.title}`, onclick: async (e) => {
    const b = e.currentTarget;
    b.disabled = true;
    try { await jarvisPost(`undo/${c.undo}`, {}); after(); b.remove(); loadHome(); }
    catch (err) { b.disabled = false; toast(err.message); }
  } }, "Undo");
}

/** A website it built: the page itself, small, as it looks on a computer and on a phone. */
function siteCard(c) {
  const url = siteUrl(c.url);
  if (!url) return el("p", {}, c.title);
  // It can't reach anything here: no clicks, and shut in its own sandbox.
  const page = (name) => el("iframe", { className: name, src: url, title: "", tabIndex: -1, ariaHidden: "true", sandbox: "allow-scripts" });
  const look = el("a", { className: "site-look", href: url, target: "_blank", rel: "noopener", ariaLabel: `Open ${c.title}` }, page("wide"), page("phone"));
  const box = el("div", { className: "site-card" }, look,
    el("div", { className: "card" }, el("span", { className: "what" }, el("b", {}, c.title), c.sub ? el("small", {}, c.sub) : null),
      c.undo ? undoPill(c, () => look.querySelectorAll("iframe").forEach((f) => (f.src = url))) : null,
      el("a", { className: "pill main", href: url, target: "_blank", rel: "noopener" }, "Open")));
  new ResizeObserver(() => look.style.setProperty("--w", look.clientWidth)).observe(look);
  return box;
}

function sourceList(items) {
  const p = el("p", { className: "muted sources" }, "From ");
  items.forEach((s, i) => p.append(i ? (i === items.length - 1 ? " and " : ", ") : "", link(s.url, s.title || hostOf(s.url))));
  p.append(".");
  return p;
}

const hostOf = (url) => { try { return new URL(url).hostname.replace(/^www\./, ""); } catch { return url; } };
function link(url, text) {
  return /^https?:\/\//i.test(url) ? el("a", { href: url, target: "_blank", rel: "noopener noreferrer" }, text) : document.createTextNode(text);
}

/** The little bit of Markdown the answers use, built as real elements so nothing in an answer can run. */
function rich(text) {
  const out = [];
  const lines = text.replace(/\r/g, "").split("\n");
  for (let i = 0; i < lines.length; i++) {
    const l = lines[i];
    if (!l.trim()) continue;
    if (/^\s*#{1,6}\s/.test(l)) { out.push(el("h3", {}, inline(l.replace(/^\s*#+\s*/, "")))); continue; }
    if (/^\s*\|/.test(l)) {
      const rows = [];
      while (i < lines.length && /^\s*\|/.test(lines[i])) { rows.push(lines[i].trim().replace(/^\||\|$/g, "").split("|").map((c) => c.trim())); i++; }
      i--;
      const body = rows.filter((r) => !r.every((c) => /^:?-*:?$/.test(c)));
      const table = el("table", {}, body.map((r, n) => el("tr", {}, r.map((c) => el(n === 0 && body.length < rows.length ? "th" : "td", {}, inline(c))))));
      out.push(el("div", { className: "scroll" }, table));
      continue;
    }
    const item = /^\s*([-*•]|\d+[.)])\s+/;
    if (item.test(l)) {
      const list = el(/^\s*\d/.test(l) ? "ol" : "ul");
      while (i < lines.length && item.test(lines[i])) { list.append(el("li", {}, inline(lines[i].replace(item, "")))); i++; }
      i--;
      out.push(list);
      continue;
    }
    const para = [l];
    while (i + 1 < lines.length && lines[i + 1].trim() && !/^\s*(#{1,6}\s|\||[-*•]\s|\d+[.)]\s)/.test(lines[i + 1])) para.push(lines[++i]);
    out.push(el("p", {}, inline(para.join(" "))));
  }
  return out;
}

function inline(text) {
  const out = [];
  let at = 0;
  for (const m of text.matchAll(/\*\*(.+?)\*\*|\[([^\]]+)\]\((\S+?)\)|(https?:\/\/[^\s<>()]+[^\s<>().,;:!?])/g)) {
    if (m.index > at) out.push(text.slice(at, m.index));
    out.push(m[1] ? el("strong", {}, m[1]) : m[2] ? link(m[3], m[2]) : link(m[4], hostOf(m[4])));
    at = m.index + m[0].length;
  }
  if (at < text.length) out.push(text.slice(at));
  return out;
}

rest();
