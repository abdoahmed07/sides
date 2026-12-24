/**
 * Microphone for Recite and check: 16 kHz mono audio, split into parts at the
 * natural pauses (breaths between ayahs). Each finished part goes to
 * `onPart`; while a part is still going, `onPartial` gets it a few times a
 * second so words can appear before you pause.
 */
import { levelOf } from "./level";

export const RATE = 16000;

/**
 * Pause length that ends a part (a breath between ayahs or at a pause sign).
 */
export const PAUSE_S = 0.6;
/**
 * The voice stopping this long is probably a pause: the part so far is offered for a check straight
 * away, so it may be done by the time the part ends (and needn't be checked again then).
 */
const STOPPING_S = 0.25;
/**
 * Reciting in one long flow, a part this long ends at the next short breath (STOPPING_S) instead of
 * waiting for a real pause: its words are checked sooner, and every live look at a growing part takes
 * longer.
 */
const SOFT_MAX_S = 6;
/** The longest part, cut mid-flow if you don't even breathe (the overlap keeps the word at the cut). */
const MAX_PART_S = 12;
/** How often the part so far is offered for a live preview (skipped while the model is busy). */
const PARTIAL_EVERY_S = 0.3;
/**
 * How loud a voice has to be (well over the background, too): a quiet one where the room can be heard, as its
 * breaths and rustling aren't your voice. Phones filter out nearly everything that isn't a voice: where the
 * background is next to nothing, a murmur is enough.
 */
const QUIET = 0.006;
const MURMUR = 0.003;
/**
 * Without the phone's filter for calls (`plain`) the sound comes in much quieter. It's turned up until your voice is
 * about this loud, at most this many times, so the rest here works the same with both. It follows the loudest
 * moment of late: at once when you get louder, slowly (half in 5 s) when you get quieter.
 */
const LOUD = 0.1;
const MOST = 60;
const HALF_S = 5;
/** Audio kept from just before the voice starts, so the soft start of the first word isn't cut off. */
const PRE_ROLL_S = 0.4;
/** The end of a part cut mid-flow is repeated at the start of the next, so a word at the cut isn't lost (a long one takes over a second). */
const OVERLAP_S = 1.5;

export type MicHandlers = {
  /**
   * `stopped`: it ended because you stopped (right after your last word, not at a pause). `voice`: when your
   * voice began and ended in it, in seconds since the microphone started. `shared`: cut mid-flow, how much of its
   * start was the end of the part before, and how much of its end begins the next one (seconds; 0 at a pause).
   * `silent`: how long before its end your voice stopped (seconds).
   */
  onPart: (audio: Float32Array, stopped: boolean, voice: [from: number, to: number], shared: [start: number, end: number], silent: number) => void;
  /** `stopping`: the voice has just stopped (probably a pause: this one may be the part's last check). `silent`: as above. */
  onPartial: (audio: Float32Array, stopping: boolean, silent: number) => void;
  /** Something else took the microphone for good (a call, another app). */
  onTaken?: () => void;
  /** 0–1, for a level meter. */
  onLevel?: (level: number) => void;
};

/**
 * To 16 kHz. Each output sample is the average of the input samples it
 * covers: a simple low-pass filter, so downsampling (48 kHz on most phones)
 * doesn't add the distortion that confuses the speech model.
 */
function resample(input: Float32Array, from: number): Float32Array {
  if (from === RATE) return input;
  const ratio = from / RATE;
  const out = new Float32Array(Math.floor(input.length / ratio));
  for (let i = 0; i < out.length; i++) {
    const a = i * ratio;
    const b = Math.min(input.length, (i + 1) * ratio);
    let sum = 0;
    let n = 0;
    for (let k = Math.floor(a); k < b; k++) {
      sum += input[k];
      n++;
    }
    out[i] = n ? sum / n : 0;
  }
  return out;
}

export function concat(chunks: Float32Array[]): Float32Array {
  const out = new Float32Array(chunks.reduce((s, c) => s + c.length, 0));
  let o = 0;
  for (const c of chunks) {
    out.set(c, o);
    o += c.length;
  }
  return out;
}

/**
 * Collects microphone samples on the browser's audio thread and hands them over in blocks.
 * The page's own thread can be busy (drawing, a slow phone); messages wait in line there, so no
 * sound is lost, unlike the older ScriptProcessor, which drops audio whenever the page is busy.
 */
