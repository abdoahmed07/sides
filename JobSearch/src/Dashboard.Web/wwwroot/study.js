"use strict";

// Studying: today's blocks, a timer on the ring around the sphere, and questions from my slides.
// The Jarvis app makes the plan. This shows it, and tells Jarvis how each block went.

const st = { state: null, on: null, rung: null, plan: null, sound: null, which: false, sending: "" };
const studyPost = (path) => jarvisPost(`study/${path}`, {});

async function loadStudy() {
  if (!jarvisApi("")) return;
  try {
    const res = await fetch(jarvisApi("study"));
    st.state = res.ok ? await res.json() : null;
    // When the block ends, so what's drawn later from the same answer still shows the right time.
    for (const b of st.state?.today ?? []) if (b.state === "on") b.to = Date.now() + b.left * 1000;
  } catch { st.state = null; }
  drawStudy();
}

// ---- The timer ----

/** What the sphere says while a block is on, or null. */
function studyTimer() {
  if (!st.on) return null;
  const s = Math.round((st.on.to - Date.now()) / 1000);
  return { left: s > 0 ? `${Math.floor(s / 60)}:${pad(s % 60)}` : "Time's up", title: st.on.title };
}

function setTimer(b) {
  if (!b && !st.on) return;
  st.on = b ? { id: b.id, title: b.title, isShort: b.isShort, to: b.to, from: b.to - (b.isShort ? 10 : b.minutes) * 60000 } : null;
  core.timer(st.on);
  $("stage").classList.toggle("timing", !!st.on);
  if (!st.on) { st.rung = null; document.title = "Dashboard"; }
  if (!jv.busy && !jv.ear) rest();
}

setInterval(() => {
  if (!st.on) return;
  const t = studyTimer(), out = Date.now() >= st.on.to;
  document.title = `${t.left} ${t.title}`;
  if (!jv.busy && !jv.ear) rest();
  const clock = $("study").querySelector(".ticking");
  if (clock) clock.textContent = t.left;
  if (out && st.rung !== st.on.to) {
    st.rung = st.on.to;
    if (Date.now() - st.on.to < 60000) { core.pulse(); chime(); }
    drawStudy();
  }
}, 1000);

/** Two soft notes when the time is up. The sound has to be woken by a tap, so Start does that. */
function chime() {
  const c = st.sound;
  if (!c || c.state !== "running") return;
  [660, 880].forEach((hz, i) => {
    const o = c.createOscillator(), g = c.createGain(), at = c.currentTime + i * .28;
    o.frequency.value = hz;
    g.gain.setValueAtTime(0, at);
    g.gain.linearRampToValueAtTime(.16, at + .02);
    g.gain.exponentialRampToValueAtTime(.0001, at + 1.1);
    o.connect(g).connect(c.destination);
    o.start(at);
    o.stop(at + 1.2);
  });
}

// ---- The card ----

function drawStudy() {
  const s = st.state;
  const show = s && (s.setUp ? s.exams.length > 0 : !!s.exam);
  $("studyBlock").hidden = !show;
  const on = show && s.setUp ? s.today.find((b) => b.state === "on") : null;
  if (!on || !st.on || st.on.id !== on.id || !!st.on.isShort !== !!on.isShort || Math.abs(st.on.to - on.to) > 3000) setTimer(on);
  if (!show) return;
  const days = (e) => (e.days <= 0 ? `${e.key ?? e.name} is today` : `${plural(e.days, "day", "days")} to ${e.key ?? e.name}`);
  $("studyLeft").textContent = s.setUp ? s.exams.slice(0, 2).map(days).join(", ") : days(s.exam);
  if (!s.setUp) {
    $("study").replaceChildren(
      el("p", { className: "study-hi" }, "Want a plan for it? I ask a few questions, and then you only do what it says each day."),
      el("div", { className: "actions" }, el("button", { type: "button", className: "btn primary", onclick: () => ask("Make a study plan") }, "Make my plan")));
    return;
  }
  const first = s.today.find((b) => b.state === "planned" && !b.late);
  $("study").replaceChildren(...[
    runway(s),
    s.noCalendar ? el("p", { className: "problem" }, "I couldn't read your calendar, so this may be in the way of something.") : null,
    s.open ? openRow(s.open) : null,
    s.today.length ? el("ul", { className: "tasks" }, s.today.map((b) => blockRow(b, b === first && !on))) : null,
    s.today.every((b) => ["done", "half", "missed"].includes(b.state)) && s.next
      ? el("p", { className: "muted study-next" }, `${s.today.some((b) => b.state === "done") ? "Done for today. " : s.today.length ? "" : "Nothing today. "}Next is ${s.next.title}, ${s.next.at}.`) : null,
    fileList(s),
    actions(s),
    st.plan ? wholePlan() : null,
  ].filter(Boolean));
}

