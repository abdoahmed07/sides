/**
 * Sharing recitations, to make Recite hear everyone better. Only from people who said yes: the app asks once
 * (components/Share.tsx), and Settings changes the answer. While they recite with the phone's own model, phrases go to
 * the app's database (supabase/recitations.sql) under a random number made at that yes: no name, no email, no account.
 * Taking the yes back deletes them. Until that file has been run in Supabase, nobody is asked.
 */
import { MINE } from "@/me/edition";
import { earFits } from "./ear";
import { pack } from "./pack";
import type { Recording } from "./record";

const DATABASE = process.env.NEXT_PUBLIC_SUPABASE_URL ?? "";
const KEY = process.env.NEXT_PUBLIC_SUPABASE_ANON_KEY ?? "";

/** What they answered: yes, since when and as which number, or no. */
type Answer = { who: string; since: string } | { no: string };
const ANSWER = "hifz:share";

function answer(): Answer | null {
  try {
    return JSON.parse(localStorage.getItem(ANSWER) ?? "null") as Answer | null;
  } catch {
    return null;
  }
}

const listeners = new Set<() => void>();
export function onAnswer(changed: () => void) {
  listeners.add(changed);
  return () => listeners.delete(changed);
}
function keep(a: Answer) {
  try {
    localStorage.setItem(ANSWER, JSON.stringify(a));
  } catch {
    /* Not kept: asked again another time, and nothing is sent. */
  }
  listeners.forEach((l) => l());
}

/** Whether they share their recitations. Null: they haven't answered yet. */
export function sharing(): boolean | null {
  const a = answer();
  return a && "who" in a;
}

/**
 * One of the database's functions. Not through the sync's client: that would send along who is signed in.
 * (Not there: false, as when there's no room.)
 */
async function call(name: string, body: object = {}): Promise<unknown> {
  const r = await fetch(`${DATABASE}/rest/v1/rpc/${name}`, {
    method: "POST",
    headers: { apikey: KEY, authorization: `Bearer ${KEY}`, "content-type": "application/json" },
    body: JSON.stringify(body),
    // (On a connection that hangs, "Stop and delete them" shouldn't wait for minutes.)
    signal: AbortSignal.timeout(30_000),
  });
  if (r.status === 404) return false;
  if (!r.ok) throw new Error(`${name}: ${r.status}`);
  return r.status === 204 ? null : r.json();
}

let open: Promise<boolean> | null = null;
/**
 * Whether to ask here: this phone can hear you itself (only then is there a sound to share), and the database has room.
 * (The dashboard edition's recordings are on your Mac already.)
 */
export function canShare(): Promise<boolean> {
  if (MINE || !DATABASE || !KEY || !earFits()) return Promise.resolve(false);
  return (open ??= call("hifz_share_open").then(Boolean, () => false));
}

export function startSharing() {
  keep({ who: crypto.randomUUID(), since: new Date().toISOString() });
}

/** No, or no longer: then all they sent is deleted first. Throws when that can't be done now (it's still a yes then). */
export async function stopSharing() {
  const a = answer();
  if (a && "who" in a) {
    clearTimeout(later);
    stopping = true;
    try {
      // (What's on its way first, or it would arrive after the rest is gone.)
      await last;
      await call("hifz_unshare", { p_who: a.who });
    } finally {
      stopping = false;
    }
  }
  keep({ no: new Date().toISOString() });
}

/* ---------------- sending ---------------- */

/** There's little room: of the phrases with nothing in doubt, one in this many is sent. */
const ONE_IN = 5;
/** On a slow connection phrases are left out, not piled up: no more than this many wait. */
const WAITING = 3;

/** The recitation being shared: its name (when it started), and its phrases so far. */
let now = { started: "", phrases: 0, sure: 0 };
let waiting = 0;
let last: Promise<unknown> = Promise.resolve();
let later: ReturnType<typeof setTimeout> | undefined;
let stopping = false;
/** The database takes no more today. */
let full = false;

/** For JSON: 4 letters for every 3 bytes. */
const letters = (bytes: Uint8Array) => btoa(Array.from(bytes, (b) => String.fromCharCode(b)).join(""));

function send(started: string, part: number, about: object, sound?: Float32Array) {
  const a = answer();
  if (!a || !("who" in a) || stopping || full) return;
  const body = { p_who: a.who, p_started: started, p_part: part, p_about: { ...about, agreed: a.since }, p_sound: sound ? letters(pack(sound)) : null };
  waiting++;
  last = last
    .then(() => call("hifz_share", body))
    .then(
      (took) => void (full = !took),
      () => {}, // Offline: this one isn't sent.
    )
    .then(() => void waiting--);
}

/** What goes along with a phrase: what was heard, how much of it the phrases around it have too, and when it was said (seconds). */
export type Phrase = { heard: string; unsure: boolean; shared: [start: number, end: number]; voice: [from: number, to: number] };

/** A phrase of theirs. `at`: the word of the page it brought them to. */
export function sharePhrase(started: string, sound: Float32Array, about: Phrase & { at: number }) {
  if (now.started !== started) now = { started, phrases: 0, sure: 0 };
  now.phrases++;
  if (!about.unsure && now.sure++ % ONE_IN) return;
  if (waiting < WAITING) send(started, now.phrases, about, sound);
}

/** How a recitation went, if phrases of it were shared. Sent once they've stopped correcting it for a moment. */
export function shareResult(rec: Recording) {
  const started = String(rec.meta.date);
  if (now.started !== started) return;
  clearTimeout(later);
  later = setTimeout(() => send(started, 0, { ...rec, events: rec.events.filter(([, kind]) => kind !== "level") }), 2000);
}
