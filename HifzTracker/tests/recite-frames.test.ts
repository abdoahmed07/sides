import { describe, expect, it } from "vitest";
import text from "../data/quran-text.json";
import { FrameHearing, lettersOf, type Frames } from "../src/recite/frames";
import type { Settled } from "../src/recite/hearing";
import { ayahWords, quranWords } from "../src/recite/match";
import { mixUp, wordsOf } from "../src/recite/mixed";
import { reveal, type Live } from "../src/recite/reveal";

const quran = text as unknown as string[];
const known = quranWords(quran);
// Al-Baqarah 1–5, as on the page.
const page = quran.slice(7, 12).flatMap(ayahWords);
const letters = (from: number, to: number) => page.slice(from, to).map(lettersOf);
const word = (w: string) => lettersOf(w);

/**
 * What a model that hears every letter would give for a phrase: each letter for a moment, a pause after it (`hold`
 * moments), a break after each word. Letters that may be missing (`lettersOf`) are. `sure`: how likely it finds
 * what it hears. `signs`: the harakat it writes too.
 */
function heard({ sure = 0.9, hold = 1, signs = "" }, ...words: (string | string[])[]): Frames {
  const tokens = ["<pad>", "|", ..."ءآأؤإئابةتثجحخدذرزسشصضطظعغفقكلمنهوىيٱ", ...signs];
  const seq: number[] = [];
  for (const w of words) {
    for (const c of w) if (!c.endsWith("?")) seq.push(tokens.indexOf(c[0]), tokens.indexOf(c[0]), ...Array<number>(hold).fill(0));
    seq.push(1);
  }
  const V = tokens.length;
  const lp = new Float32Array(seq.length * V).fill(Math.log((1 - sure) / (V - 1)));
  seq.forEach((k, t) => (lp[t * V + k] = Math.log(sure)));
  return { lp, frames: seq.length, tokens };
}
const said = (...words: string[][]) => heard({}, ...words);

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
    const read = (w: string) => lettersOf(w).join("");
    expect(read("ٱلصَّلَوٰةَ")).toBe("ٱلصلاة");
    expect(read("ذَٰلِكَ")).toBe("ذالك");
    // Said, this و.
    expect(read("ٱلسَّمَـٰوَٰتِ")).toBe("ٱلسماوات");
    // Letters that aren't said, or that only one of the spellings has.
    expect(read("ءَامَنُوا۟")).toBe("ء?امنوا?");
    expect(read("أُو۟لَـٰٓئِكَ")).toBe("أو?لائك");
    expect(read("إِبْرَٰهِـۧمَ")).toBe("إبراهي?م");
    // The opening letters can't be spelled out: they stand for whatever is said there.
    expect(lettersOf("الٓمٓ")).toHaveLength(1);
  });

  it("hears a word right whichever way the model spells it", () => {
    const spelled = {
      "ءَامَنُوا۟": ["آمنوا", "ءامنو"],
      "أَزْوَٰجًا": ["أزواجا"],
      "ٱلسَّمَـٰوَٰتِ": ["السماوات", "ٱلسماوات"],
      "أُو۟لَـٰٓئِكَ": ["أولائك", "ألائك"],
      "إِبْرَٰهِـۧمَ": ["إبراهيم", "ابراهم"],
      "شَيْـًٔا": ["شيئا", "شيا"],
      "رَءَا": ["رأى", "رءا"],
      "ٱلَّيْلِ": ["الليل", "اليل"],
      "يُحْىِۦ": ["يحيي", "يحي"],
      "نُحْىِ": ["نحيي", "نحي"],
      "دَاوُۥدُ": ["داوود", "داود"],
      "بَصْۜطَةً": ["بسطة", "بصطة"],
      "ٱلْمُصَۣيْطِرُونَ": ["المسيطرون", "المصيطرون"],
      "نُـۨجِى": ["ننجي", "نجي"],
      "مُوسَىٰ": ["موسى", "موسا"],
    };
    for (const word of Object.keys(spelled)) expect(quran.some((ayah) => ayahWords(ayah).includes(word)), word).toBe(true);
    /** The ways heard right: with a pause after each letter, or drawn out, one letter into the next. */
    const right = (said: (way: string) => Frames) =>
      Object.entries(spelled).flatMap(([word, ways]) =>
        ways.filter((way) => {
          const st: Settled[] = [];
          const h = new FrameHearing([word, "وَٱللَّهُ"], known, () => 2, { statuses: (u) => u.forEach(([i, s]) => (st[i] = s)) });
          h.hearFrames(said(way), "", true);
          return st[0] === "correct";
        }),
      );
    expect(right((way) => heard({ sure: 0.98 }, way, "والله"))).toEqual(Object.values(spelled).flat());
    const drawnOut = (w: string) => [...w].flatMap((c) => Array<string>(4).fill(c));
    expect(right((way) => heard({ sure: 0.999, hold: 0 }, drawnOut(way), drawnOut("والله")))).toEqual(Object.values(spelled).flat());
  });

  it("takes a short a for the alif of ًا (سَبْحًا said quietly), but not another ending (غَفُورٌ for غَفُورًا)", () => {
    const hear = (word: string, way: string) => {
      const st: Settled[] = [];
      const h = new FrameHearing([word, "وَٱللَّهُ"], known, () => 2, { statuses: (u) => u.forEach(([i, s]) => (st[i] = s)) });
      h.hearFrames(heard({ sure: 0.999, signs: "\u064E\u064C" }, way, "والله"), "", true);
      return st[0];
    };
    expect(hear("سَبْحًا", "سبح\u064E")).toBe("correct");
    expect(hear("غَفُورًا", "غفور\u064C")).toBe("wrong");
    // An alif of its own has to be heard.
    expect(hear("فِيهَا", "فيه\u064E")).toBe("wrong");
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

  it("catches one letter of a long word said as another, or one too many, and asks less the less clearly it hears you", () => {
    const naba = quran.slice(5685, 5687).flatMap(ayahWords);
    /** The words marked as mistakes in An-Naba 14–15, with one of them said otherwise: clearly, each sound drawn out… */
    const wrong = (otherwise: Record<string, string>, how = { sure: 0.999, hold: 8 }) => {
      const st: Settled[] = [];
      const h = new FrameHearing(naba, known, () => naba.length, { statuses: (u) => u.forEach(([i, s]) => (st[i] = s)) });
      h.hearFrames(heard(how, ...naba.map((w) => otherwise[w] ?? lettersOf(w))), "", true);
      expect(st).toHaveLength(naba.length);
      return naba.filter((_, i) => st[i] !== "correct");
    };
    expect(wrong({})).toEqual([]);
    const [anzalna, , musirat, , , linukhrija] = naba;
    expect(wrong({ [linukhrija]: "ليخرج" })).toEqual([linukhrija]);
    expect(wrong({ [musirat]: "المعتصرات" })).toEqual([musirat]);
    expect(wrong({ [anzalna]: "وأنزل" })).toEqual([anzalna]);
    // A little less clearly: the moments of the letter together say so.
    expect(wrong({ [linukhrija]: "ليخرج" }, { sure: 0.97, hold: 8 })).toEqual([linukhrija]);
    // …or murmured: then one letter may be the model's doing. Another word still isn't right.
    const murmured = { sure: 0.5, hold: 2 };
    expect(wrong({ [linukhrija]: "ليخرج" }, murmured)).toEqual([]);
    expect(wrong({ [linukhrija]: "قالوا" }, murmured)).toEqual([linukhrija]);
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

  describe("with the next ayah a letter away (An-Nazi'at 3 and 4: سَبْحًا, سَبْقًا)", () => {
    const ayahs = quran.slice(5712, 5717).flatMap(ayahWords);
    const say = (from: number, to: number) => said(...ayahs.slice(from, to).map(lettersOf));
    /** The first two ayahs, and then this: what the words of 3 and 4 came to. */
    function after(phrase: Frames) {
      const st: Record<number, Settled> = {};
      const h = new FrameHearing(ayahs, known, () => ayahs.length, { statuses: (u) => u.forEach(([i, s]) => (st[i] = s)) }, 0, true);
      for (const f of [say(0, 4), phrase]) h.hearFrames(f, "", true);
      return [4, 5, 6, 7].map((i) => st[i]);
    }

    it("hears a ح said so quietly that it sounds most like a ق, and then like a خ", () => {
      const quiet = said(...ayahs.slice(4, 6).map((w) => lettersOf(w).map((c) => (c === "ح" ? "ق" : c))));
      const [qaf, kha, V] = [quiet.tokens.indexOf("ق"), quiet.tokens.indexOf("خ"), quiet.tokens.length];
      for (let t = 0; t < quiet.lp.length; t += V)
        if (quiet.lp[t + qaf] > Math.log(0.5)) {
          quiet.lp[t + qaf] = Math.log(0.6);
          quiet.lp[t + kha] = Math.log(0.3);
        }
      expect(after(quiet)).toEqual(["correct", "correct", undefined, undefined]);
    });

    it("sees that you skipped one", () => {
      expect(after(say(6, 8))).toEqual(["skipped", "skipped", "correct", "correct"]);
    });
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
      // The words before your start aren't part of it.
      expect(looks(page.slice(1), letters(3, 6))).toEqual([[2, 3, 4]]);
    });

    it("shows the opening letters on their own only once they've gone on a while: any sound fits them", () => {
      const drawnOut = alifLamMim.flatMap((c) => Array<string>(7).fill(c)); // 2.7 s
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

  it("finds the words Whisper heard right among ones it didn't", () => {
    const phrase = letters(8, 16);
    phrase[2] = word("قَالُوٓا۟"); // بِٱلْغَيْبِ, with others talking (your own recitation, and what Whisper wrote for it)
    const opinion = "الذين يقومون بالغيب ويقيمون نصفلاتهم مما أرجحناهم ينفحفون";
    const { st } = follow([said(alifLamMim), said(...letters(1, 8)), said(...phrase)], 0, ["", "", opinion]);
    expect(st[10]).toBe("correct");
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

  describe("going into another ayah", () => {
    const through = (from: number, to: number) => Array.from({ length: to - from + 1 }, (_, k) => 6 + from + k);
    /** Al-Baqarah 1–218. */
    const mine = wordsOf(quran, through(1, 218));
    /**
     * Saying some phrases from a word of Al-Baqarah on: what the model writes, and its letters when they're others.
     * The marks come back as "120:24 wrong", without the words said right.
     */
    function recite(from: [ayah: number, word: number], phrases: (string | [text: string, letters: string])[], { strict = true, opinions = [] as string[] } = {}) {
      const page = wordsOf(quran, through(from[0], from[0] + 4));
      const name = (i: number) => `${page.ayahs[i] - 6}:${i - page.ayahs.indexOf(page.ayahs[i]) + 1}`;
      const st = new Map<number, Settled>();
      const left: string[] = [];
      const h = new FrameHearing(page.words, known, () => page.words.length, {
        statuses: (u) => u.forEach(([i, s]) => st.set(i, s)),
        elsewhere: (heard, at) => {
          const m = mixUp(heard, at, page, mine, known);
          if (m) left.push(`${name(m.at)} into ${m.ayah - 6}`);
          return m;
        },
      }, from[1] - 1, strict);
      phrases.forEach((phrase, i) => {
        const [text, letters] = typeof phrase === "string" ? [phrase, phrase] : phrase;
        h.hearFrames(thenStop(said(...letters.split(" ").map(lettersOf))), text, true)?.(opinions[i] ?? "");
      });
      const marks = (status: Settled) => [...st].filter(([, s]) => s === status).map(([i]) => name(i));
      return { wrong: marks("wrong"), skipped: marks("skipped"), right: marks("correct"), left, next: name(h.pointer) };
    }
    /** Words of an ayah, as on its page. */
    const of = (ayah: number, from: number, to: number) => ayahWords(quran[6 + ayah]).slice(from - 1, to).join(" ");

    it("marks the word where you left the page, and nothing after it", () => {
      // 2:120, then on as in 2:145 (your own recitation): a few of its words are in 2:121 to 2:124 too.
      const r = recite([120, 10], [of(120, 10, 18), "بَعْدَ الَّذِي جَاءَكَ مِنَ الْعِلْمِ إِنَّكَ إِذًا لَمِنَ الظَّالِمِينَ"]);
      expect(r).toMatchObject({ wrong: ["120:24"], skipped: [], left: ["120:24 into 145"], next: "120:25" });
      expect(r.right).toHaveLength(14);
      // Going into it from the first word.
      expect(recite([123, 1], [of(123, 1, 18), of(49, 2, 8)])).toMatchObject({ wrong: ["124:1"], skipped: [], next: "124:2" });
    });

    it("is one mistake, however long you stay there, and stays one when you come back", () => {
      const there = [of(123, 1, 18), `وَإِذْ ${of(49, 2, 5)}`, of(49, 6, 10), of(50, 1, 6)];
      expect(recite([123, 1], there)).toMatchObject({ wrong: ["124:2"], skipped: [], next: "124:3" });
      const back = recite([123, 1], [...there, of(124, 1, 10)]);
      expect(back).toMatchObject({ wrong: ["124:2"], skipped: [], next: "124:11" });
      // Waiting for each word instead of marking mistakes: said right after all.
      expect(recite([123, 1], [...there, of(124, 1, 10)], { strict: false })).toMatchObject({ wrong: [], skipped: [], next: "124:11" });
    });

    it("is none when Whisper heard the page, or the letters are surely the page's", () => {
      const phrases = [of(123, 1, 18), `وَإِذْ ${of(49, 2, 5)}`];
      expect(recite([123, 1], phrases, { opinions: ["", of(124, 1, 5)] })).toMatchObject({ wrong: [], skipped: [], next: "124:6" });
      // مُصَدِّقٌ written as in 2:97.
      const written = "وَلَمَّا جَاءَهُمْ رَسُولٌ مِنْ عِنْدِ اللَّهِ مُصَدِّقًا لِمَا";
      expect(recite([101, 1], [[written, of(101, 1, 9)]])).toMatchObject({ wrong: [], skipped: [], left: ["101:7 into 97"], next: "101:10" });
    });

    it("leaves the marks to the letters when you were back before you paused", () => {
      const r = recite([120, 10], ["قُلْ إِنَّ هُدَى اللَّهِ هُوَ الْهُدَىٰ وَلَئِنِ اتَّبَعْتَ أَهْوَاءَهُمْ مِنْ بَعْدِ مَا جَاءَكَ مِنَ الْعِلْمِ"]);
      expect(r).toMatchObject({ left: ["120:19 into 145"], next: "120:24" });
      expect(r.right).toEqual(expect.arrayContaining(["120:18", "120:21", "120:22", "120:23"]));
    });

    it("is over when your last words are surely the page's again, though the text has them otherwise", () => {
      const text = "وَلَئِنِ اتَّبَعْتَ أَهْوَاءَهُمْ مِنْ بَعْدِ مَا جَاءَكَ مِنَلْعِلْمِ";
      const r = recite([120, 10], [of(120, 10, 15), [text, `${of(120, 16, 18)} مِنۢ ${of(120, 19, 23)}`]]);
      expect(r).toMatchObject({ skipped: [], left: ["120:19 into 145"], next: "120:24" });
      expect(r.right).toEqual(expect.arrayContaining(["120:18", "120:21", "120:22", "120:23"]));
      // With the words of 2:145 really said on the way, those are mistakes and the last ones still right.
      const there = recite([120, 10], [of(120, 10, 15), [text, `${of(120, 16, 18)} مِنۢ بَعْدِ مَا ${of(120, 21, 23)}`]]);
      expect(there).toMatchObject({ left: ["120:19 into 145"], next: "120:24" });
      expect(there.right).toEqual(expect.arrayContaining(["120:18", "120:21", "120:22", "120:23"]));
      expect([...there.wrong, ...there.skipped]).toContain("120:20");
      // One word that fits isn't coming back.
      expect(recite([120, 10], [of(120, 10, 15), [text, `${of(120, 16, 18)} مِنۢ ${of(120, 20, 20)}`]]).next).toBe("120:20");
    });

    it("doesn't count before you've begun", () => {
      expect(recite([123, 1], [of(49, 2, 8)])).toEqual({ wrong: [], skipped: [], right: [], left: [], next: "123:1" });
    });
  });

  it("tells when you're hard to hear, from your latest phrases", () => {
    const h = new FrameHearing(page, known, () => page.length, { statuses: () => {} });
    /** A phrase heard this surely (the likelihood of each letter). */
    const hear = (sure: number, text = ayah2) => {
      const f = said(...letters(1, 8));
      h.hearFrames({ ...f, lp: f.lp.map((p) => (p > -1 ? Math.log(sure) : p)) }, text, true);
      return h.unclear;
    };
    // A cough (no words in it) doesn't count, and one clear phrase isn't enough to call it clear again.
    expect([0.7, 0.7, 0.7].map((s) => hear(s))).toEqual([false, false, false]);
    expect([hear(0.1, ""), hear(0.7), hear(0.95)]).toEqual([false, true, true]);
    expect([hear(0.95), hear(0.95)]).toEqual([true, false]);
    // Nor does one phrase that came out as a mess.
    expect([0.95, 0.95, 0.95, 0.05].map((s) => hear(s))).toEqual([false, false, false, false]);
    // The microphone started again: it's listened to afresh.
    for (let k = 0; k < 4; k++) hear(0.7);
    expect(h.unclear).toBe(true);
    h.newSession();
    expect(h.unclear).toBe(false);
  });

  it("doesn't skip ahead for a short noise that sounds like one word", () => {
    const { st, pointer } = follow([said(alifLamMim), said(...letters(1, 8)), said(word("بِٱلْغَيْبِ"))]);
    expect(pointer).toBe(8);
    expect([8, 9, 10].map((i) => st[i])).toEqual([undefined, undefined, undefined]);
  });

  it("doesn't go far ahead for two words murmured, but does for a few: you skipped a page", () => {
    const two = follow([said(alifLamMim), said(...letters(1, 4)), heard({ sure: 0.6 }, ...letters(18, 20))]);
    expect([two.pointer, two.st[4]]).toEqual([4, undefined]);
    const pages = quran.slice(7, 23).flatMap(ayahWords);
    const h = new FrameHearing(pages, known, () => pages.length, { statuses: () => {} }, 1);
    for (const [from, to] of [[1, 8], [140, 144]]) h.hearFrames(said(...pages.slice(from, to).map(lettersOf)), "", true);
    expect(h.pointer).toBe(144);
  });

  it("leaves people talking around you alone, though one of their words is your next one", () => {
    // Faint: nearly as likely nothing at all.
    const talk = heard({ sure: 0.5 }, "سأل", "سائل", "بعذاب", "واقع");
    for (let t = 0; t < talk.lp.length; t += talk.tokens.length) talk.lp[t] = Math.max(talk.lp[t], Math.log(0.4));
    const next = said(...letters(8, 9));
    const phrase = { ...talk, frames: talk.frames + next.frames, lp: Float32Array.from([...talk.lp, ...next.lp]) };
    const { st, pointer } = follow([said(alifLamMim), said(...letters(1, 8)), phrase]);
    expect([pointer, st[8]]).toEqual([8, undefined]);
  });

  it("doesn't go on over a word you said right when the rest fits other words just as well", () => {
    // ذَٰلِكَ, then words from 2:7, murmured: not 2:2 with two mistakes.
    const { st, pointer } = follow([said(alifLamMim), heard({ sure: 0.5 }, ...["ذَٰلِكَ", "عَلَىٰ", "قُلُوبِهِمْ"].map(word))]);
    expect([pointer, st[1], st[2]]).toEqual([1, undefined, undefined]);
  });

  it("takes a word or two that sound like others on the page for what they are: the next ones", () => {
    // Al-Baqarah 3–14: أَلَآ (2:12) sounds just like إِلَىٰ (2:14), and with the next word's beginning like أُو۟لَـٰٓئِكَ (2:5).
    const ala = quran.slice(9, 21).flatMap(ayahWords);
    const at = quran.slice(9, 18).flatMap(ayahWords).length;
    const say = (from: number, to: number) => ala.slice(from, to).map(lettersOf);
    const start = () => {
      const st: Settled[] = [];
      let live: Live | null = null;
      const h = new FrameHearing(ala, known, () => ala.length, { statuses: (u) => u.forEach(([i, s]) => (st[i] = s)), live: (l) => (live = l) });
      h.hearFrames(said(...say(0, at)), "", true);
      const shown = () => reveal(ala.map((_, i) => st[i] ?? "pending"), live).next - at;
      return { h, st, shown };
    };
    const whole = start();
    whole.h.hearFrames(thenStop(said(...say(at, at + 1))), "", true);
    expect([whole.st[at], whole.h.pointer]).toEqual(["correct", at + 1]);
    // With the next one said wrong, that one is the mistake.
    const wrong = start();
    wrong.h.hearFrames(thenStop(said(...say(at, at + 1), word("إِنَّكُمْ"))), "", true); // إِنَّهُمْ
    expect([wrong.st[at], wrong.st[at + 1]]).toEqual(["correct", "wrong"]);
    // While you're saying them they show one by one, though each look hears only the last seconds.
    const looks = start();
    const shown = [[at, at + 1], [at + 1, at + 2], [at + 1, at + 3]].map(([from, to]) => {
      looks.h.hearFrames(thenStop(said(...say(from, to))), "", false);
      return looks.shown();
    });
    expect(shown).toEqual([1, 2, 3]);
    const cutOff = start();
    cutOff.h.hearFrames(heard({ sure: 0.7, hold: 0 }, ...say(at, at + 1), "إن"), "", false);
    expect(cutOff.shown()).toBe(1);
  });

  it("shows the words after one it didn't hear while you go on, as it does after one it heard wrong", () => {
    let live: Live | null = null;
    const h = new FrameHearing(page, known, () => page.length, { statuses: () => {}, live: (l) => (live = l) });
    h.hearFrames(said(...letters(1, 8)), "", true);
    const shown = (from: number, to: number) => {
      h.hearFrames(thenStop(said(...letters(from, to))), "", false);
      return reveal(page.map((_, i) => (i < 8 ? "correct" : "pending")), live);
    };
    // Al-Baqarah 3 without its first word: two more words, and it shows (not as a mistake yet).
    expect(shown(9, 11)).toMatchObject({ next: 11 });
    expect(shown(9, 11).status[8]).toBe("correct");
    // Many words gone past at once aren't given away.
    live = null;
    const far = new FrameHearing(page, known, () => page.length, { statuses: () => {}, live: (l) => (live = l) });
    far.hearFrames(said(...letters(1, 8)), "", true);
    far.hearFrames(thenStop(said(...letters(13, 17))), "", false);
    expect(reveal(page.map((_, i) => (i < 8 ? "correct" : "pending")), live).next).toBe(8);
  });

  it("goes along with a phrase in which no word was heard right", () => {
    // Each word of 2:2 with some of its letters misheard: surely that ayah all the same.
    const garbled = ["ضضلك", "ٱضكضاب", "لض", "رضب", "ضيه", "هضى", "ضلمضقين"];
    const { st, pointer } = follow([said(alifLamMim), heard({}, ...garbled), said(...letters(8, 12))]);
    expect(pointer).toBe(12);
    expect(page.slice(1, 8).map((_, i) => st[i + 1])).toEqual(Array(7).fill("wrong"));
  });

  it("goes on from the words it heard after one it didn't make out", () => {
    // Al-Infitar 14–15, murmured in public, as in your own recitation: يَصْلَوْنَهَا comes out as something other
    // words of the page fit better, and يَوْمَ ٱلدِّينِ, heard right, is there again in 17 and 18.
    const infitar = quran.slice(5841, 5848).flatMap(ayahWords);
    const st: Settled[] = [];
    const h = new FrameHearing(infitar, known, () => infitar.length, { statuses: (u) => u.forEach(([i, s]) => (st[i] = s)) });
    h.hearFrames(said(...infitar.slice(4, 8).map(lettersOf)), "", true);
    h.hearFrames(heard({ sure: 0.8 }, "هايربي", ...infitar.slice(9, 11).map(lettersOf)), "", true);
    expect([st[8], st[9], st[10], h.pointer]).toEqual(["wrong", "correct", "correct", 11]);
  });

  it("doesn't take a mumble for your start, though a word fits it as well as can be asked", () => {
    // Other words of the page fit them about as well as ذَٰلِكَ does, or لَا رَيْبَ.
    for (const mumble of ["ملك", "ليب"]) {
      const { st, start } = follow([heard({ sure: 0.4 }, mumble), said(...letters(8, 12))], 1);
      expect(start).toBe(8);
      expect([1, 2, 7, 8, 11].map((i) => st[i])).toEqual([undefined, undefined, undefined, "correct", "correct"]);
    }
    // Whatever is heard at the opening letters is them, though: their names come out every which way.
    expect(follow([heard({ sure: 0.85 }, "لهامنين")]).st[0]).toBe("correct");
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
