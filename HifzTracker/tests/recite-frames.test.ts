import { describe, expect, it } from "vitest";
import text from "../data/quran-text.json";
import { FrameHearing, lettersOf, type Frames } from "../src/recite/frames";
import type { Settled } from "../src/recite/hearing";
import { ayahWords, quranWords } from "../src/recite/match";
import { reveal, type Live } from "../src/recite/reveal";

const quran = text as unknown as string[];
const known = quranWords(quran);
// Al-Baqarah 1–5, as on the page.
const page = quran.slice(7, 12).flatMap(ayahWords);
const letters = (from: number, to: number) => page.slice(from, to).map(lettersOf);
const word = (w: string) => lettersOf(w);

/** What a model that hears every letter would give for a phrase: each letter for a moment, a pause after it, a break after each word. */
function said(...words: string[][]): Frames {
  const tokens = ["<pad>", "|", ..."ءآأؤإئابةتثجحخدذرزسشصضطظعغفقكلمنهوىيٱ"];
  const seq: number[] = [];
  for (const w of words) {
    for (const c of w) seq.push(tokens.indexOf(c), tokens.indexOf(c), 0);
    seq.push(1);
  }
  const V = tokens.length;
  const lp = new Float32Array(seq.length * V).fill(Math.log(0.1 / (V - 1)));
  seq.forEach((k, t) => (lp[t * V + k] = Math.log(0.9)));
  return { lp, frames: seq.length, tokens };
}

/** `f`, then you stop: a quarter of a second of silence. */
function thenStop(f: Frames): Frames {
  const V = f.tokens.length;
  const lp = new Float32Array((f.frames + 12) * V).fill(Math.log(0.1 / (V - 1)));
  lp.set(f.lp);
  for (let t = f.frames; t < f.frames + 12; t++) lp[t * V] = Math.log(0.9);
  return { lp, frames: f.frames + 12, tokens: f.tokens };
}

/** `opinions[i]`: Whisper's text for phrase i, in right after it. `rescues`: to bring one in later. */
function follow(phrases: Frames[], from = 0, opinions: string[] = [], strict = false) {
  const st: Record<number, Settled> = {};
  let start: number | null = null;
  const h = new FrameHearing(page, known, () => page.length, {
    statuses: (u) => u.forEach(([i, s]) => (st[i] = s)),
    start: (i) => (start = i),
  }, from, strict);
  const rescues = phrases.map((f, i) => {
    const rescue = h.hearFrames(f, "", true);
    if (opinions[i]) rescue?.(opinions[i]);
    return rescue;
  });
  h.settle(true);
  return { st, start, pointer: h.pointer, rescues };
}

/** Al-Baqarah 2 as Whisper writes it. */
const ayah2 = "ذلك الكتاب لا ريب فيه هدى للمتقين";

/** The opening letters الٓمٓ as the model wrote them for a reciter who said them by name. */
const alifLamMim = "لههامني".split("");

