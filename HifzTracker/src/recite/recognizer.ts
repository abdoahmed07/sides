/**
 * The Quran models for the dashboard edition, running on the Mac (see JobSearch/scripts/install-hifz.sh) and
 * reached through this app's own /api/hear: a letter model (scripts/hear-server.mjs), and Whisper for a
 * second opinion.
 */
import type { Frames } from "./frames";

const URL_ = `${process.env.NEXT_PUBLIC_BASE_PATH ?? ""}/api/hear`;

/** Whether the model is running on this Mac. Rejects with the reason if it isn't. */
export async function loadModel(): Promise<void> {
  const r = await fetch(URL_);
  if (!r.ok) throw new Error((await r.text()) || `HTTP ${r.status}`);
}

/** What the model heard: its best letters as text, and how likely each letter is, 60 times a second (null: too short to tell). */
export type Heard = { text: string; frames: Frames | null };

/**
 * 16 kHz mono audio → what the model heard. `final`: a whole phrase, not a live look at one still going, and the
 * microphone it came from (only those are kept for testing models, see /api/hear).
 */
export async function hear(audio: Float32Array, final?: "plain" | "filtered"): Promise<Heard> {
  const r = await fetch(`${URL_}${final ? `?final=${final}` : ""}`, { method: "POST", body: audio as Float32Array<ArrayBuffer> });
  if (!r.ok) throw new Error((await r.text()) || `HTTP ${r.status}`);
  const { text, tokens, lp } = (await r.json()) as { text: string; tokens: string[]; lp: string };
  if (!lp) return { text, frames: null };
  const probs = new Float32Array(Uint8Array.from(atob(lp), (c) => c.charCodeAt(0)).buffer);
  return { text, frames: { lp: probs, frames: probs.length / tokens.length, tokens } };
}

/** Whisper's text for a whole phrase: a second opinion (null: Whisper isn't running). */
export async function secondOpinion(audio: Float32Array): Promise<string | null> {
  const r = await fetch(`${URL_}?whisper=1`, {
    method: "POST",
    body: audio as Float32Array<ArrayBuffer>,
    // Finishing waits for it: a stuck Whisper mustn't hold up your result.
    signal: AbortSignal.timeout(15000),
  });
  return r.ok ? ((await r.json()) as { text: string }).text : null;
}
