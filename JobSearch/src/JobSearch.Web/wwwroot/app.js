// The job list. Ad text from the server is only ever set with textContent.

const $ = (s) => document.querySelector(s);
const state = { list: "inbox", ads: [], selected: new Set(), filter: "", place: "", minPoints: 6 };
let undo = null;
let lookedSent = false;

const LIST_MARK = { inbox: "None", applied: "Applied", rejected: "Rejected", hidden: "NotInterested" };
const KIND_NAME = { Interview: "Interview", Test: "Test", Offer: "Offer", Apply: "Please apply", Question: "Question", Contact: "Someone to contact", Rejection: "Rejected", Received: "Got it", Other: "Email" };
const DONE_TEXT = { Applied: "Marked as applied", Rejected: "Moved to rejected", NotInterested: "Moved to not interested", None: "Moved back" };

async function api(path, body) {
  const opts = body === undefined ? {} : {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-Jobs": "1" },
    body: JSON.stringify(body),
  };
  const res = await fetch(path, opts);
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data.problem || `The server answered ${res.status}.`);
  return data;
}

function message(text, problem = false) {
  const m = $("#message");
  m.textContent = text;
  m.classList.toggle("problem", problem);
}

function showCounts(counts) {
  for (const [k, v] of Object.entries(counts)) $(`[data-count="${k}"]`).textContent = v || (k === "mail" || k === "people" || k === "auto" ? "" : v);
}

async function load() {
  const asks = state.list === "questions";
  const people = state.list === "people";
  const auto = state.list === "auto";
  $("#questions").hidden = !asks;
  $("#people").hidden = !people;
  $("#auto").hidden = !auto;
  if (asks || people || auto) {
    for (const id of ["#jobBar", "#ads", "#mails", "#mailBar", "#mailSetup", "#selection"]) $(id).hidden = true;
    message("");
    if (asks) return fillJobPicker();
    api("api/state").then((s) => showCounts(s.counts), () => {});
    return auto ? loadPilot() : loadPeople();
  }
  const mailTab = state.list === "mail";
  $("#jobBar").hidden = mailTab;
  $("#ads").hidden = mailTab;
  $("#mails").hidden = !mailTab;
  $("#mailBar").hidden = !mailTab;
  if (!mailTab) $("#mailSetup").hidden = true;
  if (mailTab) {
    $("#selection").hidden = true;
    const s = await api("api/state").catch(() => null);
    if (s) showCounts(s.counts);
    return loadMail();
  }
  try {
    const [s, ads] = await Promise.all([api("api/state"), api(`api/ads?list=${state.list}`)]);
    state.ads = ads;
    state.minPoints = s.minPoints;
    showCounts(s.counts);
    $("#lastFetch").textContent = s.lastFetch ? `Last checked ${when(s.lastFetch)}` : "Not checked yet";
    state.selected = new Set([...state.selected].filter((id) => ads.some((a) => a.id === id)));
    countPlaces();
    render();
    if (state.list === "inbox" && !lookedSent) {
      lookedSent = true;
      api("api/looked", {}).catch(() => {});
    }
  } catch (e) {
    message(e.message, true);
  }
}

function when(iso) {
  const d = new Date(iso);
  const time = d.toLocaleTimeString("sv-SE", { hour: "2-digit", minute: "2-digit" });
  const today = new Date().toDateString() === d.toDateString();
  return today ? `today ${time}` : `${d.toLocaleDateString("en-GB", { day: "numeric", month: "short" })} ${time}`;
}

// A remote job has "+7 remote" among its reasons, wherever the company is.
function placeOf(a) {
  if (/(^|, )[+-]\d+ remote(,|$)/.test(a.reasons)) return "remote";
  return { "Stockholms län": "stockholm", "Västra Götalands län": "goteborg" }[a.region] || "other";
}

function visible() {
  const f = state.filter.trim().toLowerCase();
  return state.ads.filter((a) => (!state.place || placeOf(a) === state.place)
    && (!f || [a.headline, a.employer, a.municipality, a.region, a.source].some((x) => x && x.toLowerCase().includes(f))));
}