describe("following a recitation letter by letter (the Quran model on the Mac)", () => {
  it("reads the page's spelling as it's said", () => {
    expect(lettersOf("ٱلصَّلَوٰةَ").join("")).toBe("ٱلصلاة");
    expect(lettersOf("ذَٰلِكَ").join("")).toBe("ذالك");
    expect(lettersOf("ءَامَنُوا۟").join("")).toBe("امنوا");
    // The opening letters can't be spelled out: they stand for whatever is said there.
    expect(lettersOf("الٓمٓ")).toHaveLength(1);
  });

  it("follows a recitation said right, phrase by phrase", () => {
    const { st, start, pointer } = follow([said(alifLamMim), said(...letters(1, 8)), said(...letters(8, 16)), said(...letters(16, page.length))]);
    expect(start).toBeNull();
    expect(pointer).toBe(page.length);
    expect(page.map((_, i) => st[i])).toEqual(page.map(() => "correct"));
  });

  it("catches a word said as another", () => {
    const phrase = letters(1, 8);
    phrase[3] = word("قَالُوٓا۟"); // رَيْبَ
    const { st } = follow([said(alifLamMim), said(...phrase)]);
    expect(st[4]).toBe("wrong");
    expect([1, 2, 3, 5, 6, 7].map((i) => st[i])).toEqual(Array(6).fill("correct"));
  });

  it("catches a word left out, inside a phrase or between two", () => {
    const inside = follow([said(alifLamMim), said(...letters(1, 4), ...letters(5, 8))]);
    expect(inside.st[4]).not.toBe("correct");
    const between = follow([said(alifLamMim), said(...letters(1, 8)), said(...letters(9, 16))]);
    expect(between.st[8]).toBe("skipped");
    expect([7, 9, 10].map((i) => between.st[i])).toEqual(["correct", "correct", "correct"]);
  });

  it("counts a word said again right, when not marking mistakes", () => {
    const phrase = letters(1, 8);
    phrase[3] = word("قَالُوٓا۟");
    const { st } = follow([said(alifLamMim), said(...phrase), said(...letters(3, 10))]);
    expect(st[4]).toBe("correct");
  });

  it("marking mistakes, keeps a mistake when you go back and say the word right", () => {
    const phrase = letters(1, 8);
    phrase[3] = word("قَالُوٓا۟"); // رَيْبَ said as another word
    const again = [said(alifLamMim), said(...phrase), said(...letters(3, 10))];
    // Said again right, and Whisper hears it right then too: still a mistake, and you go on from it.
    const { st, pointer } = follow(again, 0, ["", "", ayah2], true);
    expect([st[4], st[8], st[9], pointer]).toEqual(["wrong", "correct", "correct", 10]);
    // A word left out and said after going back: still a mistake too.
    const skipped = follow([said(alifLamMim), said(...letters(1, 8)), said(...letters(9, 12)), said(...letters(7, 14))], 0, [], true);
    expect([skipped.st[8], skipped.st[12], skipped.st[13]]).toEqual(["skipped", "correct", "correct"]);
    // Whisper heard it right the first time (the letter model misheard it): no mistake at all.
    expect(follow(again, 0, ["", ayah2], true).st[4]).toBe("correct");
  });

  it("finds where you start when it isn't the portion's start", () => {
    const { st, start } = follow([said(...letters(8, 12))]);
    expect(start).toBe(8);
    expect([8, 9, 10, 11].map((i) => st[i])).toEqual(Array(4).fill("correct"));
    expect(st[0]).toBeUndefined();
  });

  describe("in your first phrase, before you pause", () => {
    /** The words on screen after live looks at `words` (what each look hears), reciting `page`. */
    function looks(page: string[], ...heard: string[][][]) {
      let live: Live | null = null;
      const h = new FrameHearing(page, known, () => page.length, { statuses: () => {}, live: (l) => (live = l) });
      return heard.map((words) => {
        h.hearFrames(thenStop(said(...words)), "", false);
        const { status } = reveal(page.map(() => "pending" as const), live, (live as Live | null)?.start ?? 0);
        return status.flatMap((s, i) => (s === "pending" ? [] : [i]));
      });
    }

    it("shows your words at once at the portion's start, and partway in from your second word", () => {
      expect(looks(page.slice(1), letters(1, 2), letters(1, 4))).toEqual([[0], [0, 1, 2]]);
      expect(looks(page, letters(8, 9), letters(8, 10), letters(8, 12))).toEqual([[], [8, 9], [8, 9, 10, 11]]);
    });

    it("shows the opening letters on their own only once they've gone on a while: any sound fits them", () => {
      const drawnOut = alifLamMim.flatMap((c) => Array<string>(6).fill(c)); // 2.8 s
      expect(looks(page, [alifLamMim], [drawnOut])).toEqual([[], [0]]);
      expect(looks(page, [alifLamMim, ...letters(1, 2)])).toEqual([[0, 1]]);
    });

    it("waits while your words are also somewhere else on the page", () => {
      // 2:11 and 2:13 both start with وَإِذَا قِيلَ لَهُمْ; 2:13 goes on with ءَامِنُوا۟ (its fourth word, 21 here).
      const twice = quran.slice(16, 20).flatMap(ayahWords);
      const at = twice.findIndex((w, i) => i > 15 && w.startsWith("وَإِذَا"));
      const say = (n: number) => twice.slice(at, at + n).map(lettersOf);
      expect(looks(twice, say(3), say(4))).toEqual([[], [at, at + 1, at + 2, at + 3]]);
    });

    it("goes to where you are when a look placed you wrongly, but not for fewer words than it had", () => {
      // The first look hears the portion's first word in something else: the next ones say where you are.
      const from1 = page.slice(1);
      const l = (a: number, b: number) => letters(a + 1, b + 1);
      expect(looks(from1, l(0, 1), l(15, 19))).toEqual([[0], [15, 16, 17, 18]]);
      expect(looks(from1, l(15, 19), l(7, 9))).toEqual([[15, 16, 17, 18], [15, 16, 17, 18]]);
    });
  });

  it("counts a word Whisper heard right that the letter model flagged", () => {
    const phrase = letters(1, 8);
    phrase[3] = word("قَالُوٓا۟"); // رَيْبَ, as the letter model heard it in a noisy room
    const { st } = follow([said(alifLamMim), said(...phrase)], 0, ["", ayah2]);
    expect(page.slice(1, 8).map((_, i) => st[i + 1])).toEqual(Array(7).fill("correct"));
  });

  it("keeps a word said as another wrong when Whisper heard it too", () => {
    const phrase = letters(1, 8);
    phrase[3] = word("قَالُوٓا۟");
    const { st } = follow([said(alifLamMim), said(...phrase)], 0, ["", ayah2.replace("ريب", "قالوا")]);
    expect(st[4]).toBe("wrong");
  });

  it("goes on from words only Whisper heard, before or after the next phrase", () => {
    const phrases = [said(alifLamMim), said(...letters(1, 5)), said(...letters(8, 12))];
    const before = follow(phrases, 0, ["", ayah2]);
    expect(before.pointer).toBe(12);
    expect([5, 6, 7, 8, 11].map((i) => before.st[i])).toEqual(Array(5).fill("correct"));
    const after = follow(phrases);
    expect([5, 6, 7].map((i) => after.st[i])).toEqual(Array(3).fill("skipped"));
    after.rescues[1]!(ayah2);
    expect([5, 6, 7].map((i) => after.st[i])).toEqual(Array(3).fill("correct"));
  });

  it("keeps showing the words a live look showed while the phrase goes on", () => {
    let shown: Live | null = null;
    const h = new FrameHearing(page, known, () => page.length, { statuses: () => {}, live: (l) => (shown = l) });
    h.hearFrames(said(alifLamMim), "", true);
    h.hearFrames(said(...letters(1, 5)), "", false);
    // A later look of the same phrase, lined up without its first word this time (وَمِمَّا heard as "لما").
    h.hearFrames(said(...letters(2, 8)), "", false);
    expect(shown!.statuses.filter((s) => s.status === "correct").map((s) => s.index)).toEqual([1, 2, 3, 4, 5, 6, 7]);
  });

  it("shows the last word of a live look once you've finished it", () => {
    let shown: Live | null = null;
    const h = new FrameHearing(page, known, () => page.length, { statuses: () => {}, live: (l) => (shown = l) });
    h.hearFrames(said(alifLamMim), "", true);
    // يُؤْمِنُونَ heard a little unclearly: right, but not right enough to show while it may still be going on.
    const look = said(...letters(1, 10));
    const V = look.tokens.length;
    const t = look.frames - 18; // the second moment of its first letter
    look.lp.fill(Math.log(0.1 / (V - 1)), t * V, (t + 1) * V);
    look.lp[t * V + 2] = Math.log(0.9);
    const shownNow = () => shown!.statuses.filter((s) => s.status === "correct").map((s) => s.index);
    h.hearFrames(look, "", false);
    expect(shownNow()).toEqual([1, 2, 3, 4, 5, 6, 7, 8]);
    // A moment later, a pause after it: it's done.
    h.hearFrames(thenStop(look), "", false);
    expect(shownNow()).toEqual([1, 2, 3, 4, 5, 6, 7, 8, 9]);
  });

  it("flags a word said wrong right before you stop, and waits on one the phrase may have cut off", () => {
    const phrase = letters(1, 5);
    phrase[3] = word("رَانَ"); // رَيْبَ, the last word, said a little wrong
    const hear = (last: Frames) => {
      const st: Record<number, Settled> = {};
      const h = new FrameHearing(page, known, () => page.length, { statuses: (u) => u.forEach(([i, s]) => (st[i] = s)) });
      h.hearFrames(said(alifLamMim), "", true);
      h.hearFrames(last, "", true);
      return [st[4], h.pointer];
    };
    expect(hear(thenStop(said(...phrase)))).toEqual(["wrong", 5]);
    expect(hear(said(...phrase))).toEqual([undefined, 4]);
  });

  it("isn't sure of a mistake until Whisper has had its say", () => {
    let shown: Live | null = null;
    const st: Record<number, Settled> = {};
    const h = new FrameHearing(page, known, () => page.length, { statuses: (u) => u.forEach(([i, s]) => (st[i] = s)), live: (l) => (shown = l) });
    h.hearFrames(said(alifLamMim), "", true);
    const phrase = letters(1, 8);
    phrase[3] = word("قَالُوٓا۟"); // رَيْبَ said as another word
    // A look heard it wrong: not sure (the whole phrase, or Whisper, may hear it right).
    h.hearFrames(said(...phrase), "", false);
    expect(shown!.checking).toEqual([4]);
    // The whole phrase heard it wrong too: settled, but not sure until Whisper's text is in.
    const rescue = h.hearFrames(said(...phrase), "", true)!;
    expect([st[4], shown!.checking]).toEqual(["wrong", [4]]);
    // Whisper heard nothing (or was slow): it's sure.
    rescue("");
    expect([st[4], shown]).toEqual(["wrong", null]);
    // Said again, wrong again: it stays shown as a mistake meanwhile.
    h.hearFrames(said(...phrase), "", false);
    expect([shown!.statuses.find((s) => s.index === 4)?.status, shown!.checking]).toEqual(["wrong", []]);
  });

  describe("long stops", () => {
    // From 2:2 on: any sound fits the opening letters.
    const part = page.slice(1);
    const l = (a: number, b: number) => letters(a + 1, b + 1);
    /** Not the page at all. */
    const other = [word("صَدَقَ"), word("ٱللَّهُ"), word("ٱلْعَظِيمُ")];
    /** The words you reached after a long stop, saying each phrase's words from…to (seconds). `opinions` as in `follow`. */
    function stops(phrases: [words: string[][], from: number, to: number][], opinions: string[] = []) {
      const out: number[] = [];
      const h = new FrameHearing(part, known, () => part.length, { statuses: () => {}, stopped: (i) => out.push(i) });
      phrases.forEach(([words, ...voice], i) => {
        const rescue = h.hearFrames({ ...said(...words), voice }, "", true);
        if (opinions[i]) rescue?.(opinions[i]);
      });
      return out;
    }

    it("are more than a breath, and go with the first word after them", () => {
      expect(stops([[l(0, 7), 9, 14], [l(7, 11), 16, 19], [l(11, 15), 20, 23]])).toEqual([]);
      expect(stops([[l(0, 7), 9, 14], [l(7, 11), 18, 21], [l(11, 15), 22, 25]])).toEqual([7]);
    });

    it("add up while you look for the word: saying the ones before it again, or a noise, doesn't end them", () => {
      expect(stops([[l(0, 7), 9, 14], [l(5, 7), 16, 17], [l(5, 11), 19, 23]])).toEqual([7]);
      expect(stops([[l(0, 7), 9, 14], [other, 16, 17], [l(7, 11), 18, 21]])).toEqual([7]);
    });

    it("aren't there when only Whisper heard what you said meanwhile, or when you left the word out", () => {
      expect(stops([[l(0, 1), 9, 10], [other, 12, 16], [l(7, 11), 17, 20]], ["", ayah2])).toEqual([]);
      expect(stops([[l(0, 7), 9, 14], [l(8, 15), 18, 23]])).toEqual([]);
    });
  });

  it("doesn't skip ahead for a short noise that sounds like one word", () => {
    const { st, pointer } = follow([said(alifLamMim), said(...letters(1, 8)), said(word("بِٱلْغَيْبِ"))]);
    expect(pointer).toBe(8);
    expect([8, 9, 10].map((i) => st[i])).toEqual([undefined, undefined, undefined]);
  });

  it("goes on fine when you say something after the last word", () => {
    const after = ["صَدَقَ", "ٱللَّهُ", "ٱلْعَظِيمُ"].map(word);
    const { st, pointer } = follow([said(alifLamMim), said(...letters(1, page.length)), said(...after)]);
    expect(pointer).toBe(page.length);
    expect(page.map((_, i) => st[i])).toEqual(page.map(() => "correct"));
  });

  it("leaves what isn't the page alone (the isti'adha said on its own)", () => {
    const istiadha = ["أَعُوذُ", "بِٱللَّهِ", "مِنَ", "ٱلشَّيْطَـٰنِ", "ٱلرَّجِيمِ"].map(word);
    const { st, pointer } = follow([said(alifLamMim), said(...istiadha), said(...letters(1, 8))]);
    expect(pointer).toBe(8);
    expect(page.slice(0, 8).map((_, i) => st[i])).toEqual(Array(8).fill("correct"));
  });
});
