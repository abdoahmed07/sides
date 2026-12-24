/// <reference lib="webworker" />
/**
 * Hears recitation on the device itself, off the main thread: a small Quran model that writes letters
 * (huggingface.co/Abdou/quran-asr-small, MIT licence, © 2026 Abdou), run on the processor by onnxruntime-web. The sound
 * never leaves the device. The model (36 MB) is fetched once, checked, and kept in the browser's cache.
 */
import * as ort from "onnxruntime-web/wasm";
import { BANDS, fbank } from "./fbank";

/** This very version of it, checked by its SHA-256: another file under the same name isn't used. */
const MODEL = "https://huggingface.co/Abdou/quran-asr-small/resolve/89fa27a5f643fe6c565725f7869a7312337d9e3c/model.int8.onnx";
const SHA256 = "88f9df290d57b8890275d79187b77515aeeb12626a42bc76cbd0f8bfcaff00f0";
const BYTES = 36_081_762;
/** (sw.js leaves this one alone when it clears out the app's older caches.) */
const CACHE = "hifz-ear";
/** Nothing more coming in for this long: the connection is gone. */
const STALLED_MS = 30_000;

export type ToEar = { type: "load" } | { type: "hear"; id: number; audio: Float32Array };
export type FromEar =
  /** How much of the model is here (0 to 1). */
  | { type: "got"; part: number }
  /** `pace`: how long it takes over a second of sound (ms). */
  | { type: "ready"; pace: number }
  /** For each moment (25 a second), how likely each token is. */
  | { type: "heard"; id: number; lp: Float32Array }
  /** It's no use any more. */
  | { type: "failed"; message: string };

const post = (m: FromEar, transfer: Transferable[] = []) => (self as unknown as DedicatedWorkerGlobalScope).postMessage(m, transfer);

/** The engine wants room for 4 GB set aside at once, which iPhones may refuse. It needs 108 MB for the longest phrase. */
const MOST_PAGES = (256 * 1024 * 1024) / 65536;
const { Memory } = WebAssembly;
WebAssembly.Memory = class extends Memory {
  constructor(d: WebAssembly.MemoryDescriptor) {
    super({ ...d, maximum: Math.min(d.maximum ?? MOST_PAGES, MOST_PAGES) });
  }
};

async function fetched(): Promise<ArrayBuffer> {
  const stop = new AbortController();
  let stalled = setTimeout(() => stop.abort(), STALLED_MS);
  try {
    const r = await fetch(MODEL, { signal: stop.signal });
    if (!r.ok || !r.body) throw new Error(`HTTP ${r.status}`);
    const bytes = new Uint8Array(BYTES);
    let got = 0;
    let percent = 0;
    for (const reader = r.body.getReader(); ; ) {
      const { done, value } = await reader.read();
      if (done) break;
      if (got + value.length > BYTES) throw new Error("not the model");
      bytes.set(value, got);
      got += value.length;
      const now = Math.floor((100 * got) / BYTES);
      if (now > percent && now < 100) post({ type: "got", part: now / 100 });
      percent = now;
      clearTimeout(stalled);
      stalled = setTimeout(() => stop.abort(), STALLED_MS);
    }
    const sum = new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));
    if (got !== BYTES || [...sum].map((b) => b.toString(16).padStart(2, "0")).join("") !== SHA256) throw new Error("not the model");
    return bytes.buffer;
  } finally {
    clearTimeout(stalled);
  }
}

/** The model's bytes: from this browser's cache, or fetched and kept there (a private window may not keep it; fine). */
async function model(): Promise<ArrayBuffer> {
  const cache = await caches.open(CACHE).catch(() => null);
  const kept = await cache?.match(MODEL).then((r) => r?.arrayBuffer(), () => undefined);
  if (kept?.byteLength === BYTES) return kept;
  const bytes = await fetched();
  await cache?.put(MODEL, new Response(bytes)).catch(() => {});
  return bytes;
}

async function load(): Promise<ort.InferenceSession> {
  const bytes = await model();
  post({ type: "got", part: 1 });
  // (More threads need headers that would shut out the recitations the app plays from elsewhere.)
  ort.env.wasm.numThreads = 1;
  ort.env.logLevel = "error";
  const session = await ort.InferenceSession.create(bytes, { executionProviders: ["wasm"] });
  // The first time takes longer: better now than on your first words.
  await hear(session, new Float32Array(16000));
  const t0 = performance.now();
  await hear(session, new Float32Array(16000));
  post({ type: "ready", pace: performance.now() - t0 });
  return session;
}

async function hear(session: ort.InferenceSession, audio: Float32Array): Promise<Float32Array> {
  const x = fbank(audio);
  const frames = x.length / BANDS;
  const out = await session.run({
    x: new ort.Tensor("float32", x, [1, frames, BANDS]),
    x_lens: new ort.Tensor("int64", BigInt64Array.of(BigInt(frames)), [1]),
  });
  return new Float32Array(out.log_probs.data as Float32Array);
}

/** What was asked, one at a time, in order (the first is to load it). */
let last: Promise<ort.InferenceSession>;

self.onmessage = ({ data: m }: MessageEvent<ToEar>) => {
  last =
    m.type === "load"
      ? load()
      : last.then(async (session) => {
          const lp = await hear(session, m.audio);
          post({ type: "heard", id: m.id, lp }, [lp.buffer]);
          return session;
        });
  last.catch((e) => post({ type: "failed", message: String((e as Error)?.message ?? e) }));
};