// "Stockholm area (143)" in the place picker.
function countPlaces() {
  const n = { "": state.ads.length };
  for (const a of state.ads) n[placeOf(a)] = (n[placeOf(a)] || 0) + 1;
  for (const o of $("#place").options) o.textContent = `${o.textContent.replace(/ \(\d+\)$/, "")} (${n[o.value] || 0})`;
}

function daysText(a) {
  if (a.daysLeft === null) return "no deadline";
  if (a.daysLeft < 0) return "closed";
  if (a.daysLeft === 0) return "last day today";
  if (a.daysLeft === 1) return "1 day left";
  return `${a.daysLeft} days left`;
}

function button(text, onClick, primary = false) {
  const b = document.createElement("button");
  b.type = "button";
  b.className = primary ? "btn primary" : "btn";
  b.textContent = text;
  b.addEventListener("click", onClick);
  return b;
}

function applyButton(a) {
  return button("Apply", () => startApply([a]), true);
}

function render() {
  const list = $("#ads");
  list.replaceChildren();
  const ads = visible();

  if (ads.length === 0) {
    message({
      inbox: state.filter || state.place ? "No jobs match the filter." : "Nothing left to look at. New jobs show up here by themselves.",
      applied: "No applications yet.",
      rejected: "No rejections. Jobs move here by themselves when a company turns you down by email.",
      hidden: "Nothing here.",
    }[state.list]);
  } else if (state.list === "inbox") {
    message(`${ads.length} jobs with ${state.minPoints} points or more, best first.`);
  } else {
    message("");
  }

  for (const a of ads) {
    const card = $("#card").content.firstElementChild.cloneNode(true);
    card.dataset.id = a.id;

    const pick = card.querySelector(".pick");
    pick.checked = state.selected.has(a.id);
    card.classList.toggle("picked", pick.checked);
    pick.addEventListener("change", () => {
      pick.checked ? state.selected.add(a.id) : state.selected.delete(a.id);
      card.classList.toggle("picked", pick.checked);
      renderSelection();
    });

    const points = card.querySelector(".points");
    points.textContent = a.points;
    points.title = "Points";
    points.classList.toggle("high", a.points >= 12);

    const title = card.querySelector(".title");
    title.textContent = a.headline;
    if (a.link) title.href = a.link; else title.removeAttribute("href");
    card.querySelector(".new").hidden = !(a.isNew && state.list === "inbox");

    const meta = card.querySelector(".meta");
    const hours = { heltid: "full-time", deltid: "part-time" }[(a.workingHours || "").toLowerCase()] || (a.workingHours || "").toLowerCase();
    const parts = [a.employer, a.municipality, hours, a.source].filter(Boolean);
    meta.textContent = parts.join(" · ") + (parts.length ? " · " : "");
    const days = document.createElement("span");
    const history = state.list === "applied" || state.list === "rejected";
    days.textContent = history && a.markedAt ? `${state.list} ${when(a.markedAt)}` : daysText(a);
    if (!history && a.daysLeft !== null && a.daysLeft <= 3) days.className = "soon";
    meta.append(days);

    card.querySelector(".reasons").textContent = a.reasons;
    if (a.mail) {
      const badge = document.createElement("button");
      badge.type = "button";
      badge.className = `kind small k-${a.mail.kind}`;
      badge.textContent = KIND_NAME[a.mail.kind];
      badge.title = a.mail.summary;
      badge.addEventListener("click", () => openTab("mail"));
      card.querySelector(".title").after(badge);
    }

    const actions = card.querySelector(".actions");
    if (state.list === "inbox") {
      actions.append(applyButton(a),
        button("Not interested", () => mark([a.id], "NotInterested")));
    } else if (state.list === "applied") {
      actions.append(button("Questions", () => askAbout(a)),
        button("Rejected", () => mark([a.id], "Rejected")),
        button("Move back", () => mark([a.id], "None")));
    } else if (state.list === "rejected") {
      actions.append(button("Still applied", () => mark([a.id], "Applied")),
        button("Move back", () => mark([a.id], "None")));
    } else {
      actions.append(button("Move back", () => mark([a.id], "None")));
    }

    list.append(card);
  }

  const all = $("#selectAll");
  all.checked = ads.length > 0 && ads.every((a) => state.selected.has(a.id));
  all.disabled = ads.length === 0;

  renderSelection();
}