/** A bar for each day up to the exam: filled is what I did, hollow is what's planned. */
function runway(s) {
  const most = Math.max(60, ...s.days.map((d) => d.did + d.plan));
  const hours = (n) => (n >= 60 ? `${Math.round(n / 6) / 10} hours` : `${n} minutes`);
  const did = s.days.reduce((n, d) => n + d.did, 0), plan = s.days.reduce((n, d) => n + d.plan, 0);
  const box = el("div", { className: "runway", role: "img", ariaLabel: `Studied ${hours(did)}. ${hours(plan)} planned until the exam.` });
  if (!st.drawn) box.classList.add("fresh"); // the bars only grow the first time
  st.drawn = true;
  s.days.forEach((d, i) => {
    const bar = el("i", { className: [d.today ? "today" : "", d.exam ? "exam" : "", d.did || d.plan ? "" : "free"].filter(Boolean).join(" ") });
    bar.style.setProperty("--i", i);
    if (d.did) bar.append(Object.assign(el("b"), { style: `height:${(d.did / most) * 100}%` }));
    if (d.plan) bar.append(Object.assign(el("u"), { style: `height:${(d.plan / most) * 100}%` }));
    box.append(bar);
  });
  return el("div", { className: "runway-box" }, box,
    el("p", { className: "runway-text" }, el("span", {}, did ? `${hours(did)} done` : "Nothing done yet"), el("span", {}, plan ? `${hours(plan)} to go` : "")));
}

function blockRow(b, first) {
  const answer = (label, what, main) => el("button", { type: "button", className: "btn small" + (main ? " primary" : ""), onclick: () => tell(b, what) }, label);
  const over = b.state === "on" && Date.now() >= b.to;
  const answered = ["done", "half", "missed"].includes(b.state);
  const tick = el("button", { type: "button", className: "tick" + (b.state === "done" ? " on" : b.state === "half" ? " half" : ""), ariaLabel: answered ? `Not answered yet: ${b.title}` : `Done: ${b.title}`, onclick: () => tell(b, answered ? "plan" : "done") }, "✓");
  const sub = b.state === "on" ? (over ? "How did it go?" : b.first)
    : b.state === "half" ? "Half done" : b.state === "missed" ? "Moved" : b.late ? "How did it go?" : first ? b.first : `${b.minutes} minutes`;
  const buttons = b.state === "on"
    ? over ? [answer(b.isShort ? "Keep going" : "Done", b.isShort ? "start" : "done", true), answer(b.isShort ? "Stop here" : "Half of it", "half")]
      : [answer("Done", "done", true), answer("Half of it", "half"), answer("Not now", "plan")]
    : b.late ? [answer("Done", "done", true), answer("Half of it", "half"), answer("Didn't start", "missed")]
    : first ? [answer("Start", "start", true), el("button", { type: "button", className: "btn small", onclick: () => ask("I can't start") }, "I can't start")] : [];
  return el("li", { className: "task block-row" + (answered ? " answered" : "") + (first || b.state === "on" ? " now" : "") }, tick,
    el("div", { className: "t-main" },
      el("span", { className: "t-title" }, b.title, st.state.exams.length > 1 ? el("span", { className: "muted" }, ` ${b.exam}`) : null),
      el("span", { className: "t-sub" }, sub)),
    b.state === "on" ? el("span", { className: "t-when soon ticking" }, over ? "Time's up" : studyTimer()?.left ?? "") : el("span", { className: "t-when" }, b.time),
    buttons.length ? el("div", { className: "actions" }, buttons) : null);
}

async function tell(b, what) {
  if (what === "start") {
    const Ctx = window.AudioContext || window.webkitAudioContext;
    st.sound ??= Ctx ? new Ctx() : null;
    st.sound?.resume().catch(() => {});
  }
  try {
    const r = await studyPost(`${b.id}/${what}`);
    if (what === "done") core.pulse();
    const undo = what === "done" || what === "half" ? () => studyPost(`${b.id}/plan`) : null;
    if (undo || r?.said) toast([what === "done" ? "Well done." : "", r?.said].filter(Boolean).join(" "), undo);
  } catch (e) { toast(e.message); }
  loadStudy();
}

function openRow(open) {
  const all = async (what) => {
    try { for (const id of open.ids) await studyPost(`${id}/${what}`); } catch (e) { toast(e.message); }
    loadStudy();
  };
  return el("div", { className: "study-open" },
    el("span", {}, `${open.day}: did you do ${open.ids.length === 1 ? "your block" : `your ${open.ids.length} blocks`}?`),
    el("button", { type: "button", className: "btn small", onclick: () => all("done") }, "Yes"),
    el("button", { type: "button", className: "btn small", onclick: () => all("missed") }, "No"));
}

// ---- Slides and questions ----

