// The Email tab: answers to my applications. Email text is only ever set with textContent.

const mailState = { data: null, showDone: false, open: new Set(), goTo: null };

async function loadMail() {
  try {
    mailState.data = await api("api/mail");
    renderMail();
  } catch (e) {
    message(e.message, true);
  }
}

function renderMail() {
  const d = mailState.data;
  $("#mailSetup").hidden = d.ready;
  $("#mSetupAccount").textContent = d.account || "your email (fill it in under Your details)";
  $("#mSetupCmd").textContent = d.addCommand;
  $("#mailCheck").disabled = !d.ready || d.reading;
  $("#mailLast").textContent = d.reading ? "Reading..." : d.lastCheck ? `Last checked ${when(d.lastCheck)}` : "Not checked yet";

  const all = d.mails;
  const open = all.filter((m) => !m.done);
  // The ones I should act on first, then the rest, newest first in each.
  open.sort((a, b) => (b.important - a.important) || (new Date(b.received) - new Date(a.received)));
  const shown = mailState.showDone ? [...open, ...all.filter((m) => m.done)] : open;

  if (d.problem) message(d.problem, true);
  else if (!d.ready) message("");
  else if (all.length === 0) message(d.lastCheck ? "No emails about your applications yet." : "Press Check email to read your mail for the first time.");
  else if (open.length === 0) message("You've dealt with every email. Nice.");
  else message(`${open.length} ${open.length === 1 ? "email" : "emails"} to deal with.`);

  $("#mails").replaceChildren(...shown.map(mailCard));

  const card = mailState.goTo && $(`#mail-${mailState.goTo}`);
  mailState.goTo = null;
  if (!card) return;
  card.querySelector("details").open = true;
  card.scrollIntoView({ block: "start" });
  card.querySelector("summary").focus({ preventScroll: true });
}

// Opens the tab at one email, with its text showing.
function showMail(id, done) {
  mailState.goTo = id;
  if (done) $("#showDone").checked = mailState.showDone = true;
  openTab("mail");
}