function renderSelection() {
  const n = state.selected.size;
  $("#selection").hidden = n === 0;
  $("#selCount").textContent = `${n} selected`;
  const current = LIST_MARK[state.list];
  for (const b of document.querySelectorAll("[data-bulk]")) {
    const m = b.dataset.bulk;
    b.hidden = m === "apply" ? state.list !== "inbox" : m === current;
  }
}

async function mark(ids, newMark) {
  const before = LIST_MARK[state.list];
  try {
    await api("api/mark", { ids, mark: newMark });
  } catch (e) {
    message(e.message, true);
    return;
  }
  ids.forEach((id) => state.selected.delete(id));
  showToast(`${DONE_TEXT[newMark]}${ids.length > 1 ? ` (${ids.length})` : ""}`, () => api("api/mark", { ids, mark: before }));
  await load();
}

function showToast(text, undoFn) {
  $("#toastText").textContent = text;
  $("#toastUndo").hidden = !undoFn;
  $("#toast").hidden = false;
  undo = undoFn;
  clearTimeout(showToast.timer);
  showToast.timer = setTimeout(() => { $("#toast").hidden = true; undo = null; }, 6000);
}

$("#toastUndo").addEventListener("click", async () => {
  if (!undo) return;
  const fn = undo;
  undo = null;
  $("#toast").hidden = true;
  try { await fn(); } catch (e) { message(e.message, true); }
  await load();
});

// Applying: one panel for one ad or many in a row. It opens the
// application, shows my details to copy, my CV and a cover letter.
const queue = { items: [], i: 0, applied: 0 };
let profile = null;

async function getProfile() {
  if (!profile) profile = await api("api/profile");
  return profile;
}

function copyRow(label, value) {
  const dt = document.createElement("dt");
  dt.textContent = label;
  const dd = document.createElement("dd");
  dd.textContent = value || "not filled in";
  dd.title = value || "";
  const b = button("Copy", async () => {
    await navigator.clipboard.writeText(value);
    b.textContent = "Copied";
    setTimeout(() => { b.textContent = "Copy"; }, 1500);
  });
  b.disabled = !value;
  return [dt, dd, b];
}

async function startApply(ads) {
  if (ads.length === 0) return;
  Object.assign(queue, { items: ads, i: 0, applied: 0 });
  try {
    const p = await getProfile();
    $("#aCopy").replaceChildren(...[
      ["Name", p.name], ["Email", p.email], ["Phone", p.phone], ["Address", p.address], ["City", p.city], ["Postal code", p.postalCode],
      ["LinkedIn", p.linkedIn], ["GitHub", p.gitHub], ["Portfolio", p.portfolio],
    ].flatMap(([l, v]) => copyRow(l, v)));
  } catch (e) {
    message(e.message, true);
  }
  await showApplyItem();
  if (!$("#apply").open) $("#apply").showModal();
}

async function showApplyItem() {
  const a = queue.items[queue.i];
  const many = queue.items.length > 1;
  $("#aStep").textContent = many ? `${queue.i + 1} of ${queue.items.length}` : "";
  $("#aStep").hidden = !many;
  $("#aSkip").hidden = !many;
  $("#aDone").textContent = many ? "I applied, next" : "Yes, I sent it";
  $("#aClose").textContent = many ? "Stop" : "Close";
  $("#aTitle").textContent = a.headline;
  $("#aMeta").textContent = [a.employer, a.municipality, daysText(a)].filter(Boolean).join(" · ");
  $("#aOpen").href = a.applyLink;
  $("#aOpen").textContent = "Open the application";
  $("#aOpenHint").textContent = "It opens in a new tab. Fill it in, send it there, then come back.";
  $("#apply").scrollTop = 0; // the next job starts at the top
  $("#eBlock").hidden = true;
  loadEmailApply(a);
  showApplyQuestions(a);
  $("#adBox").hidden = a.wholeAd;
  $("#adText").value = localStorage.getItem(`jobs:ad:${a.id}`) || "";

  $("#lText").value = "";
  $("#wText").value = "";
  whyStatus("For forms that ask why you're interested. It's written after the letter, and Copy letter takes it along, so Fill form can put it in that box.");
  $("#lCopy").disabled = true;
  $("#lPdf").disabled = true;
  $("#lWrite").textContent = "Write cover letter";
  letterStatus("Written by the AI on your Mac from your details and the ad. Read it and change what you want before you copy it.");
  try {
    const { text, why } = await api(`api/letter/${a.id}`);
    if (why) $("#wText").value = why;
    if (text) {
      $("#lText").value = text;
      $("#lCopy").disabled = false;
      $("#lPdf").disabled = false;
      $("#lWrite").textContent = "Write a new one";
      letterStatus("Your saved letter for this job.");
    }
  } catch { /* no letter yet */ }
}

