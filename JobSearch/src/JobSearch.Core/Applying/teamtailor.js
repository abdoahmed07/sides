// Reads and fills in a Teamtailor application form, from inside the page. It only touches what it knows, says yes to
// nothing but the consent the form can't be sent without, and never answers a question for me.
(function () {
  "use strict";
  const form = () => document.getElementById("job-application-form");
  const field = (name) => form()?.elements[`candidate[${name}]`];
  const wait = (ms) => new Promise((done) => setTimeout(done, ms));
  const clean = (s) => (s || "").replace(/\s+/g, " ").trim();

  // The words of a label, without the star and the hidden "Required".
  function words(el, leaveOut = "") {
    if (!el) return "";
    const copy = el.cloneNode(true);
    copy.querySelectorAll(`sup, .sr-only, button, svg, script, template${leaveOut}`).forEach((x) => x.remove());
    return clean(copy.textContent);
  }
  const labelOf = (el) => (el.id && form().querySelector(`label[for="${CSS.escape(el.id)}"]`)) || el.closest("label");
  const headingOf = (el) => el.closest("fieldset")?.querySelector(":scope > legend") || labelOf(el) || el.closest("[id^=id_]")?.querySelector("label, legend");
  const starred = (el) => !!el?.querySelector("[data-asterisk]");
  const isRequired = (el) => el.required || el.getAttribute("aria-required") === "true" || starred(headingOf(el));

  const KIND = { boolean: "YesNo", choice: "Choice", choices: "Choices", text: "Text", number: "Number", range: "Number", date: "Date" };

  // The company's own questions. All the fields of one question share a number in their name.
  function questions() {
    const groups = new Map();
    for (const el of form().elements) {
      const m = /^candidate\[answers_attributes\]\[(\d+)\]\[([a-z_]+)\]/.exec(el.name);
      if (!m) continue;
      if (!groups.has(m[1])) groups.set(m[1], { id: "", part: null, els: [] });
      const g = groups.get(m[1]);
      if (m[2] === "question_id") g.id = el.value;
      else if (m[2] !== "picked_question_id" && m[2] !== "id") { g.part ||= m[2]; g.els.push(el); }
    }
    const own = [...groups.values()].filter((g) => g.id).map((g) => {
      // The one I can see comes first: a checkbox has a hidden twin with the same name.
      const els = g.els.filter((el) => el.type !== "hidden");
      const el = els[0] || g.els[0];
      const head = el && headingOf(el);
      const pick = els.filter((e) => e.type === "radio" || e.type === "checkbox");
      return {
        id: g.id, els, pick,
        title: words(head, ", div") || words(head), text: head ? [...head.querySelectorAll("div")].map((d) => words(d)).join(" ").trim() : "",
        kind: (el && KIND[g.part]) || "Other", required: !!el && els.some(isRequired),
        long: el?.tagName === "TEXTAREA", options: g.part === "boolean" ? [] : pick.map((e) => words(labelOf(e))),
        // Until these are answered, the rest of the form is locked.
        first: !!el?.closest('[data-careersite--form-target~="qualifyingAnswers"]'),
      };
    });
    return [...own, ...places()];
  }

  // Which office, and my address. They aren't the company's own questions, but I answer them the same way.
  // The address only counts when the form can't be sent without it: where I live isn't for everyone.
  const isOffice = (el) => el.name === "candidate[location_ids][]" && el.type === "checkbox";
  const isAddress = (el) => el.name === "candidate[location][query]";
  function places() {
    const all = [...form().elements], offices = all.filter(isOffice), address = all.find(isAddress), q = { text: "", long: false, first: false };
    const list = [];
    if (offices.length) list.push({ ...q, id: "offices", els: offices, pick: offices, title: "Which of these places would you work in?", kind: "Choices", required: offices.some(isRequired), options: offices.map((e) => words(labelOf(e))) });
    if (address && isRequired(address)) list.push({ ...q, id: "address", els: [address], pick: [], title: "What's your address?", text: "Street and number, postcode and city. It only goes to companies whose form can't be sent without it.", kind: "Text", required: true, options: [] });
    return list;
  }

  // Everything else that has to be filled in and that I don't know what it is.
  const KNOWN = /^candidate\[(first_name|last_name|email|phone|resume_remote_url|consent_given|answers_attributes)\]|\[cover_letter\]$|^commit$/;

  function read() {
    if (!form()) return { open: false, robotCheck: false, letter: false, questions: [], unknown: [] };
    // Some forms ask the browser if a program is driving it, or show a puzzle. Those are for me to send.
    const robotCheck = !!(form().querySelector('[data-careersite--form-target~="deviceSignals"]') ||
      document.querySelector('iframe[src*="captcha" i], iframe[src*="challenges.cloudflare" i], .g-recaptcha, .h-captcha, .cf-turnstile, [data-sitekey]'));
    const unknown = [...form().elements].filter((el) => el.name && el.type !== "hidden" && !KNOWN.test(el.name) && !isOffice(el) && !isAddress(el) && isRequired(el))
      .map((el) => words(headingOf(el)) || el.name);
    return {
      open: true, robotCheck, title: clean(document.querySelector("h1")?.textContent), letter: !!field("job_applications_attributes][0][cover_letter"), unknown: [...new Set(unknown)],
      questions: questions().map(({ els, pick, ...q }) => q),
    };
  }

  // Fields only notice a value that's set the browser's own way, followed by the events typing gives.
  function put(el, value) {
    const proto = el.tagName === "TEXTAREA" ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
    Object.getOwnPropertyDescriptor(proto, "value").set.call(el, value);
  }

  function type(el, value) {
    put(el, value);
    for (const e of ["input", "change", "blur"]) el.dispatchEvent(new Event(e, { bubbles: true }));
  }
  // Some lists are menus, with the boxes hidden behind them. Picking from the menu keeps what the form shows right.
  function tick(el, on = true) {
    if (!el || el.checked === on) return;
    el.closest('[data-controller~="forms--inputs--choice"]')?.querySelector(`[role^="menuitem"][data-value="${CSS.escape(el.value)}"]`)?.click();
    if (el.checked !== on) el.click();
  }

  async function until(ok, seconds) {
    for (let i = 0; i < seconds * 5; i++) {
      const r = ok();
      if (r) return r;
      await wait(200);
    }
  }

  // An address has to be picked from the list the form shows while typing. It's only taken when it's the street, the
  // number and the city I wrote. Otherwise the field stays empty, and the form is mine to send.
  const parts = (s) => s.normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLowerCase().replace(/\b\d{3} ?\d{2}\b|\blgh\.? ?\d+|\b(sverige|sweden)\b/g, " ").split(/[\s,]+/).filter(Boolean);
  const located = () => ["address", "city", "country"].some((k) => field(`location][${k}`)?.value);
  async function pickAddress(el, text) {
    const options = () => [...(el.closest('[data-controller~="forms--inputs--location"]')?.querySelectorAll("[role=option][data-place-id]") || [])];
    put(el, text);
    el.dispatchEvent(new Event("input", { bubbles: true }));
    await until(() => options().length, 8);
    const right = options().find((o) => { const has = parts(o.dataset.description || ""); return parts(text).every((p) => has.includes(p)); });
    if (!right) return;
    right.click();
    await until(located, 6);
  }

  function answer(q, a) {
    if (q.id === "address") return pickAddress(q.els[0], a);
    if (q.kind === "YesNo") return tick(q.pick.find((e) => e.value === (a === "yes" ? "true" : "false")));
    if (q.kind === "Choice") return tick(q.pick[q.options.indexOf(a)]);
    if (q.kind === "Choices") return a.split("\n").forEach((o) => tick(q.pick[q.options.indexOf(o)]));
    q.els.filter((e) => e.type !== "file").forEach((e) => type(e, a));
  }

  /** Fills in the form. Returns what's still empty but has to be there. */
  async function fill(d) {
    const no = [...document.querySelectorAll("button")].find((b) => /decline all|avvisa alla|neka alla|avböj alla/i.test(b.textContent) && b.offsetParent);
    if (no) { no.click(); await wait(300); }
    const has = (q) => d.answers[q.id] != null && d.answers[q.id] !== "";
    for (const q of questions().filter((q) => q.first && has(q))) { answer(q, d.answers[q.id]); await wait(150); }
    for (const [name, value] of Object.entries({ first_name: d.first, last_name: d.last, email: d.email, phone: d.phone }))
      if (field(name) && value) type(field(name), value);
    const letter = field("job_applications_attributes][0][cover_letter");
    if (letter && d.letter) type(letter, d.letter);
    for (const q of questions().filter((q) => !q.first && has(q))) {
      // Looking up the address would tell the company where I live, so not when I only want to see the form.
      if (d.show && q.id === "address") put(q.els[0], d.answers[q.id]);
      else await answer(q, d.answers[q.id]);
    }
    // Yes to the one thing the form needs. No to emails about other jobs, and to text messages.
    for (const el of form().elements) {
      if (el.type !== "checkbox" || !/^candidate\[consent_given/.test(el.name)) continue;
      tick(el, el.name === "candidate[consent_given]");
    }
    await wait(300);
    return missing(d.show);
  }

  function missing(show) {
    const empty = questions().filter((q) => q.required && !(q.id === "address" ? show || located() : q.pick.length ? q.pick.some((e) => e.checked) : q.els.some((e) => e.value.trim()))).map((q) => q.title);
    for (const name of ["first_name", "last_name", "email", "phone"]) if (field(name) && isRequired(field(name)) && !field(name).value.trim()) empty.push(name);
    return empty;
  }

  // The CV goes up by the page's own code. When it's done, the address of the file is in a hidden field.
  const cvUp = () => !!form()?.querySelector('input:not([type=file])[name="candidate[resume_remote_url]"]')?.value;
  const cvField = () => form()?.querySelector('input[type=file][id="candidate_resume_remote_url"]');

  const THANKS = /\b(tack|thanks?|takk|kiitos)\b|(ansökan|application).{0,40}(mottagen|skickad|inskickad|received|submitted|sent)|(mottagit|received) .{0,20}(ansökan|application)/i;
  let answered = null;
  document.addEventListener("turbo:submit-end", (e) => {
    const r = e.detail.fetchResponse?.response;
    answered = { ok: !!e.detail.success, status: r?.status || 0 };
  });

  // A real error class, not one that only has the word in it, like "[&>.field-with-errors]:w-auto".
  const isError = (e) => e.matches('[aria-invalid="true"], [role=alert]') || [...e.classList].some((c) => /error/i.test(c) && !/[[:&]/.test(c));

  /**
   * Presses the form's own button and waits for the page after it. A slow site gets a minute and a half.
   * "refused" is only true when the company's site said no, or when nothing was sent. If it's slow or unclear, I have to look.
   */
  async function send(seconds = 90) {
    answered = null;
    const left = form();
    if (!left.noValidate && !left.checkValidity()) {
      const bad = [...left.elements].filter((e) => e.willValidate && !e.checkValidity()).map((e) => words(headingOf(e)) || e.name);
      return { gone: false, status: 0, thanks: false, refused: true, errors: [...new Set(bad)].slice(0, 5) };
    }
    left.querySelector('[type=submit][name="commit"]').click();
    for (let i = 0, since = 0; i < seconds * 2 && since < 10; i++) {
      await wait(500);
      if (form() !== left || (answered && !answered.ok)) break;
      if (answered) since++; // it said ok but the page stays the same, so there's nothing more to wait for
    }
    await wait(1500);
    const f = form();
    const errors = f ? [...f.querySelectorAll('[class*="error" i], [aria-invalid="true"], [role=alert]')].filter((e) => e.offsetParent && isError(e)).map((e) => words(e) || words(headingOf(e))).filter(Boolean) : [];
    return { gone: !f, status: answered?.status || 0, refused: !!answered && !answered.ok, thanks: !f && answered?.ok !== false && THANKS.test(clean((document.querySelector("turbo-frame#application_form") || document.body).textContent)), errors: [...new Set(errors)].slice(0, 5) };
  }

  // Where the form is on the page, with some room around it. For the picture, so long texts are shown whole.
  function box() {
    for (const el of form().querySelectorAll("textarea")) el.style.height = `${el.scrollHeight + 4}px`;
    const r = form().getBoundingClientRect(), room = 24;
    return { x: Math.max(0, r.left + scrollX - room), y: Math.max(0, r.top + scrollY - room), width: r.width + 2 * room, height: r.height + 2 * room };
  }

  window.jobForm = { read, fill, missing, cvUp, cvField, box, send };
})();