function mailCard(m) {
  const card = $("#mailCard").content.firstElementChild.cloneNode(true);
  card.classList.toggle("done", m.done);
  card.id = `mail-${m.id}`;

  const kind = card.querySelector(".kind");
  kind.textContent = KIND_NAME[m.kind];
  kind.classList.add(`k-${m.kind}`);

  card.querySelector(".subject").textContent = m.subject || "(no subject)";
  card.querySelector(".meta").textContent = `${m.fromName ? `${m.fromName} · ` : ""}${m.fromAddress} · ${when(m.received)}`;
  card.querySelector(".summary").textContent = m.summary !== m.subject ? m.summary : "";
  card.querySelector("pre").textContent = m.body;

  // Which job it's about, or a list to pick it from.
  const job = card.querySelector(".job");
  const linker = card.querySelector(".link-job");
  const select = linker.querySelector("select");
  const showLinker = () => {
    select.replaceChildren(new Option("Which job is this about?", ""),
      ...mailState.data.jobs.map((j) => new Option(`${j.headline}${j.employer ? ` · ${j.employer}` : ""}`, j.id)));
    select.value = m.adId || "";
    linker.hidden = false;
  };
  if (m.job) {
    job.textContent = `About ${m.job}, because ${m.why}. `;
    const change = document.createElement("button");
    change.type = "button";
    change.className = "link";
    change.textContent = "Wrong job?";
    change.addEventListener("click", () => { change.hidden = true; showLinker(); });
    job.append(change);
  } else {
    job.textContent = "Not linked to one of your jobs.";
    if (mailState.data.jobs.length) showLinker();
  }
  select.addEventListener("change", () => update(m, { adId: select.value }, "Linked"));

  // The reply
  const reply = card.querySelector(".reply");
  const text = reply.querySelector("textarea");
  const status = reply.querySelector(".reply-status");
  text.value = m.draft || "";
  reply.hidden = !m.draft;
  const say = (t, problem = false) => { status.textContent = t; status.classList.toggle("problem", problem); };
  if (m.noReply) say("This came from an address that doesn't take replies. Answer through the link in the email instead.");
  else if (m.draft) say("Read it and change what you want. Open in Mail makes a draft there, and you press send.");
  text.addEventListener("change", () => api(`api/mail/${m.id}`, { draft: text.value }).then(() => { m.draft = text.value; say("Saved."); }, (e) => say(e.message, true)));

  const actions = card.querySelector(".actions");
  const write = button(m.draft ? "Write a new reply" : "Write a reply", async () => {
    write.disabled = true;
    write.textContent = "Writing...";
    reply.hidden = false;
    say("Writing with the AI on your Mac. This takes up to a minute.");
    try {
      const r = await api(`api/mail/${m.id}/reply`, {});
      text.value = m.draft = r.text;
      say("Read it and change what you want. Open in Mail makes a draft there, and you press send.");
      write.textContent = "Write a new reply";
      mailBtn.disabled = copy.disabled = false;
    } catch (e) {
      say(e.message, true);
      write.textContent = "Write a reply";
    } finally {
      write.disabled = false;
    }
  }, m.important && !m.done);
  const mailBtn = button("Open in Mail", () => {
    const q = `subject=${encodeURIComponent(/^re:/i.test(m.subject) ? m.subject : `Re: ${m.subject}`)}&body=${encodeURIComponent(text.value)}`;
    location.href = `mailto:${encodeURIComponent(m.replyTo)}?${q}`;
  });
  const copy = button("Copy reply", async () => {
    await navigator.clipboard.writeText(text.value);
    copy.textContent = "Copied";
    setTimeout(() => { copy.textContent = "Copy reply"; }, 1500);
  });
  mailBtn.disabled = copy.disabled = !m.draft;
  mailBtn.hidden = m.noReply;
  if (m.noReply) write.hidden = copy.hidden = !m.important && !m.draft;

  const done = button(m.done ? "Not done" : "Done", () => update(m, { done: !m.done }, m.done ? "Moved back" : "Done"));

  const kindPick = document.createElement("select");
  kindPick.setAttribute("aria-label", "What kind of email is this?");
  kindPick.append(new Option("Sorted wrong?", ""), ...Object.entries(KIND_NAME).map(([k, v]) => new Option(v, k)));
  kindPick.addEventListener("change", () => kindPick.value && update(m, { kind: kindPick.value }, `Moved to ${KIND_NAME[kindPick.value]}`));

  const del = button("Delete", async () => {
    if (!confirm(`Delete "${m.subject || "this email"}" from the job tool? It stays in your iCloud inbox, but won't come back here.`)) return;
    try {
      await api(`api/mail/${m.id}/delete`, {});
      showToast("Deleted from the job tool", null);
      await load();
    } catch (e) {
      message(e.message, true);
    }
  });
  del.classList.add("danger");

  if (m.kind === "Apply" && m.link) {
    const ad = document.createElement("a");
    Object.assign(ad, { href: m.link, target: "_blank", rel: "noopener", className: "btn primary", textContent: "Open the ad" });
    write.classList.remove("primary");
    actions.append(ad);
  }
  actions.append(write, mailBtn, copy, done, kindPick, del);
  return card;
}

async function update(m, change, done) {
  try {
    await api(`api/mail/${m.id}`, change);
    showToast(done, change.done !== undefined ? () => api(`api/mail/${m.id}`, { done: m.done }) : null);
    await load();
  } catch (e) {
    message(e.message, true);
  }
}

$("#showDone").addEventListener("change", (e) => { mailState.showDone = e.target.checked; renderMail(); });

$("#mSetupCopy").addEventListener("click", async () => {
  await navigator.clipboard.writeText($("#mSetupCmd").textContent);
  $("#mSetupCopy").textContent = "Copied";
});

$("#mailCheck").addEventListener("click", async () => {
  const b = $("#mailCheck");
  b.disabled = true;
  b.textContent = "Reading...";
  message(mailState.data && !mailState.data.lastCheck
    ? "Reading the last two months of mail. The first time takes a few minutes."
    : "Reading new mail...");
  try {
    const r = await api("api/mail/check", {});
    await load();
    const jobs = r.jobs ? ` ${r.jobs} new ${r.jobs === 1 ? "job" : "jobs"} from job alerts, under To look at.` : "";
    message((r.kept === 0 ? "Nothing new about your applications."
      : `${r.kept} new ${r.kept === 1 ? "email" : "emails"} about your applications${r.important ? `, ${r.important} that need an answer` : ""}.`) + jobs);
  } catch (e) {
    message(e.message, true);
  } finally {
    b.textContent = "Check email";
    b.disabled = false;
  }
});