// Ads that want the application by email get a ready email instead of a form.
async function loadEmailApply(a) {
  let r;
  try { r = await api(`api/apply/${a.id}`); } catch { return; }
  if (queue.items[queue.i] !== a || !r.email) return;
  $("#eTo").value = r.email;
  $("#eSubject").value = r.subject;
  $("#eBody").value = r.body;
  $("#eCv").value = r.language;
  $("#eRef").textContent = r.reference ? `. Their reference: ${r.reference}, it's in the subject` : "";
  emailStatus("");
  $("#eBlock").hidden = false;
  if (a.applyLink === a.link) {
    $("#aOpen").textContent = "Open the ad";
    $("#aOpenHint").textContent = "There's no form for this one. Read the ad, then send the email below.";
  }
}

function emailStatus(text, problem = false) {
  const s = $("#eStatus");
  s.textContent = text;
  s.classList.toggle("problem", problem);
}

$("#eMake").addEventListener("click", async () => {
  const a = queue.items[queue.i];
  const withLetter = $("#eLetter").checked && $("#lText").value.trim();
  if ($("#eLetter").checked && !withLetter) {
    emailStatus("There's no cover letter yet. Write one above, or untick the box.", true);
    return;
  }
  try {
    const r = await api(`api/apply/${a.id}/email`, {
      to: $("#eTo").value, subject: $("#eSubject").value, body: $("#eBody").value,
      letter: withLetter ? $("#lText").value : "", language: $("#eCv").value,
    });
    emailStatus(`Opened in Mail with ${r.attached.join(" and ")} attached. Check it and press send, then press "Yes, I sent it" here.`);
  } catch (e) {
    emailStatus(e.message, true);
  }
});

function letterStatus(text, problem = false) {
  const s = $("#lStatus");
  s.textContent = text;
  s.classList.toggle("problem", problem);
}

$("#lWrite").addEventListener("click", async () => {
  const a = queue.items[queue.i];
  const b = $("#lWrite");
  b.disabled = true;
  b.textContent = "Writing...";
  letterStatus("Reading the ad and writing. This takes up to a minute, longer the first time.");
  try {
    const lang = $("#lLang").value || null;
    const r = await api(`api/letter/${a.id}/write`, { language: lang, ad: $("#adText").value });
    if (queue.items[queue.i] !== a) return; // moved on while it was writing
    $("#lText").value = r.text;
    $("#lCopy").disabled = false;
    $("#lPdf").disabled = false;
    letterStatus(`Written in ${r.language === "Swedish" ? "Swedish" : "English"}. Check every sentence is true before you send it.`);
    b.textContent = "Write a new one";
    writeWhy(a, r.language); // the short answer in the same language, without waiting for it
  } catch (e) {
    letterStatus(e.message, true);
    b.textContent = "Write cover letter";
  } finally {
    b.disabled = false;
  }
});

// The ad I paste stays in this browser, like the questions.
$("#adText").addEventListener("input", () => localStorage.setItem(`jobs:ad:${queue.items[queue.i].id}`, $("#adText").value));

$("#lText").addEventListener("input", () => {
  $("#lCopy").disabled = $("#lPdf").disabled = !$("#lText").value.trim();
});

// Save my edits to the letter when I leave the box.
$("#lText").addEventListener("change", async () => {
  const a = queue.items[queue.i];
  $("#lCopy").disabled = $("#lPdf").disabled = !$("#lText").value.trim();
  try { await api(`api/letter/${a.id}`, { text: $("#lText").value }); letterStatus("Saved your changes."); }
  catch (e) { letterStatus(e.message, true); }
});

