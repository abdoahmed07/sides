// The Autopilot tab: applies through the companies' own forms, once a day, after I've pressed Start.

const pilot = { data: null, later: new Set(), open: new Set(["Look at these"]) };

const jobs = (n) => `${n} ${n === 1 ? "job" : "jobs"}`;
const el = (tag, cls = "", text = "") => Object.assign(document.createElement(tag), { className: cls, textContent: text });

async function loadPilot() {
  try {
    pilot.data = await api("api/autopilot");
    renderPilot();
  } catch (e) {
    message(e.message, true);
  }
}

function pilotStatus(text, problem = false) {
  $("#oStatus").textContent = text;
  $("#oStatus").classList.toggle("problem", problem);
}

function renderPilot() {
  const d = pilot.data;
  const ready = d.ready.length;
  const days = Math.ceil(ready / d.perDay);
  $("#oDot").className = `dot ${d.stopped ? "bad" : d.on ? "on" : ""}`;
  $("#oTitle").textContent = d.stopped ? "Stopped, have a look"
    : !d.on ? (ready ? `${jobs(ready)} ready to go` : "Autopilot is off")
    : d.doing?.startsWith("Applying") ? "Applying right now"
    : d.doneToday ? `Done for today, ${jobs(d.sentToday)} sent`
    : d.late ? `On, ${jobs(d.today)} left today` : `On, starts today at ${d.time}`;
  $("#oText").textContent = d.stopped || (!d.on
    ? ready ? `Press Start once. From then on it applies by itself every day at ${d.time}, at most ${d.perDay} a day, ${d.gap} minutes apart.${days > 1 ? ` These take ${days} days.` : ""}`
      : "It applies by itself every day when a job is ready. A job is ready when you've answered what its form asks."
    : d.doneToday || !d.late ? `${ready ? `${jobs(ready)} ${ready === 1 ? "is" : "are"} ready for the next run` : "Nothing is ready for the next run yet"}${d.doneToday ? `, tomorrow at ${d.time}` : ""}. Keep the Mac on.`
    : `${d.gap} minutes apart. Keep the Mac on.`);
  $("#oStart").hidden = d.on && !d.stopped;
  $("#oStart").textContent = d.stopped ? "Go on" : "Start";
  $("#oStart").disabled = !d.browser;
  $("#oStop").hidden = !d.on;
  $("#oShow").hidden = !ready || d.on;
  if (document.activeElement !== $("#oTime")) $("#oTime").value = d.time;
  $("#oTerms").hidden = d.on && !d.stopped;
  if (!d.browser) pilotStatus("There's no browser to fill in the forms with. Install Google Chrome.", true);
  else if (d.problem) pilotStatus(`${d.problem} It tries again by itself.`, true);
  else if (d.doing || d.unread) pilotStatus(d.doing ? `${d.doing}...` : `${jobs(d.unread)} left to look at.`);
  else if (!$("#oStatus").dataset.keep) pilotStatus("");
  const m = d.emails;
  $("#oEmails").replaceChildren(m.queued ? `Emails go by themselves too: ${m.queued} waiting, the next one ${goesAt(m.next)}. ` : m.auto ? "Emails to companies go by themselves too, when there's someone to write to. " : "Emails to companies wait for your Send. ",
    Object.assign(el("button", "link", "See them"), { type: "button", onclick: () => openTab("people") }));
  renderAsk();
  $("#oGroups").replaceChildren(...[
    pilotGroup("Look at these", d.look, "something was unclear, so check them"),
    pilotGroup("Ready", d.ready, "in the order they go"),
    pilotGroup("Sent", d.sent, "with a picture of what they got"),
    pilotGroup("Yours to decide", d.yours, "a senior job, or a form that wants something only you can do"),
    pilotGroup("Skipped", d.skipped),
    standardGroup(d.standard),
  ].filter(Boolean));
}

// One question at a time, from the job that's closest to ready.
function renderAsk() {
  const all = pilot.data.questions;
  const q = all.find((x) => !pilot.later.has(x.key)) || (pilot.later.clear(), all[0]);
  $("#oAsk").hidden = !q;
  if (!q) return;
  // Not while I'm writing an answer to this very question.
  if ($("#oAsk").dataset.key === q.key && $("#oAsk").contains(document.activeElement)) return;
  $("#oAsk").dataset.key = q.key;
  $("#oLeft").textContent = `${jobs(pilot.data.held)} ${pilot.data.held === 1 ? "waits" : "wait"} for an answer from you. You only give it once.`;
  $("#oQuestion").textContent = q.title;
  $("#oMore").textContent = q.text;
  $("#oMore").hidden = !q.text;
  $("#oWhy").textContent = !q.last ? "For " : q.last === 1 ? "Answer it and this job can go: " : `Answer it and ${jobs(q.last)} can go, like `;
  const link = Object.assign(el("a", "", `${q.headline}${q.employer ? `, ${q.employer}` : ""}`), { href: q.link, target: "_blank", rel: "noopener" });
  const more = q.jobs - q.last;
  $("#oWhy").append(link, !q.last ? (q.jobs > 1 ? ` and ${jobs(q.jobs - 1)} more` : "") : more ? `. ${more} more ${more === 1 ? "asks" : "ask"} the same.` : "");
  $("#oAnswer").replaceChildren(...answerFields(q));
}

