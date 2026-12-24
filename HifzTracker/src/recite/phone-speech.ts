/**
 * Recite with the Quran model on the phone itself (ear.ts).
 *
 * The model was taught whole ayahs, and in a phrase with parts of two it may write nothing for one of them. So a phrase
 * is heard in short pieces while you say it (the live looks), and those are joined. If not all of it was right, at
 * the pause it hears the whole phrase at once, and then the words still in doubt on their own: a word heard right in
 * any of these is right (letters.ts). Most phrases need none of that.
 */
import { earTakes, hear, loadEar, MOMENT, NoEar, TOKENS } from "./ear";
import type { Frames } from "./frames";
import { MOMENTS } from "./letters";
import { RATE } from "./mic";
import { MicSpeech, QUIET_S, thenQuiet } from "./mic-speech";

/** A live look hears this much of the phrase so far (seconds). */
const LOOK_S = 4;
/** Near its ends a piece is heard badly (words cut off, and made up): this many moments. */
const EDGE = 12;
/** A word in doubt is heard again in the middle of a piece this long, and then of a longer one (seconds). */
const AGAIN_S = [2, 3];
/**
 * Reciting in one long flow, a phrase is cut after 12 s (mic.ts). The next one repeats this much of it (seconds), so that
 * a word at the cut is whole in one of them: drawn out, one can take over three seconds.
 */
const REPEAT_S = 4;
/** At a pause, no more than this goes to hearing again, however slow the phone (ms). */
const AGAIN_MS = 1500;
/** After a look that heard you stop, at most this much of the phrase is left, and it's silence (seconds: see PAUSE_S, mic.ts). */
const SILENT_S = 0.5;

/** A look at the phrase so far: from which moment, what it heard, and whether your voice had stopped by its end (at `to`, samples). */
type Look = { from: number; frames: Frames; to: number; stopping: boolean };

const momentsIn = (audio: Float32Array) => Math.ceil(audio.length / MOMENT);

/**
 * Looks at a phrase as one: each moment as heard by the look it's furthest from the ends of. (Where none was, it's a pause.)
 * `silent`: how long before its end your voice stopped (seconds).
 */
export function join(looks: Pick<Look, "from" | "frames">[], moments: number, silent = 0): Frames {
  const V = TOKENS.length;
  const lp = new Float32Array(moments * V).fill(-20);
  for (let t = 0; t < moments; t++) lp[t * V] = 0;
  const inside = new Float32Array(moments).fill(-1);
  for (const { from, frames } of looks)
    for (let t = 0; t < frames.frames && from + t < moments; t++) {
      const d = Math.min(from ? t : Infinity, frames.frames - 1 - t);
      if (d <= inside[from + t]) continue;
      inside[from + t] = d;
      lp.set(frames.lp.subarray(t * V, (t + 1) * V), (from + t) * V);
    }
  return { lp, frames: moments, tokens: TOKENS, stopped: moments - silent * MOMENTS };
}

/** Whether the looks at a phrase heard all of it, away from their ends (a slow phone takes fewer of them). */
export function heardAll(looks: Pick<Look, "from" | "frames">[]): boolean {
  let to = 0;
  for (const { from, frames } of looks) {
    if (from && from + EDGE > to) return false;
    to = from + frames.frames - EDGE;
  }
  return true;
}

/** What was heard, as text: the likeliest letter of each moment, once for as long as it's drawn out. */
export function written({ lp, frames, tokens }: Frames): string {
  let text = "";
  let was = 0;
  for (let t = 0; t < frames; t++) {
    const row = lp.subarray(t * tokens.length, (t + 1) * tokens.length);
    let best = 0;
    for (let i = 1; i < row.length; i++) if (row[i] > row[best]) best = i;
    if (best && best !== was) text += tokens[best];
    was = best;
  }
  return text.replaceAll("▁", " ").trim();
}

export class PhoneSpeech extends MicSpeech {
  protected overlap = REPEAT_S;
  /** The looks at the phrase being said. */
  private looks: Look[] = [];
  /** When the next one may be: the phone rests for as long as the last one took. */
  private nextLook = 0;

  /** (The model may still be on its way: what you say is heard once it's here.) */
  start() {
    super.start();
    loadEar().catch((e: Error) => this.noEar(e));
  }