$("#lPdf").addEventListener("click", async () => {
  const a = queue.items[queue.i];
  try {
    const { file } = await api(`api/letter/${a.id}/file`, { text: $("#lText").value });
    letterStatus(`Saved as ${file} and shown in Finder. Drag it onto the form.`);
  } catch (e) {
    letterStatus(e.message, true);
  }
});

$("#lCopy").addEventListener("click", async () => {
  const letter = $("#lText").value;
  const why = $("#wText").value.trim();
  // Plain text is the letter, for pasting by hand. The HTML copy also carries the
  // short answer in a comment, which the Fill form button reads.
  const html = `<pre>${escapeHtml(letter)}</pre><!--jobsearch:${encodeURIComponent(JSON.stringify({ why }))}-->`;
  try {
    await navigator.clipboard.write([new ClipboardItem({
      "text/plain": new Blob([letter], { type: "text/plain" }),
      "text/html": new Blob([html], { type: "text/html" }),
    })]);
  } catch {
    await navigator.clipboard.writeText(letter);
  }
  $("#lCopy").textContent = "Copied";
  setTimeout(() => { $("#lCopy").textContent = "Copy letter"; }, 1500);
  letterStatus(why
    ? "Copied the letter and the short answer. Click Fill form on the application, or paste the letter with Cmd-V."
    : "Copied. Click Fill form on the application, or paste it with Cmd-V.");
});