function answerFields(q) {
  const save = (answer) => saveAnswer(q, answer);
  if (q.kind === "YesNo") return [["Yes", "yes"], ["No", "no"]].map(([text, a]) => { const b = button(text, () => save(a)); b.classList.add("big"); return b; });
  if (q.kind === "Choice") return q.options.map((o) => button(o, () => save(o)));
  const ok = button("Save", () => { const a = value(); if (a) save(a); }, true);
  let value;
  const out = [];
  if (q.kind === "Choices") {
    const boxes = q.options.map((o) => { const l = el("label", "check-all"); const c = Object.assign(document.createElement("input"), { type: "checkbox", value: o }); l.append(c, ` ${o}`); out.push(l); return c; });
    value = () => boxes.filter((b) => b.checked).map((b) => b.value).join("\n");
  } else {
    const box = q.kind === "Text" ? Object.assign(document.createElement("textarea"), { rows: q.long ? 6 : 3 }) : Object.assign(document.createElement("input"), { type: q.kind.toLowerCase() });
    box.setAttribute("aria-label", q.title);
    value = () => box.value.trim();
    out.push(box);
    if (q.kind === "Text" && q.title !== "What's your address?") {
      const write = button("Write it for me", async () => {
        write.disabled = true;
        write.textContent = "Writing, half a minute...";
        try {
          const r = await api("api/answers", { questions: [q.title, q.text].filter(Boolean).join("\n"), adId: q.adId });
          box.value = r.answers.map((a) => a.answer).join("\n\n");
          write.textContent = "Check that it's true, then save";
        } catch (e) { write.textContent = "Write it for me"; write.disabled = false; pilotStatus(e.message, true); }
      });
      out.push(write);
    }
  }
  out.push(ok);
  return out;
}

async function saveAnswer(q, answer) {
  try {
    document.activeElement?.blur();
    await api("api/autopilot/answer", { key: q.key, question: q.title, answer });
    showToast("Saved", async () => { await api("api/autopilot/answer", { key: q.key, question: q.title, answer: "" }); pilot.later.clear(); await loadPilot(); });
    await loadPilot();
  } catch (e) {
    pilotStatus(e.message, true);
  }
}

function pilotGroup(name, list, hint = "") {
  if (list.length === 0) return null;
  const box = el("details", "group");
  box.open = pilot.open.has(name);
  const sum = el("summary");
  sum.append(el("b", "", `${name} (${list.length})`), el("span", "q-hint", hint));
  box.append(sum);
  const fill = () => { if (box.open && box.children.length === 1) box.append(...list.map(pilotRow)); };
  box.addEventListener("toggle", () => { box.open ? pilot.open.add(name) : pilot.open.delete(name); fill(); });
  fill();
  return box;
}

function pilotRow(a) {
  const box = el("details", "person");
  const sum = el("summary");
  sum.append(el("b", "", a.employer || "Unknown company"), el("span", "what", [a.headline, a.municipality].filter(Boolean).join(" · ")));
  if (a.sent) sum.append(el("span", "q-hint", goesAt(a.at)));
  else if (a.deadline) sum.append(el("span", "q-hint", `closes ${new Date(a.deadline).toLocaleDateString("en-GB", { day: "numeric", month: "short" })}`));
  box.append(sum);
  box.addEventListener("toggle", () => {
    if (!box.open || box.children.length > 1) return;
    const more = el("div", "email");
    if (a.problem) more.append(el("p", a.status === "Yours" || a.status === "Waiting" ? "q-hint" : "q-hint problem", a.problem));
    for (const s of a.sent?.answers || []) { const p = el("p"); p.append(el("b", "", s.question), document.createElement("br"), s.answer); more.append(p); }
    if (a.sent?.letter) more.append(Object.assign(el("textarea"), { value: a.sent.letter, rows: 10, readOnly: true, ariaLabel: "The letter" }));
    if (a.sent?.cv) more.append(el("p", "q-hint", `CV: ${a.sent.cv}`));
    const actions = el("div", "actions");
    const open = (text, href, first) => actions.append(Object.assign(el("a", first ? "btn primary" : "btn", text), { href, target: "_blank", rel: "noopener" }));
    const set = (text, status, done, first) => actions.append(button(text, () => setPilot(a.id, status, done), first));
    if (a.status === "Yours" && a.canGo) set("Send it anyway", "Waiting", "It goes with the others", true);
    if (a.status === "Yours") open("Open the form", a.form, !a.canGo);
    for (const w of a.pictures) open(w === "form" ? "What they got" : "The page after", `api/autopilot/picture/${encodeURIComponent(a.id)}/${w}`);
    if (a.status === "Unsure") set("It went", "Sent", "Marked as sent", true);
    if (a.status === "Unsure" || a.status === "Failed") { set("Try again", "Waiting", "It's back among the ready ones"); open("Open the form", a.form); }
    if (a.status === "Waiting" || a.status === "Yours") set("Skip this one", "Skipped", "Skipped");
    if (a.status === "Skipped") set("Get it back", "Waiting", "It's back");
    if (a.link) open("Open the ad", a.link);
    more.append(actions);
    box.append(more);
  });
  return box;
}