  protected run(check: () => Promise<void>) {
    super.run(() =>
      check().catch((e: Error) => {
        if (e instanceof NoEar) this.noEar(e);
        throw e;
      }),
    );
  }

  /** No model to hear you with after all: listening on is no use. */
  private noEar(e: Error) {
    if (!this.live) return;
    this.detach();
    this.h.onTrace?.("no-model", e.message);
    this.h.onError("no-model");
  }

  protected plainMic(): boolean {
    return false;
  }

  private async look(audio: Float32Array, stopping: boolean): Promise<Look> {
    const from = Math.max(0, Math.ceil((audio.length - LOOK_S * RATE) / MOMENT));
    return { from, frames: await hear(audio.slice(from * MOMENT)), to: audio.length, stopping };
  }

  protected guess(audio: Float32Array, stopping: boolean, silent: number) {
    if (this.busy > (stopping ? 1 : 0) || (!stopping && performance.now() < this.nextLook)) return;
    const { looks } = this;
    this.run(async () => {
      // Not started before the phrase ended: its end is heard next.
      if (looks !== this.looks) return;
      const t0 = performance.now();
      looks.push(await this.look(audio, stopping));
      this.nextLook = 2 * performance.now() - t0;
      this.show({ ...join(looks, momentsIn(audio), silent), going: !stopping });
    });
  }

  private show(f: Frames) {
    if (this.live) this.h.onText(written(f), false, f);
  }

  protected part(audio: Float32Array, stopped: boolean, voice: [from: number, to: number], [before, after]: [start: number, end: number], silent: number) {
    const { looks } = this;
    this.looks = [];
    if (stopped) {
      audio = thenQuiet(audio, RATE);
      silent += QUIET_S;
    }
    this.run(async () => {
      if (!this.live) return;
      const last = looks.at(-1);
      const ended = !stopped && last?.stopping && audio.length - last.to < SILENT_S * RATE;
      if (!ended) looks.push(await this.look(audio, true));
      const f = join(looks, momentsIn(audio), silent);
      // What wasn't heard right in the last seconds before a cut, the next phrase hears again. (The two overlap a little:
      // nothing falls between them.)
      if (before || after) f.whole = [(before / 8) * MOMENTS, after ? f.frames - (after * 3 / 4) * MOMENTS : Infinity];
      if (!ended) this.show(f);
      const until = performance.now() + AGAIN_MS;
      const inTime = (samples: number) => performance.now() + earTakes(samples) < until;
      /** The words not heard right (null: it isn't the page's). */
      const doubts = () => (this.live ? this.h.onDoubts?.(f) : []);
      // (A short phrase's last look was at all of it. At a cut, the last word is heard best after all that came before it.)
      const all = heardAll(looks);
      if (looks.at(-1)!.from && (!all || ((after || doubts()?.length !== 0) && inTime(audio.length)))) f.also = [{ ...(await hear(audio.slice())), stopped: f.stopped }];
      for (const seconds of AGAIN_S)
        for (const { from, to, at } of doubts() ?? []) {
          const half = Math.max((seconds * MOMENTS) / 2, (at[1] - at[0]) / 2 + EDGE);
          const middle = (at[0] + at[1]) / 2;
          const begin = Math.max(0, Math.round(middle - half));
          const piece = audio.slice(begin * MOMENT, Math.round(middle + half) * MOMENT);
          if (inTime(piece.length)) f.again = [...(f.again ?? []), { frames: { ...(await hear(piece)), stopped: f.stopped! - begin }, from, to, begin }];
        }
      if (!this.live) return;
      const text = written(f.also?.[0] ?? f);
      this.h.onTrace?.("heard", text);
      f.voice = voice;
      // (What isn't the page's isn't shared: it may be somebody talking.)
      const left = this.h.onPhrase ? doubts() : null;
      const settled = this.h.onText(text, true, f);
      this.h.onSessionEnd?.();
      if (left) this.h.onPhrase!(audio, { heard: text, unsure: !!(left.length || f.also || f.again), shared: [before, after], voice });
      // (No second opinion here: it's sure at once.)
      settled?.("");
    });
  }
}
