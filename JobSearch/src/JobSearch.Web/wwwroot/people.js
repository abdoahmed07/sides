// The People tab: emails to the people behind the jobs. Nothing goes before I press Send.

const peopleState = { data: null, open: new Set(["Answers"]) };

const PEOPLE_GROUPS = [
  ["FollowUp", "Jobs you've applied to", "asks how it's going"],
  ["Apply", "Applications by email", "the ad wants it this way, so the email is the application"],
  ["Ask", "Jobs that fit you", "asks if you're a match, or if they know someone who can help"],
  ["Other", "Other companies", "asks if they can help you find a job, or know someone who can"],
  ["Open", "Open applications", "their website says to send one by email"],
];

async function loadPeople() {
  try {
    peopleState.data = await api("api/people");
    renderPeople();
  } catch (e) {
    message(e.message, true);
  }
}

const isToday = (iso) => new Date(iso).toDateString() === new Date().toDateString();

// "today 14:05" or "Thu 7 Jan 08:30"
function goesAt(iso) {
  const d = new Date(iso);
  const time = d.toLocaleTimeString("sv-SE", { hour: "2-digit", minute: "2-digit" });
  return isToday(iso) ? `today ${time}` : `${d.toLocaleDateString("en-GB", { weekday: "short", day: "numeric", month: "short" })} ${time}`;
}

const emails = (n) => `${n} ${n === 1 ? "email" : "emails"}`;
const onDay = (iso) => isToday(iso) ? "today" : `on ${goesAt(iso).slice(0, -6)}`;

function peopleStatus(text, problem = false) {
  $("#pStatus").textContent = text;
  $("#pStatus").classList.toggle("problem", problem);
}

function renderPeople() {
  const d = peopleState.data;
  const by = (s) => d.emails.filter((e) => e.status === s).sort((a, b) => (a.at || "").localeCompare(b.at || ""));
  const ready = by("Ready");
  const queued = [...by("Sending"), ...by("Queued")];
  const failed = by("Failed");
  const sent = by("Sent").reverse();
  const answered = sent.filter((e) => e.answer).sort((a, b) => b.answer.received.localeCompare(a.answer.received));
  const skipped = by("Skipped");

  // The card on top: what happens when I press the button, or what's on its way.
  $("#pTitle").textContent = ready.length ? `${emails(ready.length)} ready`
    : queued.length ? `${emails(queued.length)} on the way` : "Nothing to send right now";
  $("#pWhen").textContent = [
    ready.length ? planText(ready) : queued.length ? "" : "When a new job names someone to write to, an email for them shows up here.",
    queued.length ? `${ready.length ? `${emails(queued.length)} on the way. ` : ""}Next one ${goesAt(queued[0].at)}. They go from this Mac, so keep it on and open.` : "",
    sent.length ? `${emails(sent.length)} sent so far, ${answered.length || "no"} ${answered.length === 1 ? "answer" : "answers"}.` : "",
  ].filter(Boolean).join(" ");
  $("#pSend").textContent = `Send ${ready.length}`;
  $("#pSend").hidden = ready.length === 0;
  $("#pSend").disabled = !d.connected;
  $("#pTest").hidden = ready.length + queued.length === 0;
  $("#pTest").disabled = !d.connected;
  $("#pStop").hidden = queued.length === 0;
  $("#pAuto").checked = d.auto;
  if (d.problem) peopleStatus(`${d.problem} It tries again by itself.`, true);
  else if (!d.connected) peopleStatus("Connect your email first. The Email tab shows how.", true);
  else if ($("#pStatus").classList.contains("problem")) peopleStatus(""); // it's fixed

  const groups = PEOPLE_GROUPS.map(([kind, name, hint]) => peopleGroup(name, [...ready, ...queued].filter((e) => e.kind === kind), hint, ready.length > 0));
  $("#pGroups").replaceChildren(...[
    peopleGroup("Answers", answered, "read and reply under Email"),
    peopleGroup("Not sent", failed, "something was wrong"),
    ...groups,
    peopleGroup("Sent, no answer yet", sent.filter((e) => !e.answer)),
    peopleGroup("Skipped", skipped),
  ].filter(Boolean));
}