const TAP = `
class HifzTap extends AudioWorkletProcessor {
  constructor() { super(); this.buf = new Float32Array(4096); this.n = 0; }
  process(inputs) {
    const ch = inputs[0] && inputs[0][0];
    if (ch) for (let i = 0; i < ch.length; i++) {
      this.buf[this.n++] = ch[i];
      if (this.n === this.buf.length) {
        this.port.postMessage(this.buf, [this.buf.buffer]);
        this.buf = new Float32Array(4096);
        this.n = 0;
      }
    }
    return true;
  }
}
registerProcessor("hifz-tap", HifzTap);
`;

export class Mic {
  private stream: MediaStream | null = null;
  private ctx: AudioContext | null = null;
  private node: AudioNode | null = null;
  private part: Float32Array[] = [];
  private partSamples = 0;
  private silentSamples = 0;
  private speaking = false;
  private sincePartial = 0;
  /** Whether the part so far was offered since the voice last stopped. */
  private offeredAtStop = false;
  private floor = 0.01;
  private preRoll: Float32Array[] = [];
  private preRollSamples = 0;
  private tail: Float32Array | null = null;
  /** How much of this part's start was the end of the one before (seconds). */
  private repeated = 0;
  /** Samples heard so far (the microphone's clock), and when the voice began and last sounded in this part. */
  private clock = 0;
  private voiceFrom = 0;
  private voiceTo = 0;
  private loudest = LOUD / 20;

  /**
   * `plain`: the sound as the microphone hears it. Otherwise the phone filters it as for a call, which takes out a
   * room full of people, and with a quiet voice some of its soft letters too. `overlap`: see OVERLAP_S.
   */
  constructor(
    private h: MicHandlers,
    private plain = false,
    private overlap = OVERLAP_S,
  ) {}

  /**
   * Call straight from the tap on "Start": the audio engine is created before
   * anything is awaited, because phones (iPhone especially) keep an audio
   * engine paused unless it starts from a tap, and then it hears only silence.
   */
  async start() {
    const Ctx = window.AudioContext ?? (window as unknown as { webkitAudioContext: typeof AudioContext }).webkitAudioContext;
    // The device's own sample rate (asking phones for 16 kHz is unreliable); we convert to 16 kHz ourselves.
    const ctx = new Ctx();
    this.ctx = ctx;
    const resumed = ctx.resume().catch(() => {});
    try {
      this.stream = await navigator.mediaDevices.getUserMedia({
        audio: { channelCount: 1, echoCancellation: !this.plain, noiseSuppression: !this.plain, autoGainControl: !this.plain },
      });
    } catch (e) {
      void ctx.close();
      this.ctx = null;
      throw e;
    }
    for (const t of this.stream.getTracks()) t.onended = () => this.h.onTaken?.();
    await resumed;
    if (ctx.state !== "running") await ctx.resume().catch(() => {});
    let src: AudioNode = ctx.createMediaStreamSource(this.stream);
    if (this.plain)
      // A hand on the phone rumbles, below any voice: the phone's filter takes that out, so without it we do (one
      // after another, they cut steeply enough).
      for (let i = 0; i < 2; i++) {
        const rumble = ctx.createBiquadFilter();
        rumble.type = "highpass";
        rumble.frequency.value = 80;
        src = src.connect(rumble);
      }
    this.node = (await this.tap(ctx)) ?? this.scriptProcessor(ctx);
    src.connect(this.node);
    // Connected to the output so the browser keeps it running; it outputs silence.
    this.node.connect(ctx.destination);
    // iPhone can pause the engine when a call or another app takes the audio; pick up again.
    ctx.onstatechange = () => {
      if (ctx.state === "suspended" || (ctx.state as string) === "interrupted") void ctx.resume().catch(() => {});
    };
  }

  /** The audio-thread tap (all current browsers, iPhone since iOS 14.5); null if it can't start. */
  private async tap(ctx: AudioContext): Promise<AudioNode | null> {
    if (!ctx.audioWorklet || typeof AudioWorkletNode === "undefined") return null;
    const url = URL.createObjectURL(new Blob([TAP], { type: "text/javascript" }));
    try {
      await ctx.audioWorklet.addModule(url);
      const node = new AudioWorkletNode(ctx, "hifz-tap", { channelCount: 1, channelCountMode: "explicit" });
      node.port.onmessage = (e: MessageEvent<Float32Array>) => this.feed(resample(e.data, ctx.sampleRate));
      return node;
    } catch {
      return null;
    } finally {
      URL.revokeObjectURL(url);
    }
  }

  /** Fallback for old browsers: works everywhere, but runs on the page's thread. */
  private scriptProcessor(ctx: AudioContext): AudioNode {
    const node = ctx.createScriptProcessor(4096, 1, 1);
    node.onaudioprocess = (e) => this.feed(resample(new Float32Array(e.inputBuffer.getChannelData(0)), ctx.sampleRate));
    return node;
  }

