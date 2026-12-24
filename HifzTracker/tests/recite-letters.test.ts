import { describe, expect, it } from "vitest";
import text from "../data/quran-text.json";
import { TOKENS } from "../src/recite/ear";
import type { Frames } from "../src/recite/frames";
import type { Settled } from "../src/recite/hearing";
import { LetterHearing, lineUp, spell } from "../src/recite/letters";
import type { Live } from "../src/recite/reveal";
import { ayahWords, quranWords } from "../src/recite/match";

const quran = text as unknown as string[];
const known = quranWords(quran);
// Al-Baqarah 1–5, as on the page and as the model writes it.
const page = quran.slice(7, 12).flatMap(ayahWords);
const SAID = [
  "الم",
  "ذلك الكتب لا ريب فيه هدي للمتقين",
  "الذين يومنون بالغيب ويقيمون الصلوه ومما رزقنهم ينفقون",
  "والذين يومنون بما انزل اليك وما انزل من قبلك وبالاخره هم يوقنون",
  "اوليك علي هدي من ربهم واوليك هم المفلحون",
];

/** What the model gives when it hears these tokens, one a moment. */
function framesOf(tokens: number[], sure = 0.95): Frames {
  const V = TOKENS.length;
  const lp = new Float32Array(tokens.length * V).fill(Math.log((1 - sure) / (V - 1)));
  tokens.forEach((k, t) => (lp[t * V + k] = Math.log(sure)));
  return { lp, frames: tokens.length, tokens: TOKENS };
}
/** The same for a phrase it writes so: two moments for each letter, one between two, a break between words. "." is a moment of silence. */
function heard(written: string, sure?: number): Frames {
  const tokens: number[] = [];
  for (const c of written)
    if (c === ".") tokens.push(0);
    else if (c === " ") tokens.push(TOKENS.indexOf("▁"), 0);
    else tokens.push(TOKENS.indexOf(c), TOKENS.indexOf(c), 0);
  return framesOf(tokens, sure);
}
/** One after another. */
const joined = (...parts: Frames[]): Frames => {
  const lp = new Float32Array(parts.reduce((n, f) => n + f.lp.length, 0));
  parts.reduce((at, f) => (lp.set(f.lp, at), at + f.lp.length), 0);
  return { lp, frames: lp.length / TOKENS.length, tokens: TOKENS };
};
const pause = ".".repeat(12);

/** A phrase clearly said, and what a second hearing of it wrote (the same, if nothing else). */
const twice = (written: string, second = written, sure = 0.98): Frames => ({ ...heard(written + pause, sure), also: [heard(second + pause, sure)] });

/** Phrases, one after another (each with a pause after it, unless it was cut): what became of the page's words. (`end`: then you finished.) */
function follow(phrases: (string | Frames)[], { from = 0, strict = true, words = page, end = true } = {}) {
  const st = words.map((): Settled | "pending" => "pending");
  let start: number | null = null;
  const h = new LetterHearing(words, known, () => words.length, { statuses: (u) => u.forEach(([i, s]) => (st[i] = s)), start: (i) => (start = i) }, from, strict);
  for (const f of phrases) h.hearFrames(typeof f === "string" ? heard(f + pause) : f, "", true);
  h.settle(end);
  return { st, start, not: st.flatMap((s, i) => (s === "correct" ? [] : [`${words[i]}: ${s}`])) };
}