// "50 go today and 36 on Mon 28 Dec, because those jobs close soon. The other 230 from Thu 7 Jan 08:30, when people are at work."
function planText(ready) {
  const last = `The last one ${goesAt(ready.at(-1).at)}.`;
  const hurry = ready.filter((e) => e.hurry);
  const rest = ready.filter((e) => !e.hurry);
  if (hurry.length === 0) return `They go from ${goesAt(rest[0].at)}, a few minutes apart. ${ready.length > 1 ? last : ""}`;
  const days = new Map();
  for (const e of hurry) days.set(onDay(e.at), (days.get(onDay(e.at)) || 0) + 1);
  const parts = [...days].map(([day, n], i) => `${n} ${i > 0 ? "" : n === 1 ? "goes " : "go "}${day}`);
  const list = parts.length === 1 ? parts[0] : `${parts.slice(0, -1).join(", ")} and ${parts.at(-1)}`;
  const why = hurry.length === 1 ? "because the job closes soon" : "because those jobs close soon";
  return `${list}, ${why}. ${rest.length ? `The other ${rest.length} from ${goesAt(rest[0].at)}, when people are at work. ` : ""}${last}`;
}

function peopleGroup(name, list, hint = "", canSkip = false) {
  if (list.length === 0) return null;
  const box = document.createElement("details");
  box.className = "group";
  box.open = peopleState.open.has(name);
  const sum = document.createElement("summary");
  const title = document.createElement("b");
  title.textContent = `${name} (${list.length})`;
  const small = document.createElement("span");
  small.className = "q-hint";
  small.textContent = hint;
  sum.append(title, small);
  box.append(sum);
  // The rows are made when I open the group, since there can be hundreds.
  const fill = () => {
    if (!box.open || box.children.length > 1) return;
    box.append(...list.map(personRow));
    const waiting = list.filter((e) => e.status === "Ready").map((e) => e.id);
    if (canSkip && waiting.length > 1) {
      const all = button(`Skip all ${waiting.length}`, () => setPeople(waiting, "Skipped", `Skipped ${emails(waiting.length)}`, "Ready"));
      all.className = "link";
      box.append(all);
    }
  };
  box.addEventListener("toggle", () => {
    box.open ? peopleState.open.add(name) : peopleState.open.delete(name);
    fill();
  });
  fill();
  return box;
}

function personRow(e) {
  const box = document.createElement("details");
  box.className = "person";
  const sum = document.createElement("summary");
  const who = document.createElement("b");
  who.textContent = e.employer || "Unknown company";
  const what = document.createElement("span");
  what.className = "what";
  what.textContent = e.answer ? e.answer.summary : [e.headline, e.municipality].filter(Boolean).join(" · ");
  const time = document.createElement("span");
  time.className = "q-hint";
  time.textContent = e.answer ? goesAt(e.answer.received) : e.status === "Skipped" || !e.at ? "" : goesAt(e.at);
  sum.append(who, what, time);
  if (e.answer) {
    const kind = document.createElement("span");
    kind.className = `kind small k-${e.answer.kind}`;
    kind.textContent = KIND_NAME[e.answer.kind];
    who.after(kind);
  }
  box.append(sum);
  box.addEventListener("toggle", () => { if (box.open && box.children.length === 1) box.append(personEmail(e)); }, { once: true });
  return box;
}

