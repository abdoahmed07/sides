import { describe, expect, it } from "vitest";
import { Mic, RATE } from "../src/recite/mic";

/** The parts a microphone makes of some sound: [how loud, for how many seconds]…, and when the voice was in each. */
const parts = (...sound: Sound) => heard(false, sound);
type Sound = [loud: number, seconds: number][];
function heard(plain: boolean, sound: Sound, overlap?: number) {
  const out: { seconds: number; voice: [number, number]; shared: [number, number]; silent: number; audio: Float32Array }[] = [];
  const mic = new Mic({ onPart: (audio, _, voice, shared, silent) => out.push({ seconds: audio.length / RATE, voice, shared, silent, audio }), onPartial: () => {} }, plain, overlap);
  const feed = (mic as unknown as { feed(block: Float32Array): void }).feed.bind(mic);
  const BLOCK = 1600;
  let n = 0;
  for (const [loud, seconds] of sound)
    for (let k = 0; k < (seconds * RATE) / BLOCK; k++) feed(Float32Array.from({ length: BLOCK }, () => loud * (n++ % 2 ? 1 : -1) * (1 + (n % 9973) / 1e5))); // no two moments alike
  return out;
}

describe("the microphone", () => {
  it("hears a murmur when the phone has filtered out everything else", () => {
    const [part, ...more] = parts([0.0002, 1], [0.004, 2], [0.0002, 1]);
    expect(more).toEqual([]);
    expect(part.voice.map((s) => +s.toFixed(1))).toEqual([1, 3]);
    // And how much of its end is silence: the pause.
    expect(part.silent).toBeCloseTo(0.6, 1);
  });

  it("doesn't take breaths and rustling for your voice in a room it can hear", () => {
    const room = 0.0015;
    expect(parts([room, 1], [0.004, 1], [room, 1])).toEqual([]);
    expect(parts([room, 1], [0.01, 2], [0.004, 1])).toHaveLength(1);
    // Nor a louder place for it: a voice is well over the rest.
    expect(parts([0.004, 1], [0.008, 1], [0.004, 1])).toEqual([]);
    expect(parts([0.004, 1], [0.02, 1], [0.004, 1])).toHaveLength(1);
  });

  it("turns itself up without the phone's filter, so a quiet voice counts the same", () => {
    const loudness = (audio: Float32Array) => Math.sqrt(audio.reduce((s, v) => s + v * v, 0) / audio.length);
    for (const voice of [0.0015, 0.005, 0.05, 0.3]) {
      const [part, ...more] = heard(true, [[0.0002, 2], [voice, 3], [0.0002, 1]]);
      expect(more).toEqual([]);
      expect(part.voice.map((s) => +s.toFixed(1))).toEqual([2, 5]);
      // As loud as through the filter, whichever way the microphone gave it, and never cut off at the top.
      const said = part.audio.slice(0.6 * RATE, 3 * RATE);
      expect(loudness(said)).toBeGreaterThan(0.04);
      expect(Math.max(...said.map(Math.abs))).toBeLessThan(0.2);
    }
    // A breath is turned up with it, and still isn't your voice: it ends a phrase.
    expect(heard(true, [[0.00005, 1], [0.005, 2], [0.0004, 1.5], [0.005, 2], [0.00005, 1]])).toHaveLength(2);
    // A quiet room isn't turned up until it counts as a voice.
    expect(heard(true, [[0.0002, 30]])).toEqual([]);
  });

  it("repeats the end of a part cut mid-flow, long enough for a whole word", () => {
    const [first, second] = parts([0.0002, 1], [0.05, 14], [0.0002, 1]);
    expect(first.seconds).toBeCloseTo(12, 1);
    const end = first.audio.slice(-1.5 * RATE);
    expect(second.audio.slice(0, end.length)).toEqual(end);
    expect([first.shared, second.shared]).toEqual([[0, 1.5], [1.5, 0]]);
    expect(first.silent).toBe(0);
    // As much as asked for.
    const [one, two, three] = heard(false, [[0.0002, 1], [0.05, 25], [0.0002, 1]], 4);
    expect([one.shared, two.shared, three.shared]).toEqual([[0, 4], [4, 4], [4, 0]]);
    expect(two.audio.slice(0, 4 * RATE)).toEqual(one.audio.slice(-4 * RATE));
    // Nothing is repeated after a breath.
    const [before, after] = parts([0.0002, 1], [0.05, 7], [0.0002, 0.3], [0.05, 2], [0.0002, 1]);
    expect(after.seconds).toBeLessThan(3.5);
    expect([before.shared, after.shared]).toEqual([[0, 0], [0, 0]]);
  });
});
