/**
 * The phone's own ear: a small Quran model that hears recitation on the device itself (ear-worker.ts), so nothing you
 * say is sent anywhere, it works without the internet once it's here, and in browsers without speech recognition too.
 * It writes letters, for a LetterHearing (letters.ts) to follow. This is the page's side of it: getting it ready, and
 * asking it what it hears.
 */
import { useSyncExternalStore } from "react";
import type { FromEar, ToEar } from "./ear-worker";
import type { Frames } from "./frames";
import { MOMENTS } from "./letters";
import { RATE } from "./mic";

/** The model's tokens: a pause, the letters it writes, and the break between two words. */
export const TOKENS = ["<blk>", ..."ءابتثجحخدذرزسشصضطظعغفقكلمنهوي", "▁"];
/** Audio samples in each of its moments. */
export const MOMENT = RATE / MOMENTS;
/** Too short to hear anything in (samples). */
const LEAST = 0.2 * RATE;

/** There's no model to hear with: it couldn't be fetched or started, or it stopped. */
export class NoEar extends Error {}

export type Ear = {
  /** "off": not asked for yet. */
  state: "off" | "loading" | "ready" | "failed";
  /** How much of the model is here (0 to 1; it comes whole from the browser's cache). */
  part: number;
};

let worker: Worker | null = null;
let ear: Ear = { state: "off", part: 0 };
let ready: Promise<void> | null = null;
let since = 0;
/** How long it takes over a second of sound (ms), on this device. */
let pace = 100;
let nextId = 1;
/** What it hasn't answered yet (0: to get ready). */
const asked = new Map<number, { resolve: (lp: Float32Array) => void; reject: (e: Error) => void }>();
const listeners = new Set<() => void>();
const now = (next: Ear) => {
  ear = next;
  for (const l of listeners) l();
};

/** A tiny program with a 128-bit number in it: the model needs a browser that knows those (iPhone: iOS 16.4). */
const WIDE = Uint8Array.of(0, 97, 115, 109, 1, 0, 0, 0, 1, 5, 1, 96, 0, 1, 123, 3, 2, 1, 0, 10, 10, 1, 8, 0, 65, 0, 253, 15, 253, 98, 11);

/**
 * It takes about 100 MB of memory. A phone that hasn't that much left closes the page, and would each time: so it's noted
 * when it's started, until that has gone well. Still noted the next time, it isn't used for a week.
 */
const STARTED = "hifz:earStarted";
const WEEK_MS = 7 * 24 * 60 * 60 * 1000;
function note(started: boolean) {
  try {
    if (started) localStorage.setItem(STARTED, String(Date.now()));
    else localStorage.removeItem(STARTED);
  } catch {
    /* not kept; fine */
  }
}
function closedThePage(): boolean {
  try {
    return Date.now() - Number(localStorage.getItem(STARTED) ?? 0) < WEEK_MS;
  } catch {
    return false;
  }
}

let fits: boolean | null = null;
/** Whether this browser can run it. */
export function earFits(): boolean {
  if (typeof Worker === "undefined" || typeof WebAssembly === "undefined") return false;
  return (fits ??= !!navigator.mediaDevices && WebAssembly.validate(WIDE) && !closedThePage());
}

/** Gets it ready: fetched the first time (36 MB), after that from the browser's cache. (If that failed, asking again tries again.) */
export function loadEar(): Promise<void> {
  if (ready && ear.state !== "failed") return ready;
  since = Date.now();
  now({ state: "loading", part: 0 });
  worker = start();
  ready = new Promise<void>((resolve, reject) => asked.set(0, { resolve: () => resolve(), reject }));
  // (Whoever needs it is told; nobody may be waiting yet.)
  ready.catch(() => {});
  worker.postMessage({ type: "load" } satisfies ToEar);
  return ready;
}

function start(): Worker {
  const w = new Worker(new URL("./ear-worker.ts", import.meta.url), { type: "module" });
  const answer = (id: number, lp: Float32Array = new Float32Array()) => {
    asked.get(id)?.resolve(lp);
    asked.delete(id);
  };
  /** It's let go, and whoever is waiting for it is told. */
  const gone = (message: string) => {
    note(false);
    w.terminate();
    worker = null;
    now({ state: "failed", part: 0 });
    for (const a of asked.values()) a.reject(new NoEar(message));
    asked.clear();
  };
  w.onmessage = ({ data: m }: MessageEvent<FromEar>) => {
    if (m.type === "heard") answer(m.id, m.lp);
    else if (m.type === "failed") gone(m.message);
    else if (m.type === "ready") {
      note(false);
      pace = m.pace;
      now({ state: "ready", part: 1 });
      answer(0);
    } else {
      now({ state: "loading", part: m.part });
      if (m.part < 1) return;
      note(true);
      // (Closing the page yourself meanwhile, or going to another app, says nothing about its memory.)
      document.addEventListener("visibilitychange", () => note(false), { once: true });
    }
  };
  w.onerror = (e) => gone(e.message || "the worker didn't start");
  return w;
}

/** Slower than this, your words would show seconds after you said them (ms over a second of sound; a recent phone: 50 to 100). */
const TOO_SLOW = 300;

/** How long until it's ready, at the speed it's coming in (ms). On a phone it's too slow on: never. */
export function readyIn(): number {
  if (pace > TOO_SLOW) return Infinity;
  if (ear.part === 1) return 0;
  return ear.part ? ((Date.now() - since) / ear.part) * (1 - ear.part) : Infinity;
}

/** About how long it takes to hear this many samples (ms). */
export const earTakes = (samples: number) => (samples / RATE) * pace;

/** What it hears in 16 kHz mono audio (which it takes over). Waits until it's ready; rejects (`NoEar`) if it can't be. */
export async function hear(audio: Float32Array): Promise<Frames> {
  await ready;
  if (audio.length < LEAST) return { lp: new Float32Array(), frames: 0, tokens: TOKENS };
  const seconds = audio.length / RATE;
  const t0 = performance.now();
  const lp = await new Promise<Float32Array>((resolve, reject) => {
    if (!worker) return reject(new NoEar("it stopped"));
    const id = nextId++;
    asked.set(id, { resolve, reject });
    worker.postMessage({ type: "hear", id, audio } satisfies ToEar, [audio.buffer]);
  });
  pace += ((performance.now() - t0) / seconds - pace) / 4;
  return { lp, frames: lp.length / TOKENS.length, tokens: TOKENS };
}

/** Whether it's ready, for the screen. */
export const useEar = () =>
  useSyncExternalStore(
    (l) => {
      listeners.add(l);
      return () => listeners.delete(l);
    },
    () => ear,
    () => ear,
  );