describe("lining recitation up with the page, letter by letter (the model on the phone)", () => {
  it("spells a word as the model writes it, for every word of the Quran", () => {
    expect(spell("ٱلْكِتَـٰبُ").join("")).toBe("ا?لكتب");
    expect(spell("قَالُوا۟").join("")).toBe("قالوا?");
    expect(spell("ٱلصَّلَوٰةَ").join("")).toBe("ا?لصلو?ة");
    const words = [...new Set(quran.flatMap((t) => (t ? ayahWords(t) : [])))];
    const either: Record<string, string> = { ة: "ه", ى: "ي" };
    const never = words.filter((w) => {
      const letters = spell(w);
      const f = heard(letters.map((c) => either[c[0]] ?? c[0]).join(""));
      const line = lineUp(f, [letters], 0, 1, () => 0);
      return !line || line.said[0].off > 0.5;
    });
    expect(never).toEqual([]);
  });

  it("finds every word of a page said right, whether you pause after each ayah or not", () => {
    expect(follow(SAID).not).toEqual([]);
    expect(follow([SAID.join(" ")]).not).toEqual([]);
    // And with a voice it isn't very sure of.
    expect(follow(SAID.map((s) => heard(s + pause, 0.6))).not).toEqual([]);
  });

  it("marks a word said otherwise, and one left out", () => {
    expect(follow([SAID[0], "ذلك الكتب لا ريح فيه هدي للمتقين", ...SAID.slice(2)]).not).toEqual(["رَيْبَ: wrong"]);
    expect(follow([SAID[0], "ذلك الكتب لا ريب هدي للمتقين", ...SAID.slice(2)]).not).toEqual(["فِيهِ: skipped"]);
    // وَإِيَّاكَ isn't إِيَّاكَ: a letter more is a mistake, too.
    expect(follow([SAID[0], "ذلك الكتب لا ريب فيه وهدي للمتقين"]).st.slice(0, 8)).toEqual([...Array(6).fill("correct"), "wrong", "correct"]);
    // A whole ayah.
    expect(follow([...SAID.slice(0, 3), SAID[4]]).st.filter((s) => s === "skipped")).toHaveLength(12);
  });

  it("keeps a mistake when you say the word again right, but not where it waits for you", () => {
    const again = [SAID[0], twice("ذلك الكتب لا ريح"), "لا ريب فيه هدي للمتقين"];
    expect(follow(again).st.slice(0, 8)).toEqual(["correct", "correct", "correct", "correct", "wrong", "correct", "correct", "correct"]);
    expect(follow(again, { strict: false }).st.slice(0, 8)).toEqual(Array(8).fill("correct"));
  });

  it("follows you back to say some words again, without a pause", () => {
    expect(follow([SAID[0], "ذلك الكتب لا ريب الكتب لا ريب فيه هدي للمتقين", ...SAID.slice(2)]).not).toEqual([]);
  });

  it("finds where you start, and takes no noise before it for a word further on", () => {
    const at = page.length - 20;
    const from = follow([SAID[3], SAID[4]]);
    expect([from.start, spell(page[at]).join("")]).toEqual([at, "وا?لذين"]);
    expect(from.st.slice(at).every((s) => s === "correct")).toBe(true);
    // A short sound like مِن (2:4), before you begin at the top.
    expect(follow(["من ......" + SAID[0] + " " + SAID[1]])).toMatchObject({ start: null, st: [...Array(8).fill("correct"), ...Array(page.length - 8).fill("pending")] });
  });

  it("isn't taken anywhere by what isn't the page's", () => {
    expect(follow([SAID[0], "بسم الله الرحمن الرحيم", "ك", ...SAID.slice(1)]).not).toEqual([]);
  });
});

