import { beforeEach, describe, expect, it, vi } from "vitest";
import text from "../data/quran-text.json";
import { NoEar, TOKENS } from "../src/recite/ear";
import type { Frames } from "../src/recite/frames";
import type { Settled } from "../src/recite/hearing";
import { LetterHearing } from "../src/recite/letters";
import { ayahWords, quranWords } from "../src/recite/match";
import { Mic, RATE } from "../src/recite/mic";
import { heardAll, join, PhoneSpeech, written } from "../src/recite/phone-speech";

/** The model's stand-in: the "sound" is the letters themselves, each as loud as its number. `mishear`: what it makes of what it heard. */
const ear = vi.hoisted(() => ({ asked: [] as number[], fails: null as Error | null, takes: 0, mishear: (tokens: number[]) => tokens }));
vi.mock("../src/recite/ear", async (original) => ({
  ...(await original<typeof import("../src/recite/ear")>()),
  loadEar: () => (ear.fails ? Promise.reject(ear.fails) : Promise.resolve()),
  earTakes: () => ear.takes,
  hear: async (audio: Float32Array) => {
    if (ear.fails) throw ear.fails;
    ear.asked.push(+(audio.length / RATE).toFixed(1));
    return framesOf(ear.mishear(tokensIn(audio)));
  },
}));

const LOUD = 0.1;
const STEP = 0.002;
const MOMENT = 640;
/** Letters as sound: three moments each, and one between two. "~" draws one out (0.4 s), "…" is a pause. */
function sound(letters: string): Float32Array {
  const moments: number[] = [];
  for (const c of letters)
    if (c === "…") moments.push(...Array<number>(30).fill(0));
    else if (c === "~") moments.splice(-1, 0, ...Array<number>(10).fill(moments.at(-2)!));
    else {
      const k = TOKENS.indexOf(c === " " ? "▁" : c);
      moments.push(k, k, k, -1);
    }
  const out = new Float32Array(moments.length * MOMENT);
  moments.forEach((k, t) => {
    // (-1: the voice goes on, between two letters.)
    const loud = k > 0 ? LOUD + k * STEP : k < 0 ? LOUD : 0.0002;
    for (let i = 0; i < MOMENT; i++) out[t * MOMENT + i] = i % 2 ? loud : -loud;
  });
  return out;
}
const tokensIn = (audio: Float32Array) =>
  Array.from({ length: Math.ceil(audio.length / MOMENT) }, (_, t) => {
    const loud = Math.abs(audio[Math.min(audio.length - 1, t * MOMENT + MOMENT / 2)]);
    return loud < LOUD / 2 ? 0 : Math.max(0, Math.round((loud - LOUD) / STEP));
  });
function framesOf(tokens: number[]): Frames {
  const V = TOKENS.length;
  const lp = new Float32Array(tokens.length * V).fill(Math.log(0.05 / (V - 1)));
  tokens.forEach((k, t) => (lp[t * V + k] = Math.log(0.95)));
  return { lp, frames: tokens.length, tokens: TOKENS };
}

const quran = text as unknown as string[];
const known = quranWords(quran);
const page = quran.slice(7, 12).flatMap(ayahWords);
const SAID = [
  "الم",
  "ذلك الكتب لا ريب فيه هدي للمتقين",
  "الذين يومنون بالغيب ويقيمون الصلوه ومما رزقنهم ينفقون",
  "والذين يومنون بما انزل اليك وما انزل من قبلك وبالاخره هم يوقنون",
  "اوليك علي هدي من ربهم واوليك هم المفلحون",
];

/** Recites into the app: its microphone, listening and following, everything but the model. What was on screen before each phrase was over, and what became of it. */
async function recite(said: string) {
  // The clock goes with the sound, however busy this computer is.
  let now = 0;
  const clock = vi.spyOn(performance, "now").mockImplementation(() => now);
  let mic!: { feed(block: Float32Array): void };
  vi.spyOn(Mic.prototype, "start").mockImplementation(async function (this: Mic) {
    mic = this as unknown as typeof mic;
  });
  const st = page.map((): Settled | "pending" => "pending");
  let live: number[] = [];
  let mostLive = 0;
  let sessions = 0;
  const errors: string[] = [];
  const shared: { heard: string; unsure: boolean; seconds: number }[] = [];
  const h = new LetterHearing(page, known, () => page.length, { statuses: (u) => u.forEach(([i, s]) => (st[i] = s)), live: (l) => (live = l?.statuses.filter((s) => s.status === "correct").map((s) => s.index) ?? []) }, 0, true);
  const speech = new PhoneSpeech({
    onText: (t, final, f) => {
      const rescue = h.hearFrames(f!, t, final);
      if (!final) mostLive = Math.max(mostLive, live.length);
      return rescue;
    },
    onDoubts: (f) => h.doubts(f),
    onSessionEnd: () => void sessions++,
    onPhrase: (sound, { heard, unsure }) => void shared.push({ heard, unsure, seconds: Math.round(sound.length / RATE) }),
    onError: (p) => void errors.push(p),
  });
  speech.start();
  await Promise.resolve();
  const audio = sound(said);
  for (let i = 0; i < audio.length; i += 1365) {
    now += (1365 / RATE) * 1000;
    mic.feed(audio.slice(i, i + 1365));
    // (The model answers between two blocks.)
    for (let k = 0; k < 20; k++) await Promise.resolve();
  }
  await speech.stop();
  clock.mockRestore();
  h.settle(true);
  return { st, not: st.flatMap((s, i) => (s === "correct" ? [] : [`${i}: ${s}`])), mostLive, sessions, errors, shared };
}