function escapeHtml(t) {
  return t.replace(/[&<>]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;" }[c]));
}

for (const b of document.querySelectorAll("[data-cv]")) {
  b.addEventListener("click", async () => {
    try { await api("api/cv/show", { language: b.dataset.cv }); }
    catch (e) { message(e.message, true); showToast(e.message, null); }
  });
}

async function nextApply(applied) {
  if (applied) {
    try {
      await api("api/mark", { ids: [queue.items[queue.i].id], mark: "Applied" });
      queue.applied++;
    } catch (e) {
      letterStatus(e.message, true);
      return;
    }
  }
  queue.i++;
  if (queue.i < queue.items.length) await showApplyItem();
  else stopApply();
}

async function stopApply() {
  $("#apply").close();
  if (queue.applied > 0) showToast(`Marked ${queue.applied} as applied`, null);
  state.selected.clear();
  await load();
}

$("#aDone").addEventListener("click", () => nextApply(true));
$("#aSkip").addEventListener("click", () => nextApply(false));
$("#aClose").addEventListener("click", stopApply);
$("#apply").addEventListener("cancel", (e) => { e.preventDefault(); stopApply(); });

// Your details
$("#detailsBtn").addEventListener("click", async () => {
  try {
    const p = await getProfile();
    const f = $("#dForm");
    for (const el of f.elements) if (el.name) el.value = p[el.name] ?? "";
    $("#details").showModal();
  } catch (e) {
    message(e.message, true);
  }
});

$("#dForm").addEventListener("submit", async (e) => {
  e.preventDefault();
  const p = {};
  for (const el of e.target.elements) if (el.name) p[el.name] = el.value.trim();
  try {
    await api("api/profile", p);
    profile = p;
    $("#details").close();
    showToast("Saved. Drag the Fill form button again so it has the new details", null);
  } catch (err) {
    message(err.message, true);
  }
});
$("#dClose").addEventListener("click", () => $("#details").close());

// The Fill form bookmark
$("#fillBtn").addEventListener("click", async () => {
  try {
    const { href } = await api("api/bookmarklet");
    $("#bm").href = href;
    $("#fill").showModal();
  } catch (e) {
    message(e.message, true);
  }
});
$("#bm").addEventListener("click", (e) => {
  e.preventDefault();
  showToast("Drag it to the Favorites bar instead of clicking it", null);
});
$("#bmCopy").addEventListener("click", async () => {
  await navigator.clipboard.writeText($("#bm").href);
  $("#bmCopy").textContent = "Copied";
});
$("#fClose").addEventListener("click", () => $("#fill").close());


for (const b of document.querySelectorAll("[data-bulk]")) {
  b.addEventListener("click", () => {
    const ids = [...state.selected];
    if (b.dataset.bulk === "apply") startApply(state.ads.filter((a) => state.selected.has(a.id)));
    else mark(ids, b.dataset.bulk);
  });
}

$("#selectAll").addEventListener("change", (e) => {
  for (const a of visible()) e.target.checked ? state.selected.add(a.id) : state.selected.delete(a.id);
  render();
});

$("#filter").addEventListener("input", (e) => { state.filter = e.target.value; render(); });
$("#place").addEventListener("change", (e) => { state.place = e.target.value; render(); });

function openTab(list) {
  for (const t of document.querySelectorAll(".tabs button")) t.setAttribute("aria-selected", t.dataset.list === list);
  state.list = list;
  state.selected.clear();
  window.scrollTo(0, 0);
  load();
}
for (const tab of document.querySelectorAll(".tabs button")) tab.addEventListener("click", () => {
  history.replaceState(null, "", `#${tab.dataset.list}`); // so it's still open after a reload
  openTab(tab.dataset.list);
});

$("#refresh").addEventListener("click", async () => {
  const b = $("#refresh");
  b.disabled = true;
  b.textContent = "Checking...";
  try {
    const r = await api("api/refresh", {});
    message(r.newFits === 0 ? "No new jobs that fit." : `${r.newFits} new ${r.newFits === 1 ? "job fits" : "jobs fit"} you.`);
    await load();
    if (r.newFits > 0) message(`${r.newFits} new ${r.newFits === 1 ? "job fits" : "jobs fit"} you. They're marked New.`);
    if (r.problem) message(`${$("#message").textContent} ${r.problem}`, true);
  } catch (e) {
    message(e.message, true);
  } finally {
    b.disabled = false;
    b.textContent = "Check for new jobs";
  }
});

// The page opens on another list with an address like #people. The scripts after this one have to load first.
function openFromAddress() {
  const list = location.hash.slice(1);
  if (list && document.querySelector(`.tabs [data-list="${CSS.escape(list)}"]`)) openTab(list);
  else load();
}
window.addEventListener("DOMContentLoaded", openFromAddress);
window.addEventListener("hashchange", openFromAddress);

// The short answer to "why this job?"
function whyStatus(text, problem = false) {
  const s = $("#wStatus");
  s.textContent = text;
  s.classList.toggle("problem", problem);
}

async function writeWhy(a, language) {
  const b = $("#wWrite");
  b.disabled = true;
  b.textContent = "Writing...";
  whyStatus("Writing the short answer.");
  try {
    const r = await api(`api/why/${a.id}/write`, { language: language || null, ad: $("#adText").value });
    if (queue.items[queue.i] !== a) return; // moved on while it was writing
    $("#wText").value = r.text;
    whyStatus("Check it's true, then Copy letter takes it along.");
  } catch (e) {
    whyStatus(e.message, true);
  } finally {
    b.disabled = false;
    b.textContent = "Write a new one";
  }
}

$("#wWrite").addEventListener("click", () => writeWhy(queue.items[queue.i], $("#lLang").value || null));

$("#wText").addEventListener("change", async () => {
  const a = queue.items[queue.i];
  try { await api(`api/why/${a.id}`, { text: $("#wText").value }); whyStatus("Saved your changes."); }
  catch (e) { whyStatus(e.message, true); }
});

// Answers for the questions an application form asks. What you paste stays in this browser until you clear it.
for (const id of ["qQuestions", "qAd"]) {
  const el = document.getElementById(id);
  el.value = localStorage.getItem(`jobs:${id}`) || "";
  el.addEventListener("input", () => localStorage.setItem(`jobs:${id}`, el.value));
}

function askStatus(text, problem = false) {
  $("#qStatus").textContent = text;
  $("#qStatus").classList.toggle("problem", problem);
}

const countWords = (t) => (t.match(/\S+/g) || []).length;

function showAnswers(answers, list = $("#qAnswers")) {
  list.replaceChildren();
  for (const a of answers) {
    const li = document.createElement("li");
    const h = document.createElement("h3");
    h.textContent = a.question;
    const text = document.createElement("textarea");
    text.rows = Math.min(8, Math.max(2, Math.ceil(a.answer.length / 70)));
    text.value = a.answer;
    const row = document.createElement("div");
    row.className = "row";
    const words = document.createElement("span");
    words.className = "q-hint";
    const count = () => { const n = countWords(text.value); words.textContent = `${n} ${n === 1 ? "word" : "words"}`; };
    count();
    text.addEventListener("input", count);
    const copy = document.createElement("button");
    copy.className = "btn";
    copy.textContent = "Copy";
    copy.addEventListener("click", async () => {
      await navigator.clipboard.writeText(text.value);
      copy.textContent = "Copied";
      setTimeout(() => { copy.textContent = "Copy"; }, 1500);
    });
    row.append(words, copy);
    li.append(h, text, row);
    list.append(li);
  }
}

$("#qWrite").addEventListener("click", async () => {
  const b = $("#qWrite");
  b.disabled = true;
  b.textContent = "Writing...";
  askStatus("Writing the answers. It takes up to a minute.");
  try {
    const r = await api("api/answers", { questions: $("#qQuestions").value, ad: $("#qAd").value, adId: $("#qJob").value || null, language: $("#qLang").value || null });
    showAnswers(r.answers);
    askStatus(`${r.answers.length} ${r.answers.length === 1 ? "answer" : "answers"}. Check they're true, then copy.`);
  } catch (e) {
    askStatus(e.message, true);
  } finally {
    b.disabled = false;
    b.textContent = "Write answers";
  }
});

$("#qClear").addEventListener("click", () => {
  for (const id of ["qQuestions", "qAd"]) { $(`#${id}`).value = ""; localStorage.removeItem(`jobs:${id}`); }
  $("#qAnswers").replaceChildren();
  askStatus("");
});

// The Questions tab can use a saved job's ad instead of a pasted one.
async function fillJobPicker() {
  const pick = $("#qJob");
  const keep = pick.value || localStorage.getItem("jobs:qJob") || "";
  const lists = await Promise.all(["applied", "inbox"].map((l) => api(`api/ads?list=${l}`).catch(() => [])));
  pick.replaceChildren(pick.options[0]);
  for (const [label, ads] of [["Applied", lists[0]], ["To look at", lists[1]]]) {
    if (!ads.length) continue;
    const group = document.createElement("optgroup");
    group.label = label;
    for (const a of ads) group.append(new Option([a.headline, a.employer].filter(Boolean).join(" · "), a.id));
    pick.append(group);
  }
  pick.value = [...pick.options].some((o) => o.value === keep) ? keep : "";
  $("#qAdBox").hidden = !!pick.value;
}
$("#qJob").addEventListener("change", () => {
  localStorage.setItem("jobs:qJob", $("#qJob").value);
  $("#qAdBox").hidden = !!$("#qJob").value;
});

function askAbout(a) {
  localStorage.setItem("jobs:qJob", a.id);
  $("#qJob").value = "";
  openTab("questions");
}

// Questions inside an application: the AI gets this job's ad by itself. What you paste is kept per job.
function aqStatus(text, problem = false) {
  $("#aqStatus").textContent = text;
  $("#aqStatus").classList.toggle("problem", problem);
}
function showApplyQuestions(a) {
  $("#aqQuestions").value = localStorage.getItem(`jobs:aq:${a.id}`) || "";
  $("#aqAnswers").replaceChildren();
  aqStatus("");
}
$("#aqQuestions").addEventListener("input", () => {
  const a = queue.items[queue.i];
  if (a) localStorage.setItem(`jobs:aq:${a.id}`, $("#aqQuestions").value);
});
$("#aqWrite").addEventListener("click", async () => {
  const a = queue.items[queue.i];
  const b = $("#aqWrite");
  b.disabled = true;
  b.textContent = "Writing...";
  aqStatus("Writing the answers. It takes up to a minute.");
  try {
    const r = await api("api/answers", { questions: $("#aqQuestions").value, ad: $("#adText").value, adId: a.id, language: $("#lLang").value || null });
    if (queue.items[queue.i] !== a) return; // moved on while it was writing
    showAnswers(r.answers, $("#aqAnswers"));
    aqStatus(`${r.answers.length} ${r.answers.length === 1 ? "answer" : "answers"}. Check they're true, then copy.`);
  } catch (e) {
    aqStatus(e.message, true);
  } finally {
    b.disabled = false;
    b.textContent = "Write answers";
  }
});