describe("a look at a phrase you're still saying", () => {
  /** The words of the page it shows as heard. */
  function shown(f: Frames, from = 0) {
    let live: Live | null = null;
    const h = new LetterHearing(page, known, () => page.length, { statuses: () => {}, live: (l) => (live = l) }, from, true);
    h.hearFrames({ ...f, going: true }, "", false);
    return (live as Live | null)?.statuses.filter((s) => s.status === "correct").map((s) => page[s.index]) ?? [];
  }
  /** Written so: every letter takes this many moments. */
  const drawnOut = (written: string, moments: number) => framesOf([...written].flatMap((c) => [TOKENS.indexOf(c === " " ? "▁" : c), ...Array<number>(moments - 1).fill(0)]));

  it("doesn't show the words the model writes into one you draw out", () => {
    // Slowly ذلك الكتب, its last letters held. Into those the model writes the rest of the ayah, هدي after a short wait.
    const ahead = joined(drawnOut(" لا ريب فيه", 1), heard(".".repeat(7)), drawnOut(" هدي للمتقين", 1));
    expect(shown(joined(drawnOut("ذلك الكتب", 9), ahead), 1)).toEqual(page.slice(1, 3));
    // Said, they do show.
    expect(shown(drawnOut(SAID[1], 9), 1)).toEqual(page.slice(1, 8));
    // Nor when it's the first thing it writes, before you've said much at all.
    expect(shown(drawnOut("ذلك الكتب لا", 2), 1)).toEqual([]);
  });

  it("shows what you say as you say it, slow or fast", () => {
    for (const moments of [2, 5, 9]) expect(shown(drawnOut(SAID.slice(1).join(" "), moments), 1)).toEqual(page.slice(1));
  });

  it("takes more than two short words for a start further on", () => {
    expect(shown(drawnOut("هدي من", 5))).toEqual([]);
    expect(shown(drawnOut("هدي من ربهم", 5))).toEqual(page.slice(30, 33));
  });
});

describe("the word you stop on", () => {
  /** What became of the word after ذلك الكتب لا, when you stop there. */
  const word = (f: Frames, more = {}) => follow([SAID[0], f], { end: false, ...more }).st[4];

  it("is a mistake at once when two hearings have another word there, near the page's or not", () => {
    for (const other of ["ريح", "خلق", "المستقيم"]) expect(word(twice("ذلك الكتب لا " + other))).toBe("wrong");
    // One of them may have it a little otherwise.
    expect(word(twice("ذلك الكتب لا المستقيم", "ذلك الكتب لا المستقين"))).toBe("wrong");
    // And if they have just the same, they needn't be so sure.
    expect(word(twice("ذلك الكتب لا ريح", undefined, 0.9))).toBe("wrong");
  });

  it("is one too when both have something far from the page's, whatever it was", () => {
    expect(word(twice("ذلك الكتب لا المستقيم", "ذلك الكتب لا خلق"))).toBe("wrong");
    expect(word(twice("ذلك الكتب لا يهصمون", "ذلك الكتب لا يهمصقن", 0.7))).toBe("wrong");
  });

  it("isn't one yet when it may be something else", () => {
    // Heard only once; near the page's, but no word of the Quran, or not surely heard; long after the word before.
    expect(word(heard("ذلك الكتب لا المستقيم" + pause, 0.98))).toBe("pending");
    expect(word(twice("ذلك الكتب لا ريق"))).toBe("pending");
    expect(word(twice("ذلك الكتب لا ريح", undefined, 0.75))).toBe("pending");
    expect(word(twice("ذلك الكتب لا" + ".".repeat(20) + " المستقيم"))).toBe("pending");
    // Said at a cut, it's whole in the next phrase.
    expect(word({ ...twice("ذلك الكتب لا المستقيم"), whole: [0, 30] })).toBe("pending");
    // Nearly surely another one (يومنون for يوقنون), and the second hearing has it a little otherwise.
    const other = "والذين يومنون بما انزل اليك وما انزل من قبلك وبالاخره هم يومنو";
    const second = joined(heard(other, 0.9), framesOf([TOKENS.indexOf("ل")], 0.9), heard(pause, 0.9));
    expect([[second], [heard(other + "ن" + pause, 0.9)]].map((also) => follow([...SAID.slice(0, 3), { ...heard(other + "ن" + pause, 0.9), also }], { end: false }).st[27])).toEqual(["pending", "wrong"]);
    // Only begun (ينفق, of ينفقون): a mistake when you finish there.
    const begun = [SAID[0], SAID[1], twice("الذين يومنون بالغيب ويقيمون الصلوه ومما رزقنهم ينفق")];
    expect([true, false].map((end) => follow(begun, { end }).st[15])).toEqual(["wrong", "pending"]);
  });

  it("isn't one when you stopped inside it, and the model finished it as another word", () => {
    const f = twice("ذلك الكتب لا ر" + ".".repeat(12) + "يحكم");
    const stopped = heard("ذلك الكتب لا ر").frames + 12;
    expect(word({ ...f, stopped })).toBe("pending");
    expect(word({ ...f, stopped: stopped + 6 })).toBe("wrong");
  });

  it("is right with a breath or an echo after it, or said again, and the next one waits", () => {
    for (const more of ["ريب...يب", "ريب...ريب", "ريب ... لا ريب"])
      expect(follow([SAID[0], twice("ذلك الكتب لا " + more)], { end: false }).st.slice(0, 6)).toEqual([...Array(5).fill("correct"), "pending"]);
    // An echo of a long word's end, a word of the Quran by itself (اخره, of وبالاخره) or not.
    for (const end of ["اخره", "تخره"]) {
      const echo = joined(heard("والذين يومنون بما انزل اليك وما انزل من قبلك وبالاخره..."), framesOf([..."▁" + end].flatMap((c) => [TOKENS.indexOf(c), 0]), 0.98), heard(pause));
      expect(follow([...SAID.slice(0, 3), { ...echo, also: [echo] }], { end: false }).st.slice(16, 27)).toEqual([...Array(10).fill("correct"), "pending"]);
    }
    // One that ends like the word itself, and longer.
    expect(lineUp(heard(SAID[1] + " ثنن" + pause), page.map(spell), 1, 8, () => 0)!.said[6].off).toBeLessThan(0.1);
  });
});

