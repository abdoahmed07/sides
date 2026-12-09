/**
 * Recite with the Quran model on the Mac instead of the phone's recognition (the dashboard edition:
 * recognizer.ts). To the recite screen it looks just like WebSpeech, so
 * the same Hearing follows it: each phrase between two pauses (mic.ts) is one session, with live
 * guesses while you recite and its final text at the pause.
 */
import { Mic } from "./mic";
import { transcribe } from "./recognizer";
import type { SpeechHandlers } from "./webspeech";

export class ModelSpeech {
  private mic: Mic | null = null;
  /** Whether results still count (not after `detach`). */
  private live = false;
  /** Checks run one at a time, in order. */
  private chain: Promise<void> = Promise.resolve();
  private busy = 0;
  /** The phrase being said: a live guess for a phrase that has already ended is dropped. */
  private phrase = 0;

  /** `hint`: the words you're expected to say next, so the model leans toward the page's spelling. */
  constructor(
    private h: SpeechHandlers,
    private hint: () => string = () => "",
  ) {}

  /** Whether it's listening, or still checking what was said. */
  get running() {
    return this.mic !== null || this.busy > 0;
  }

  start() {
    this.live = true;
    const m = new Mic({
      onLevel: (l) => l > 0.15 && this.h.onActivity?.(),
      onPartial: (audio, stopping) => this.guess(audio, stopping),
      onPart: (audio) => this.part(audio),
    });
    this.mic = m;
    m.start().then(
      () => {
        if (this.mic !== m) return;
        this.h.onTrace?.("started");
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
      const text = await transcribe(audio, this.hint());
      if (this.live && n === this.phrase) this.h.onText(text, false);
    });
  }

  /** A phrase ended at a pause: its final text, and the session ends. */
  private part(audio: Float32Array) {
    this.phrase++;
    this.run(async () => {
      const text = await transcribe(audio, this.hint());
      if (!this.live) return;
      this.h.onTrace?.("heard", text);
      this.h.onText(text, true);
      this.h.onSessionEnd?.();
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
  }

  /** Lets it go at once: nothing more from it counts. */
  detach() {
    this.live = false;
    this.mic?.stop();
    this.mic = null;
  }
}
