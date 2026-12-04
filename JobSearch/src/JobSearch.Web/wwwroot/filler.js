// The "Fill form" button. It runs on an application page, as a Safari bookmark.
// The server wraps it as javascript:(function (P) { ... })(profile), so P holds
// my details. It fills the fields it recognises, never ticks a box and never
// sends anything. I check the form and press send myself.
(function (P) {
  "use strict";

  var parts = (P.name || "").trim().split(/\s+/);
  var values = {
    first: parts.length > 1 ? parts.slice(0, -1).join(" ") : P.name,
    last: parts.length > 1 ? parts[parts.length - 1] : "",
    name: P.name, email: P.email, phone: P.phone, address: P.address, city: P.city, postal: P.postalCode,
    linkedin: P.linkedIn, github: P.gitHub, website: P.portfolio, salary: P.salary,
  };

  // These two are checked before the skip words, since a salary field says "lön"
  // and "why do you want to work at our company?" says "company".
  var salaryRule = /l(ö|o)n(e?an)?spr(å|a)k|l(ö|o)nekrav|(ö|o)nskad (m(å|a)nads)?l(ö|o)n|l(ö|o)nef(ö|o)rv(ä|a)ntning|salary (expectation|requirement|wish)|expected salary|desired salary/;
  var whyRule = /varf(ö|o)r.{0,60}(intresse|intresserad|s(ö|o)k|vill|ans(ö|o)k|passar|lockar)|vad (lockar|intresserar|motiverar)|why.{0,60}(interest|apply|applying|want|join|this (job|role|position))|what (interests|attracts|motivates) you/;

  // What a field is, from its autocomplete, name, id, label and placeholder.
  // Order matters: the first rule that matches wins.
  var rules = [
    ["first", /given-name|first.?name|f(ö|o)rnamn|tilltalsnamn/],
    ["last", /family-name|last.?name|efternamn|surname/],
    ["email", /e-?mail|e-?post|epost/],
    ["phone", /\btel\b|phone|telefon|mobil/],
    ["linkedin", /linkedin/],
    ["github", /github/],
    ["website", /portfolio|website|webbplats|webbsida|hemsida|personal.?site|homepage|blog|web.?address|webbadress/],
    ["postal", /postal-code|postal|postnummer|post.?nr|zip|postcode/],
    ["city", /address-level2|\bcity\b|\bort\b|postort|bostadsort|hemort|\bstad\b/],
    // After email and website, so "e-postadress" and "web address" don't land here.
    ["address", /street-address|address-line1|street|gatuadress|hemadress|postadress|bostadsadress|\badress\b|\baddress\b/],
    ["name", /full.?name|^name$|\bname\b|\bnamn\b|ditt namn|your name/],
    ["letter", /cover.?letter|personligt brev|motivation|f(ö|o)ljebrev|letter/],
    // A field that only asks for "a link" or "URL" gets the portfolio. It comes
    // after LinkedIn and GitHub, so "LinkedIn URL" still gets the LinkedIn link.
    ["website", /\burl\b|\blinks?\b|l(ä|a)nk(ar)?\b|\bweb\b|\bwebb\b|\bsite\b/],
  ];
  // Fields that mention these are about something else (a company, a reference, salary).
  var skip = /company|f(ö|o)retag|employer|arbetsgivare|referen|referral|salary|l(ö|o)n|search|s(ö|o)k\b|captcha|password|l(ö|o)senord|hear about|h(ö|o)rde (du )?om|hittade|source(?! ?code)|k(ä|a)lla|job (post|ad)|annons|line.?2|adressrad.?2|c\/o/;

  function labelOf(el) {
    var text = "";
    if (el.labels && el.labels.length) text = el.labels[0].innerText;
    if (!text && el.id) {
      var l = document.querySelector('label[for="' + CSS.escape(el.id) + '"]');
      if (l) text = l.innerText;
    }
    return [text, el.getAttribute("aria-label"), el.placeholder, el.name, el.id, el.autocomplete]
      .filter(Boolean).join(" ").toLowerCase();
  }

  function kindOf(el) {
    var hay = labelOf(el);
    if (salaryRule.test(hay)) return "salary";
    if (whyRule.test(hay)) return "why";
    if (skip.test(hay)) return null;
    var auto = (el.autocomplete || "").toLowerCase();
    if (auto === "email") return "email";
    if (auto === "tel") return "phone";
    for (var i = 0; i < rules.length; i++) if (rules[i][1].test(hay)) return rules[i][0];
    if (el.type === "email") return "email";
    if (el.type === "tel") return "phone";
    if (el.type === "url") return "website"; // a web address field with no other clue
    return null;
  }

  // React, Vue and Ember forms only notice a value set through the native
  // setter, followed by input and change events.
  function setValue(el, value) {
    var proto = el.tagName === "TEXTAREA" ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
    Object.getOwnPropertyDescriptor(proto, "value").set.call(el, value);
    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));
    el.style.outline = "2px solid #16a34a";
    el.style.outlineOffset = "1px";
  }

  function visible(el) {
    var r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility !== "hidden";
  }

  var filled = [], letterField = null, cvField = null, whyFields = [];
  var fields = document.querySelectorAll("input, textarea");
  for (var i = 0; i < fields.length; i++) {
    var el = fields[i];
    var type = (el.type || "").toLowerCase();
    if (type === "file") {
      if (!cvField && /cv|resume|resumé|meritf(ö|o)rteckning/.test(labelOf(el))) cvField = el;
      continue;
    }
    if (el.disabled || el.readOnly || !visible(el)) continue;
    if (["hidden", "checkbox", "radio", "submit", "button", "password", "search", "file"].indexOf(type) >= 0) continue;
    var kind = kindOf(el);
    if (!kind) continue;
    if (kind === "letter") { if (el.tagName === "TEXTAREA" && !letterField) letterField = el; continue; }
    if (kind === "why") { if (!el.value.trim()) whyFields.push(el); continue; }
    // A single name field gets the whole name.
    var value = values[kind];
    if (!value || el.value.trim()) continue;
    if (el.tagName === "TEXTAREA") continue;
    setValue(el, value);
    filled.push(kind);
  }

  function banner(text) {
    var old = document.getElementById("jobsearch-banner");
    if (old) old.remove();
    var b = document.createElement("div");
    b.id = "jobsearch-banner";
    b.setAttribute("role", "status");
    b.textContent = text;
    b.style.cssText = "position:fixed;z-index:2147483647;left:50%;top:16px;transform:translateX(-50%);" +
      "max-width:min(560px,calc(100vw - 32px));background:#17171a;color:#fff;padding:12px 18px;" +
      "border-radius:10px;font:15px/1.4 -apple-system,system-ui,sans-serif;box-shadow:0 6px 24px rgba(0,0,0,.3);cursor:pointer";
    b.onclick = function () { b.remove(); };
    document.body.appendChild(b);
    setTimeout(function () { b.remove(); }, 12000);
  }

  function finish(letterDone, whyDone) {
    var msg = filled.length
      ? "Filled " + filled.length + " field" + (filled.length === 1 ? "" : "s") + " (green)."
      : "Found no fields I know on this page.";
    if (letterField) msg += letterDone ? " Pasted your cover letter." : " Paste your cover letter into the letter box with Cmd-V.";
    if (whyFields.length && !whyDone) msg += " Write the short answer on the jobs site and press Copy letter, or answer \"why\" yourself.";
    if (cvField) msg += " Add your CV, then check everything and send.";
    else msg += " Check everything, then send.";
    banner(msg);
    var target = cvField || letterField;
    if (target && target.scrollIntoView) target.scrollIntoView({ block: "center", behavior: "smooth" });
  }

  // The letter and the short answer come from the clipboard: press "Copy letter"
  // on the jobs site first. Its HTML copy carries the short answer in a comment.
  // Safari asks once before a page may read the clipboard.
  function useClipboard(text, html) {
    var why = "";
    var m = /<!--jobsearch:([^>]*)-->/.exec(html || "");
    if (m) { try { why = JSON.parse(decodeURIComponent(m[1])).why || ""; } catch (e) { /* not ours */ } }
    var letterDone = false, whyDone = false;
    var looksLikeLetter = text && text.length > 200 && /^(hej|hello|hi|dear|hejsan)\b/i.test(text.trim());
    if (letterField && !letterField.value.trim() && looksLikeLetter) {
      setValue(letterField, text.trim()); filled.push("letter"); letterDone = true;
    }
    if (why) {
      whyFields.forEach(function (el) { setValue(el, why); filled.push("why"); });
      whyDone = whyFields.length > 0;
    }
    finish(letterDone, whyDone);
  }

  var wantClipboard = (letterField && !letterField.value.trim()) || whyFields.length > 0;
  var clip = navigator.clipboard;
  if (wantClipboard && clip && clip.read) {
    clip.read().then(function (items) {
      var item = items[0];
      if (!item) return finish(false, false);
      var get = function (type) {
        return item.types.indexOf(type) >= 0 ? item.getType(type).then(function (b) { return b.text(); }) : Promise.resolve("");
      };
      return Promise.all([get("text/plain"), get("text/html")]).then(function (t) { useClipboard(t[0], t[1]); });
    }).catch(function () { finish(false, false); });
  } else if (wantClipboard && clip && clip.readText) {
    clip.readText().then(function (text) { useClipboard(text, ""); }, function () { finish(false, false); });
  } else {
    finish(false, false);
  }
})