describe("words further on", () => {
  it("weren't said when another hearing has you still drawing out a word before them", () => {
    const f = joined(heard("ذلك الكت"), heard(".........هدي للمتقين" + pause));
    const drawn = joined(heard("ذلك الكت"), heard(".".repeat(40) + "ب" + pause));
    expect(follow([SAID[0], { ...f, also: [drawn] }], { end: false }).st.slice(0, 9)).toEqual([...Array(3).fill("correct"), ...Array(6).fill("pending")]);
  });

  it("take two right ones when more than one was gone past", () => {
    expect(follow([SAID[0], "ذلك الكتب ريب"], { end: false }).st.slice(0, 5)).toEqual(["correct", "correct", "correct", "pending", "pending"]);
    expect(follow([SAID[0], "ذلك الكتب للمتقين"], { end: false }).st.slice(0, 8)).toEqual([...Array(3).fill("correct"), ...Array(5).fill("pending")]);
    expect(follow([SAID[0], "ذلك الكتب هدي للمتقين"], { end: false }).st.slice(0, 8)).toEqual([...Array(3).fill("correct"), ...Array(3).fill("skipped"), "correct", "correct"]);
  });
});

describe("the rest of an ayah you stopped in, written by the model itself", () => {
  /** Said, then written on: one moment a letter, the first of them while your voice still goes on. */
  const writtenOn = (said: string, more: string) => {
    const f = joined(heard(said), framesOf([...more].map((c) => TOKENS.indexOf(c === " " ? "▁" : c)), 0.98), heard(pause));
    return { ...f, stopped: heard(said).frames + 4 };
  };

  it("isn't taken for said: nobody recites that fast", () => {
    const { st } = follow([SAID[0], writtenOn("ذلك الكتب لا ريب", " فيه هدي للمتقين")]);
    expect(st.slice(0, 9)).toEqual([...Array(5).fill("correct"), ...Array(4).fill("pending")]);
    // Said, it does count.
    expect(follow([SAID[0], SAID[1]]).st.slice(0, 9)).toEqual([...Array(8).fill("correct"), "pending"]);
  });

  it("isn't a mistake either, when it writes another ayah's", () => {
    const f = writtenOn("ذلك الكتب لا", " المستقيم");
    for (const stopped of [f.stopped, f.stopped + 4]) expect(follow([SAID[0], { ...f, stopped, also: [f] }], { end: false }).st[4]).toBe("pending");
  });

  it("counts for nothing after your voice stopped, however slowly it's written", () => {
    const f = joined(heard("ذلك الكتب لا ريب"), heard(" فيه هدي"), heard(pause));
    expect(follow([SAID[0], { ...f, stopped: heard("ذلك الكتب لا ريب").frames }]).st.slice(0, 9)).toEqual([...Array(5).fill("correct"), ...Array(4).fill("pending")]);
  });
});