// The whole email, with the greeting and my name as they'll be sent.
function personEmail(e) {
  const gone = e.status === "Sent" || e.status === "Sending";
  const box = document.createElement("div");
  box.className = "email";
  const page = e.id.startsWith("open-"); // a company's website, not an ad
  const line = (text, cls = "") => { const p = document.createElement("p"); p.className = cls; p.textContent = text; return p; };

  const to = line(`To: looking ${page ? "on their website" : "in the ad"}...`, "q-hint");
  const subject = document.createElement("input");
  subject.value = e.subject;
  subject.setAttribute("aria-label", "Subject");
  const hello = line("");
  const body = document.createElement("textarea");
  body.value = e.body;
  body.rows = 12;
  body.setAttribute("aria-label", "Email");
  const bye = line("", "bye");
  subject.readOnly = body.readOnly = gone;
  const status = line(e.problem || (e.cv ? "Your CV is attached." : "Without your CV, because the ad doesn't take applications by email."), "q-hint");
  status.classList.toggle("problem", !!e.problem);

  if (gone) to.textContent = "";
  else api(`api/people/to/${encodeURIComponent(e.id)}`).then((r) => {
    to.textContent = `To: ${r.email}`;
    hello.textContent = r.greeting;
    bye.textContent = r.signOff;
  }, (err) => { to.textContent = err.message; to.classList.add("problem"); });

  const save = async () => {
    try {
      await api(`api/people/text/${encodeURIComponent(e.id)}`, { subject: subject.value, body: body.value });
      Object.assign(e, { subject: subject.value, body: body.value });
      status.textContent = "Saved.";
      status.classList.remove("problem");
    } catch (err) {
      status.textContent = err.message;
      status.classList.add("problem");
    }
  };
  subject.addEventListener("change", save);
  body.addEventListener("change", save);

  const actions = document.createElement("div");
  actions.className = "actions";
  if (e.status === "Ready" || e.status === "Queued" || e.status === "Failed") actions.append(button("Skip this one", () => setPeople([e.id], "Skipped", "Skipped", "Ready")));
  if (e.answer) actions.append(button("Read the answer", () => showMail(e.answer.id, e.answer.done), true));
  if (e.status === "Failed") actions.append(button("Try again", () => setPeople([e.id], "Ready", "Ready to send again", null)));
  if (e.status === "Skipped") actions.append(button("Get it back", () => setPeople([e.id], "Ready", "Back among the ready ones", "Skipped")));
  if (e.link) {
    const ad = document.createElement("a");
    Object.assign(ad, { href: e.link, target: "_blank", rel: "noopener", className: "btn", textContent: page ? "Open their page" : "Open the ad" });
    actions.append(ad);
  }
  box.append(to, subject, hello, body, bye, status, actions);
  return box;
}

async function setPeople(ids, status, done, back) {
  try {
    await api("api/people/set", { items: ids, status });
    showToast(done, back ? () => api("api/people/set", { items: ids, status: back }) : null);
    await load();
  } catch (e) {
    message(e.message, true);
  }
}

$("#pSend").addEventListener("click", async () => {
  const b = $("#pSend");
  const ids = peopleState.data.emails.filter((e) => e.status === "Ready").map((e) => e.id);
  b.disabled = true;
  peopleStatus("Signing in to your email...");
  try {
    const r = await api("api/people/send", { items: ids });
    peopleStatus("");
    showToast(`${emails(r.queued)} on the way. The first can go in a minute`, () => api("api/people/set", { items: ids, status: "Ready" }));
    await load();
  } catch (e) {
    b.disabled = false;
    peopleStatus(e.message, true);
  }
});

$("#pStop").addEventListener("click", () => {
  const ids = peopleState.data.emails.filter((e) => e.status === "Queued").map((e) => e.id);
  setPeople(ids, "Ready", `Stopped ${emails(ids.length)}`, null);
});

$("#pTest").addEventListener("click", async () => {
  const b = $("#pTest");
  b.disabled = true;
  peopleStatus("Sending the first one to you...");
  try {
    const r = await api("api/people/test", {});
    peopleStatus(`Sent to ${r.to}. That's how they look, with your CV.`);
  } catch (e) {
    peopleStatus(e.message, true);
  } finally {
    b.disabled = false;
  }
});

$("#pAuto").addEventListener("change", async (e) => {
  try {
    await api("api/people/auto", { on: e.target.checked });
    peopleStatus(e.target.checked ? "New ones go by themselves from now on. The ones here still wait for Send." : "New ones wait here until you press Send.");
  } catch (err) {
    e.target.checked = !e.target.checked;
    peopleStatus(err.message, true);
  }
});

// Shows what has gone while emails are on the way, but not while I'm reading one.
setInterval(() => {
  if (state.list === "people" && peopleState.data?.emails.some((e) => e.status === "Queued") && !document.querySelector(".person[open]")) load();
}, 30000);