beforeEach(() => {
  ear.asked = [];
  ear.fails = null;
  ear.takes = 0;
  ear.mishear = (tokens) => tokens;
});

describe("hearing a recitation on the phone itself", () => {
  it("shows words while you say them, and settles each phrase at the pause", async () => {
    const r = await recite(SAID.map((s) => s + "…").join(""));
    expect(r.not).toEqual([]);
    expect(r.sessions).toBe(5);
    expect(r.mostLive).toBeGreaterThan(5);
    expect(r.errors).toEqual([]);
    // Heard right the first time, nothing is listened to twice: each look is at the last 4 s.
    expect(Math.max(...ear.asked)).toBeLessThanOrEqual(4);
  });

  it("hears every word whole somewhere, however long you go on without a breath", async () => {
    // A word cut off at either end of what it hears, the model makes something else of.
    const cutOff = (tokens: number[]) => {
      const voice = (ks: number[]) => ks.some((k) => k > 0);
      const [start, end] = [voice(tokens.slice(0, 5)), voice(tokens.slice(-5))];
      return tokens.map((k, t) => (k && ((start && t < 12) || (end && t >= tokens.length - 12)) ? TOKENS.indexOf("ك") : k));
    };
    // Drawn out, some words take 2.5 seconds; and the four ayahs in one flow, a minute.
    const flow = SAID.slice(1).join(" ").replace(/[اوي]/g, "$&~~");
    const begin = SAID[0] + "…";
    expect(sound(flow).length / RATE).toBeGreaterThan(50);
    ear.mishear = (tokens) => (tokens.includes(TOKENS.indexOf("ذ")) || tokens.length > 60 ? cutOff(tokens) : tokens);
    expect((await recite(begin + flow + "…")).not).toEqual([]);
  });

  /** It misses رَيْبَ in every look, but not in a short piece of its own. */
  const deaf = (tokens: number[]) => {
    const [reh, beh, hah] = ["ر", "ب", "ح"].map((c) => TOKENS.indexOf(c));
    if (tokens.length <= 60 || tokens.length === 75) return tokens;
    return tokens.map((k, t) => (k === beh && tokens.slice(Math.max(0, t - 10), t).includes(reh) ? hah : k));
  };

  it("listens once more to what it wasn't sure of, if there's time", async () => {
    ear.mishear = deaf;
    expect((await recite(SAID[0] + "…" + SAID[1] + "…")).st.slice(0, 8)).toEqual(Array(8).fill("correct"));
    const more = ear.asked.length;
    // On a slow phone there isn't.
    ear.asked = [];
    ear.takes = 2000;
    expect((await recite(SAID[0] + "…" + SAID[1] + "…")).st.slice(0, 8)).toEqual([...Array(4).fill("correct"), "wrong", ...Array(3).fill("correct")]);
    expect(ear.asked.length).toBeLessThan(more);
  });

  it("gives the sound of a phrase to share, and whether anything in it was unclear, but not of other talk", async () => {
    ear.mishear = deaf;
    const { shared } = await recite(SAID[0] + "…" + "كيف حالك اليوم يا صديقي" + "…" + SAID[1] + "…");
    expect(shared.map((p) => [p.heard.split(" ")[0], p.unsure])).toEqual([
      ["الم", false],
      ["ذلك", true],
    ]);
    expect(shared[1].seconds).toBeGreaterThan(3);
  });

  it("shows no more than you said when you stop halfway, though the model writes the ayah to its end", async () => {
    // Where the sound ends it writes the rest, a letter a moment.
    const rest = [..." فيه هدي للمتقين"].map((c) => TOKENS.indexOf(c === " " ? "▁" : c));
    ear.mishear = (tokens) => (tokens.includes(TOKENS.indexOf("ذ")) ? [...tokens.slice(0, -rest.length), ...rest] : tokens);
    const { st, mostLive } = await recite(SAID[0] + "…" + "ذلك الكتب لا ريب" + "…");
    expect(st.slice(0, 8)).toEqual([...Array(5).fill("correct"), ...Array(3).fill("pending")]);
    expect(mostLive).toBe(4);
  });

  it("says so when there's no model to hear with", async () => {
    ear.fails = new NoEar("HTTP 503");
    const r = await recite(SAID[1]);
    expect(r.errors).toEqual(["no-model"]);
    expect(r.st.every((s) => s === "pending")).toBe(true);
  });
});

describe("several looks at one phrase", () => {
  const V = TOKENS.length;
  /** A look from one moment on that heard this letter all along. */
  const look = (from: number, frames: number, letter: string) => ({ from, frames: framesOf(Array<number>(frames).fill(TOKENS.indexOf(letter))) });

  it("are joined where each heard best, away from its ends", () => {
    const f = join([look(0, 100, "ب"), look(60, 100, "ت"), look(120, 80, "ث")], 200);
    const best = Array.from({ length: 200 }, (_, t) => TOKENS[f.lp.subarray(t * V, (t + 1) * V).indexOf(Math.max(...f.lp.subarray(t * V, (t + 1) * V)))]);
    expect([best.indexOf("ت"), best.indexOf("ث")]).toEqual([80, 140]);
    expect(written(f)).toBe("بتث");
    // Where none listened: silence.
    expect(written(join([look(0, 10, "ب"), look(30, 10, "ت")], 40))).toBe("بت");
  });

  it("are all of it only when they overlap enough", () => {
    expect(heardAll([look(0, 100, "ب"), look(70, 100, "ب")])).toBe(true);
    expect(heardAll([look(0, 100, "ب"), look(90, 100, "ب")])).toBe(false);
    expect(heardAll([look(50, 100, "ب")])).toBe(false);
  });
});
