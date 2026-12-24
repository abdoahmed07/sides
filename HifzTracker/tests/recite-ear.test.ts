import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { BANDS, fbank } from "../src/recite/fbank";
import type { FromEar, ToEar } from "../src/recite/ear-worker";

/** The worker the model runs in, played by the test. */
class FakeWorker {
  static all: FakeWorker[] = [];
  asked: ToEar[] = [];
  gone = false;
  onmessage!: (e: { data: FromEar }) => void;
  onerror!: (e: { message: string }) => void;
  constructor() {
    FakeWorker.all.push(this);
  }
  postMessage(m: ToEar) {
    this.asked.push(m);
  }
  terminate() {
    this.gone = true;
  }
  say(data: FromEar) {
    this.onmessage({ data });
  }
}

let kept: Map<string, string>;
let onHidden: (() => void) | null;
/** A page opened afresh: nothing loaded, what the browser kept still there. */
async function open() {
  vi.resetModules();
  FakeWorker.all = [];
  onHidden = null;
  return import("../src/recite/ear");
}

beforeEach(() => {
  kept = new Map();
  vi.useFakeTimers({ now: new Date("2026-12-23T12:00:00Z") });
  vi.stubGlobal("Worker", FakeWorker);
  vi.stubGlobal("navigator", { mediaDevices: {} });
  vi.stubGlobal("localStorage", { getItem: (k: string) => kept.get(k) ?? null, setItem: (k: string, v: string) => void kept.set(k, v), removeItem: (k: string) => void kept.delete(k) });
  vi.stubGlobal("document", { addEventListener: (_: string, f: () => void) => (onHidden = f) });
});
afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

const second = () => new Float32Array(16000);

describe("the model on the phone", () => {
  it("is fetched, started, and then hears what it's asked in order", async () => {
    const ear = await open();
    void ear.loadEar();
    const heard = ear.hear(second());
    const [w] = FakeWorker.all;
    w.say({ type: "got", part: 0.5 });
    vi.advanceTimersByTime(3000);
    expect(ear.readyIn()).toBe(3000);
    w.say({ type: "got", part: 1 });
    expect(ear.readyIn()).toBe(0);
    // Not before it's ready.
    expect(w.asked.map((m) => m.type)).toEqual(["load"]);
    w.say({ type: "ready", pace: 80 });
    await vi.waitFor(() => expect(w.asked).toHaveLength(2));
    const { id } = w.asked[1] as { id: number };
    w.say({ type: "heard", id, lp: new Float32Array(25 * ear.TOKENS.length) });
    expect((await heard).frames).toBe(25);
    // Next to nothing isn't worth asking for.
    expect((await ear.hear(new Float32Array(1000))).frames).toBe(0);
    expect(w.asked).toHaveLength(2);
    // Asking for it again doesn't start another.
    await ear.loadEar();
    expect(FakeWorker.all).toHaveLength(1);
  });

  it("tells whoever is waiting when it stops, and starts afresh when asked again", async () => {
    const ear = await open();
    const loading = ear.loadEar();
    FakeWorker.all[0].say({ type: "failed", message: "HTTP 503" });
    await expect(loading).rejects.toBeInstanceOf(ear.NoEar);
    await expect(ear.hear(second())).rejects.toBeInstanceOf(ear.NoEar);
    expect(FakeWorker.all[0].gone).toBe(true);

    const again = ear.loadEar();
    const w = FakeWorker.all[1];
    w.say({ type: "ready", pace: 80 });
    await again;
    const heard = ear.hear(second());
    await vi.waitFor(() => expect(w.asked).toHaveLength(2));
    w.onerror({ message: "out of memory" });
    await expect(heard).rejects.toThrow("out of memory");
  });

  it("isn't waited for on a phone it's too slow on", async () => {
    const ear = await open();
    void ear.loadEar();
    FakeWorker.all[0].say({ type: "got", part: 1 });
    FakeWorker.all[0].say({ type: "ready", pace: 450 });
    expect(ear.readyIn()).toBe(Infinity);
  });

  it("isn't tried for a week on a phone that closed the page over it", async () => {
    let ear = await open();
    expect(ear.earFits()).toBe(true);
    void ear.loadEar();
    FakeWorker.all[0].say({ type: "got", part: 1 });
    // The page is closed while the model starts, and opened again.
    ear = await open();
    expect(ear.earFits()).toBe(false);
    vi.advanceTimersByTime(8 * 24 * 60 * 60 * 1000);
    ear = await open();
    expect(ear.earFits()).toBe(true);

    // Started well, nothing is remembered. Nor when you went to another app meanwhile, and closed it there.
    for (const well of [true, false]) {
      ear = await open();
      void ear.loadEar();
      FakeWorker.all[0].say({ type: "got", part: 1 });
      if (well) FakeWorker.all[0].say({ type: "ready", pace: 80 });
      else onHidden!();
      ear = await open();
      expect(ear.earFits()).toBe(true);
    }
  });
});

describe("the sound as the model takes it", () => {
  const tone = (hz: number, loud = 0.3) => Float32Array.from({ length: 16000 }, (_, i) => loud * Math.sin((2 * Math.PI * hz * i) / 16000));
  const at = (x: Float32Array, t: number) => x.subarray(t * BANDS, (t + 1) * BANDS);
  const loudest = (row: Float32Array) => row.indexOf(Math.max(...row));

  it("is 100 times a second how loud each band is", () => {
    const x = fbank(tone(1000));
    expect(x.length).toBe(100 * BANDS);
    // Each sound is in its band: 80 of them, evenly spread from 20 to 7600 Hz as the ear hears it (mel).
    const mel = (hz: number) => 1127 * Math.log(1 + hz / 700);
    const width = (mel(7600) - mel(20)) / (BANDS + 1);
    for (const hz of [200, 1000, 3000, 6000]) expect(loudest(at(fbank(tone(hz)), 50))).toBe(Math.round((mel(hz) - mel(20)) / width) - 1);
    // Twice as loud is four times the power.
    expect(at(fbank(tone(1000, 0.6)), 50)[27] - at(x, 50)[27]).toBeCloseTo(Math.log(4), 4);
    // Silence is the least there is, not minus infinity.
    expect(fbank(new Float32Array(1600)).every((v) => Math.abs(v - Math.log(2 ** -23)) < 1e-5)).toBe(true);
  });
});