  /** Whether sound is actually arriving (for the on-screen check). */
  get running(): boolean {
    return this.ctx?.state === "running";
  }

  /** Whether the phone gives it no sound for now (during a call, say). */
  get muted(): boolean {
    return this.stream?.getAudioTracks().some((t) => t.muted) ?? false;
  }

  private feed(frame: Float32Array) {
    let sum = 0;
    for (const v of frame) sum += v * v;
    let rms = Math.sqrt(sum / frame.length);
    if (this.plain) {
      this.loudest = Math.max(rms, this.loudest * 0.5 ** (frame.length / RATE / HALF_S));
      const up = Math.min(MOST, LOUD / this.loudest);
      frame = frame.map((v) => Math.max(-1, Math.min(1, v * up)));
      rms *= up;
    }
    // (Turned up, your breaths come through as well: they're well under your voice.)
    const voice = rms > Math.max(this.floor * 2.5, this.plain ? LOUD / 10 : Math.min(QUIET, Math.max(MURMUR, this.floor * 10)));
    // Learn the background noise level only in the quiet moments, so a quiet room and a
    // noisy one both work, and a long stretch of reciting never starts to count as "silence".
    if (!voice) this.floor = rms < this.floor ? rms : this.floor * 0.98 + rms * 0.02;
    this.h.onLevel?.(levelOf(rms));
    this.clock += frame.length;

    if (!this.speaking && !voice) {
      this.preRoll.push(frame);
      this.preRollSamples += frame.length;
      while (this.preRoll.length > 1 && this.preRollSamples - this.preRoll[0].length >= PRE_ROLL_S * RATE)
        this.preRollSamples -= this.preRoll.shift()!.length;
      return;
    }
    if (!this.speaking) {
      // A new part: the end of the previous one (if it just ended), then the moment before the voice.
      this.speaking = true;
      this.voiceFrom = this.clock - frame.length;
      if (this.tail) this.part.push(this.tail);
      this.repeated = (this.tail?.length ?? 0) / RATE;
      this.part.push(...this.preRoll);
      this.partSamples = this.part.reduce((n, c) => n + c.length, 0);
      this.tail = null;
      this.preRoll = [];
      this.preRollSamples = 0;
    }
    this.part.push(frame);
    this.partSamples += frame.length;
    this.silentSamples = voice ? 0 : this.silentSamples + frame.length;
    if (voice) {
      this.offeredAtStop = false;
      this.voiceTo = this.clock;
    }
    this.sincePartial += frame.length;

    if (
      this.silentSamples >= PAUSE_S * RATE ||
      this.partSamples >= MAX_PART_S * RATE ||
      (this.partSamples >= SOFT_MAX_S * RATE && this.silentSamples >= STOPPING_S * RATE)
    )
      this.endPart();
    else if (this.sincePartial >= PARTIAL_EVERY_S * RATE || (!this.offeredAtStop && this.silentSamples >= STOPPING_S * RATE)) {
      const stopping = this.silentSamples >= STOPPING_S * RATE;
      if (stopping) this.offeredAtStop = true;
      this.sincePartial = 0;
      this.h.onPartial(concat(this.part), stopping, this.silentSamples / RATE);
    }
  }

  private endPart(stopped = false) {
    const audio = concat(this.part);
    // Keep the end for the next part only when it was cut mid-word (not at a breath or a pause).
    this.tail = !stopped && this.silentSamples < STOPPING_S * RATE ? audio.slice(Math.max(0, audio.length - this.overlap * RATE)) : null;
    if (this.partSamples > 0.3 * RATE)
      this.h.onPart(audio, stopped, [this.voiceFrom / RATE, this.voiceTo / RATE], [this.repeated, (this.tail?.length ?? 0) / RATE], this.silentSamples / RATE);
    this.part = [];
    this.partSamples = 0;
    this.silentSamples = 0;
    this.sincePartial = 0;
    this.offeredAtStop = false;
    this.speaking = false;
  }

  /** Stops listening; whatever was being said is sent as a last part. */
  stop() {
    if (this.speaking) this.endPart(true);
    if (typeof AudioWorkletNode !== "undefined" && this.node instanceof AudioWorkletNode) this.node.port.onmessage = null;
    this.node?.disconnect();
    this.stream?.getTracks().forEach((t) => t.stop());
    void this.ctx?.close();
    this.node = null;
    this.stream = null;
    this.ctx = null;
  }
}
