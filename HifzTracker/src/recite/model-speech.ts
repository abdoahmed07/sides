/**
 * Recite with the Quran model on the Mac instead of the phone's recognition (the dashboard edition:
 * recognizer.ts). To the recite screen it looks just like WebSpeech: each phrase between two pauses
 * (mic.ts) is one session, with live looks while you recite and the whole phrase at the pause. What the
 * model heard, letter by letter, comes along with its text, for a FrameHearing (frames.ts) to follow.
 */
import { meterFits } from "./level";
import { Mic, RATE } from "./mic";
import { hear, secondOpinion } from "./recognizer";
import type { SpeechHandlers } from "./webspeech";

/**
 * A live look hears only the last seconds of the phrase so far: the words before were shown by the looks
 * before, and the model takes longer the more it hears (3 s of audio: a quarter of a second, 12 s: one; twice that
 * when the Mac is on battery).
 */
const LOOK_S = 3;
/** How long a phrase's mistakes wait for Whisper's say before they show anyway (it takes 0.7 s, at most 1.4 s). */
const WHISPER_WAIT_MS = 1500;
/** Quiet added after your last word when you stop, as at a pause: the model then hears the word to its end. */
const QUIET_S = 0.3;

/**
 * A test (from 13 December 2026): on a phone, every other recitation uses the microphone without the phone's filter
 * for calls. Which one it was is kept with each phrase's sound (see /api/hear), to find out which hears you better.
 */
function plainTurn(): boolean {
  // (Where the level meter fits is a computer.)
  if (meterFits()) return false;
  try {
    const plain = localStorage.getItem("hifz:lastMic") !== "plain";
    localStorage.setItem("hifz:lastMic", plain ? "plain" : "filtered");
    return plain;
  } catch {
    return false;
  }
}

export class ModelSpeech {
  private mic: Mic | null = null;
  private plain = false;
  /** Whether results still count (not after `detach`). */
  private live = false;
  /** Checks run one at a time, in order. */
  private chain: Promise<void> = Promise.resolve();
  private busy = 0;
  /** The phrase being said: a live guess for a phrase that has already ended is dropped. */
  private phrase = 0;
  /** Whisper's second opinions still on their way (waited for when you stop, so the result has them). */
  private seconds: Promise<unknown> = Promise.resolve();

  constructor(private h: SpeechHandlers) {}

  start() {
    this.live = true;
    this.plain = plainTurn();
    const m = new Mic(
      {
        onLevel: (l) => l > 0.15 && this.h.onActivity?.(),
        onPartial: (audio, stopping) => this.guess(audio, stopping),
        onPart: (audio, stopped, voice) => this.part(audio, stopped, voice),
      },
      this.plain,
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

  /** A live guess while you recite, only when the model is free, so it never falls behind. */
  private guess(audio: Float32Array, stopping: boolean) {
    if (this.busy > (stopping ? 1 : 0)) return;
    const n = this.phrase;
    this.run(async () => {
      // Not started before the phrase ended: no need, the whole phrase is checked next.
      if (n !== this.phrase) return;
      const { text, frames } = await hear(audio.slice(-LOOK_S * RATE));
      // Already on its way when the phrase ended, it still shows (the whole phrase is checked right after).
      if (this.live) this.h.onText(text, false, frames);
    });
  }

  /**
   * A phrase ended at a pause (or you stopped): what was heard in all of it, and the session ends. Whisper hears the phrase
   * too, on the graphics chip alongside the letter model: its text comes a little later and can only turn
   * flagged words right (other voices in the room confuse each model in different places).
   */
  private part(audio: Float32Array, stopped: boolean, voice: [from: number, to: number]) {
    this.phrase++;
    if (stopped) {
      const padded = new Float32Array(audio.length + QUIET_S * RATE);
      padded.set(audio);
      audio = padded;
    }
    const second = secondOpinion(audio).catch(() => null);
    // You stopped: a quick look at the end first, so your last words show at once. The whole phrase takes
    // the model longer (a second for 10 s).
    if (stopped)
      this.run(async () => {
        const { text, frames } = await hear(audio.slice(-LOOK_S * RATE));
        if (this.live) this.h.onText(text, false, frames);
      });
    this.run(async () => {
      const { text, frames } = await hear(audio, this.plain ? "plain" : "filtered");
      if (!this.live) return;
      this.h.onTrace?.("heard", text);
      const rescue = this.h.onText(text, true, frames && { ...frames, voice });
      this.h.onSessionEnd?.();
      if (typeof rescue !== "function") return;
      // The phrase's mistakes show once Whisper has had its say (even if it heard nothing), or if it's slow.
      const slow = setTimeout(() => this.live && rescue(""), WHISPER_WAIT_MS);
      const done = second.then((t) => {
        clearTimeout(slow);
        if (!this.live) return;
        if (t) this.h.onTrace?.("second-opinion", t);
        rescue(t ?? "");
      });
      this.seconds = Promise.all([this.seconds, done]);
    });
  }

  private run(check: () => Promise<void>) {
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
    const m = this.mic;
    this.mic = null;
    m?.stop();
    await this.chain;
    await this.seconds;
  }

  /** Lets it go at once: nothing more from it counts. */
  detach() {
    this.live = false;
    this.mic?.stop();
    this.mic = null;
  }
}
