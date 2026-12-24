/**
 * Recite with a Quran model instead of the phone's recognition: the one on the Mac (model-speech.ts) or the one on the
 * phone itself (phone-speech.ts). To the recite screen it looks just like WebSpeech: each phrase between two pauses
 * (mic.ts) is one session, with live looks while you recite and the whole phrase at the pause. What the model heard,
 * letter by letter, comes along with its text, for a FrameHearing (frames.ts) to follow.
 */
import { Mic } from "./mic";
import type { SpeechHandlers } from "./webspeech";

export abstract class MicSpeech {
  private mic: Mic | null = null;
  protected plain = false;
  /** Reciting in one long flow, how much of a phrase the next one repeats (seconds; mic.ts's own if undefined). */
  protected overlap?: number;
  /** Whether results still count (not after `detach`). */
  protected live = false;
  /** You stopped it yourself. */
  private stopped = false;
  /** Checks run one at a time, in order. */
  private chain: Promise<void> = Promise.resolve();
  protected busy = 0;

  constructor(protected h: SpeechHandlers) {}

  /** Whether to use the microphone as it is, without the phone's filter for calls (mic.ts). */
  protected abstract plainMic(): boolean;
  /**
   * The phrase so far, a few times a second while it's being said. `stopping`: your voice has just stopped; `silent`: how
   * long before its end that was (seconds).
   */
  protected abstract guess(audio: Float32Array, stopping: boolean, silent: number): void;
  /**
   * A phrase ended at a pause (or because you `stopped`), said from `voice[0]` to `voice[1]` seconds since the microphone
   * started. `shared`: how much of its start and end the phrases before and after have, too (mic.ts). `silent`: as above.
   */
  protected abstract part(audio: Float32Array, stopped: boolean, voice: [from: number, to: number], shared: [start: number, end: number], silent: number): void;

  start() {
    this.live = true;
    this.stopped = false;
    this.plain = this.plainMic();
    const m = new Mic(
      {
        onLevel: (l) => {
          this.h.onLevel?.(l);
          if (l > 0.15) this.h.onActivity?.();
        },
        onPartial: (audio, stopping, silent) => this.guess(audio, stopping, silent),
        onPart: (audio, stopped, voice, shared, silent) => this.part(audio, stopped, voice, shared, silent),
        // (What you'd said by then still counts.)
        onTaken: () => void this.letGo().then(() => this.live && !this.stopped && this.h.onError("interrupted")),
      },
      this.plain,
      this.overlap,
    );
    this.mic = m;
    m.start().then(
      () => {
        if (this.mic !== m) return;
        this.h.onTrace?.("started", this.plain ? "plain" : "filtered");
        this.h.onStart?.();
      },
      (e: Error) => {
        if (this.mic !== m) return;
        this.mic = null;
        this.live = false;
        this.h.onTrace?.("mic-failed", e.name);
        this.h.onError(e.name === "NotAllowedError" ? "blocked" : "no-mic");
      },
    );
  }

  protected run(check: () => Promise<void>) {
    this.busy++;
    this.chain = this.chain
      .then(check)
      .catch((e: Error) => this.h.onTrace?.("model-error", e.message))
      .finally(() => this.busy--);
  }

  /**
   * Stops listening; resolves once what you said last has been checked. `start` again goes on with the
   * same checks in order, so nothing said before the pause is lost.
   */
  async stop() {
    this.stopped = true;
    await this.letGo();
  }

  private async letGo() {
    const m = this.mic;
    this.mic = null;
    m?.stop();
    await this.chain;
  }

  /** Whether the phone gives it no sound for now. */
  get muted(): boolean {
    return this.mic?.muted ?? false;
  }

  /** Lets it go at once: nothing more from it counts. */
  detach() {
    this.live = false;
    this.mic?.stop();
    this.mic = null;
  }
}

/** Quiet added after your last word when you stop, as at a pause (seconds): the model then hears the word to its end. */
export const QUIET_S = 0.3;

/** A phrase, with that quiet after it. */
export function thenQuiet(audio: Float32Array, rate: number): Float32Array {
  const out = new Float32Array(audio.length + QUIET_S * rate);
  out.set(audio);
  return out;
}