function fileList(s) {
  const files = s.exams.flatMap((e) => e.files);
  if (!files.length && !st.sending) return null;
  const rows = files.map((f) => {
    const state = f.problem || (f.state === "waiting" ? (f.total ? `Making questions, ${Math.round((f.done / f.total) * 100)}%` : "Making questions soon") : f.questions ? plural(f.questions, "question", "questions") : "No questions in this one");
    // Two taps, because the questions go with it.
    const remove = el("button", { type: "button", className: "skip", ariaLabel: `Remove ${f.name}`, onclick: async () => {
      if (!remove.classList.contains("sure")) { remove.classList.add("sure"); remove.textContent = "Remove?"; setTimeout(() => { remove.classList.remove("sure"); remove.textContent = "✕"; }, 4000); return; }
      try { await studyPost(`files/${f.id}/remove`); } catch (e) { toast(e.message); }
      loadStudy();
    } }, "✕");
    return el("li", {}, el("span", { className: "t-title" }, f.name), el("span", { className: "t-sub" + (f.problem ? " bad" : "") }, state), remove);
  });
  if (st.sending) rows.push(el("li", {}, el("span", { className: "t-title" }, st.sending), el("span", { className: "t-sub" }, "Sending it to your Mac")));
  return el("ul", { className: "study-files" }, rows);
}

function actions(s) {
  const pick = (e) => { $("studyFile").dataset.exam = e.key; $("studyFile").click(); };
  const add = el("button", { type: "button", className: "btn small", onclick: () => { if (s.exams.length === 1) return pick(s.exams[0]); st.which = !st.which; drawStudy(); } }, "Add slides");
  return el("div", {},
    el("div", { className: "actions" },
      s.due ? el("button", { type: "button", className: "btn small" + (s.today.some((b) => ["planned", "on"].includes(b.state)) ? "" : " primary"), onclick: () => ask("Ask me questions") }, `Ask me questions (${s.due})`) : null,
      add,
      el("button", { type: "button", className: "btn small", ariaExpanded: String(!!st.plan), onclick: togglePlan }, st.plan ? "Hide the plan" : "The whole plan")),
    st.which ? el("div", { className: "actions" }, el("span", { className: "muted" }, "For which exam?"), s.exams.map((e) => el("button", { type: "button", className: "btn small", onclick: () => pick(e) }, e.key))) : null,
    s.exams.some((e) => e.files.length) ? null : el("p", { className: "muted study-tip" }, "Add your slides and I make questions from them. They stay on your Mac."));
}

$("studyFile").onchange = async (e) => {
  const files = [...e.target.files], exam = e.target.dataset.exam;
  e.target.value = "";
  st.which = false;
  await sendSlides(files, exam);
};

async function sendSlides(files, exam) {
  for (const f of files) {
    st.sending = f.name;
    drawStudy();
    try {
      const res = await fetch(jarvisApi(`study/files/${encodeURIComponent(exam)}?name=${encodeURIComponent(f.name)}`), { method: "POST", headers: { "Content-Type": "application/octet-stream", "X-Jarvis": "1" }, body: f });
      if (!res.ok) throw new Error((await res.json().catch(() => ({}))).problem || `${f.name} didn't get through. Is it over 80 MB?`);
    } catch (err) { toast(/fetch|network|load/i.test(err.message) ? "I couldn't reach your Mac. Is it on?" : err.message); }
    st.sending = "";
  }
  loadStudy();
}

// On a computer the slides can be dropped on the card.
$("studyBlock").addEventListener("dragover", (e) => { if (st.state?.setUp) { e.preventDefault(); $("studyBlock").classList.add("drop"); } });
$("studyBlock").addEventListener("dragleave", (e) => { if (!$("studyBlock").contains(e.relatedTarget)) $("studyBlock").classList.remove("drop"); });
$("studyBlock").addEventListener("drop", (e) => {
  if (!st.state?.setUp) return;
  e.preventDefault();
  $("studyBlock").classList.remove("drop");
  sendSlides([...e.dataTransfer.files], st.state.exams[0].key);
});

// ---- The whole plan ----

async function togglePlan() {
  if (st.plan) st.plan = null;
  else {
    try { st.plan = await (await fetch(jarvisApi("study/plan"))).json(); }
    catch { toast("I couldn't reach your Mac. Is it on?"); return; }
  }
  drawStudy();
}

function wholePlan() {
  return el("div", { className: "study-plan" },
    st.plan.length ? el("ul", { className: "agenda" }, st.plan.flatMap((d) => [
      el("li", { className: "day" }, d.day),
      ...d.blocks.map((b) => el("li", {}, el("time", {}, b.time), el("span", {}, el("b", {}, b.title), el("small", {}, `${st.state.exams.length > 1 ? `${b.exam}, ` : ""}${b.minutes} minutes`)))),
    ])) : el("p", { className: "muted" }, "Nothing after today."),
    el("p", { className: "muted study-tip" }, "It's worked out again every day, from your calendar and what you got done. ",
      el("button", { type: "button", className: "link", onclick: () => ask("Change how I study") }, "Change how I study")));
}