describe("a phrase cut from one long flow", () => {
  // Cut in the middle of وَيُقِيمُونَ, which the model made another word of. The next phrase begins two words earlier.
  const words = page.slice(8);
  const first = heard("الذين يومنون بالغيب ويقولون" + pause);
  const second = heard("نون بالغيب ويقيمون الصلوه ومما رزقنهم ينفقون" + pause);

  it("leaves the word at the cut to the phrase where it's whole", () => {
    const after = follow([{ ...first, whole: [0, first.frames - 30] }, { ...second, whole: [10, Infinity] }], { words });
    expect(after.st.slice(0, 8)).toEqual(Array(8).fill("correct"));
  });

  it("doesn't miss a word there that the model jumped over, writing the one it expects", () => {
    const jumped = heard("الذين يومنون بالغيب الصلوه");
    // (Without knowing it was cut, it would.)
    expect(follow([jumped, second], { words }).st[3]).toBe("skipped");
    const after = follow([{ ...jumped, whole: [0, jumped.frames - 30] }, { ...second, whole: [10, Infinity] }], { words });
    expect(after.st.slice(0, 8)).toEqual(Array(8).fill("correct"));
    // One really left out is still noticed.
    const left = heard("نون بالغيب الصلوه ومما رزقنهم ينفقون" + pause);
    expect(follow([{ ...jumped, whole: [0, jumped.frames - 30] }, { ...left, whole: [10, Infinity] }], { words }).st[3]).toBe("skipped");
  });
});

describe("words it isn't sure of", () => {
  const doubts = (written: string, begun = true) => {
    const h = new LetterHearing(page, known, () => page.length, { statuses: () => {} }, begun ? 1 : 0);
    h.begun = begun;
    return h.doubts(heard(written + pause))?.map(({ from, to }) => [from, to]);
  };

  it("are those not heard right, and the next one when something was left over", () => {
    expect(doubts(SAID[1])).toEqual([]);
    expect(doubts("ذلك الكتب لا ريح فيه هدي للمتقين")).toEqual([[4, 4]]);
    expect(doubts("ذلك الكتب هدي للمتقين")).toEqual([[3, 5]]);
    expect(doubts("ذلك الكتب لا ريب فيه هدي...من")).toEqual([[7, 7]]);
    // It isn't the page's at all.
    expect(doubts("بسم الله الرحمن الرحيم")).toBeUndefined();
  });

  it("are right when any hearing had them right, and never wrong for something left over", () => {
    const f = heard("ذلك الكتب لا ريح فيه هدي للمتقين" + pause);
    const begin = heard(SAID[0] + pause);
    expect(follow([begin, { ...f }]).st[4]).toBe("wrong");
    expect(follow([begin, { ...f, also: [heard(SAID[1] + pause)] }]).st[4]).toBe("correct");
    expect(follow([begin, { ...f, again: [{ frames: heard("لا ريب فيه"), from: 4, to: 4, begin: 0 }] }]).st[4]).toBe("correct");
    // You stopped before the last word, and coughed.
    const short = heard("ذلك الكتب لا ريب فيه هدي...من" + pause);
    expect(follow([begin, { ...short, again: [{ frames: heard("من"), from: 7, to: 7, begin: 0 }] }]).st[7]).toBe("pending");
    expect(follow([begin, { ...short, again: [{ frames: heard("هدي للمتقين"), from: 7, to: 7, begin: 0 }] }]).st[7]).toBe("correct");
  });
});