// The questions that come back in many forms. I can change my mind here.
function standardGroup(list) {
  const box = el("details", "group");
  box.open = pilot.open.has("standard");
  const sum = el("summary");
  sum.append(el("b", "", "Your usual answers"), el("span", "q-hint", "used when a form asks the same thing in its own words"));
  box.append(sum);
  for (const t of list) {
    const row = el("label", "usual", t.question);
    const pick = document.createElement(t.kind === "Date" ? "input" : "select");
    if (t.kind === "Date") Object.assign(pick, { type: "date", value: t.answer || "" });
    else for (const [v, text] of [["", "Ask me"], ["yes", "Yes"], ["no", "No"]]) pick.append(new Option(text, v, false, (t.answer || "") === v));
    pick.addEventListener("change", () => saveAnswer({ key: t.key, title: t.question }, pick.value));
    row.append(pick);
    box.append(row);
  }
  box.addEventListener("toggle", () => { box.open ? pilot.open.add("standard") : pilot.open.delete("standard"); });
  return box;
}

async function setPilot(id, status, done) {
  try {
    await api("api/autopilot/set", { id, status });
    showToast(done);
    await load();
  } catch (e) {
    message(e.message, true);
  }
}

$("#oStart").addEventListener("click", async () => {
  try {
    await api("api/autopilot/start", { time: $("#oTime").value });
    await load();
    showToast(pilot.data.late && !pilot.data.doneToday ? "Started. The first one goes in a minute" : `Started. It begins at ${pilot.data.time}`);
  } catch (e) { pilotStatus(e.message, true); }
});

$("#oStop").addEventListener("click", async () => {
  try { await api("api/autopilot/stop", {}); showToast("Stopped. Nothing more goes until you press Start"); await load(); } catch (e) { pilotStatus(e.message, true); }
});

$("#oTime").addEventListener("change", async (e) => {
  if (!e.target.value) return;
  try { await api("api/autopilot/time", { time: e.target.value }); await loadPilot(); showToast(`Every day at ${pilot.data.time}`); } catch (err) { pilotStatus(err.message, true); }
});

$("#oShow").addEventListener("click", async () => {
  const b = $("#oShow");
  b.disabled = true;
  $("#oStatus").dataset.keep = "1";
  pilotStatus("Filling in the first one, without sending it. About 15 seconds...");
  try {
    const r = await api("api/autopilot/show", {});
    pilotStatus(`This is what ${r.employer || "they"} would get, plus your CV. Nothing was sent.`);
    const img = Object.assign(new Image(), { src: `api/autopilot/picture/example/form?${Date.now()}`, alt: "The filled in form" });
    $("#oPicture").replaceChildren(img);
    $("#oPicture").hidden = false;
  } catch (e) {
    pilotStatus(e.message, true);
  } finally {
    b.disabled = false;
  }
});

$("#oLater").addEventListener("click", () => { pilot.later.add($("#oAsk").dataset.key); $("#oAsk").dataset.key = ""; renderAsk(); });
$("#oSkip").addEventListener("click", () => {
  const q = pilot.data.questions.find((x) => x.key === $("#oAsk").dataset.key);
  if (q) { $("#oAsk").dataset.key = ""; setPilot(q.adId, "Skipped", `Skipped ${q.headline}`); }
});

// Follows along while it works, but not while I'm reading or writing something.
setInterval(() => {
  if (state.list !== "auto" || document.hidden || document.querySelector("#auto .person[open]")) return;
  if (pilot.data?.doing || pilot.data?.unread || (pilot.data?.on && !pilot.data.doneToday)) loadPilot();
}, 10000);
